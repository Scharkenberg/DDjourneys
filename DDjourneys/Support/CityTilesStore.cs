using System.Text.Json;
using System.Text.Json.Nodes;
using DDjourneys.Core.Api;
using DDjourneys.Core.Diagnostics;
using DDjourneys.Core.Mapping;

namespace DDjourneys.Support;

/// <summary>How a download of the city map ended.</summary>
public enum CityTilesOutcome
{
	/// <summary>Not started: Wi-Fi only, and there is none.</summary>
	Skipped,

	/// <summary>Stopped by the user.</summary>
	Stopped,

	/// <summary>The server does not answer.</summary>
	Failed,

	Done
}

/// <summary>How a download of the city map went: how many files came, how many are missing.</summary>
public sealed record CityTilesDownload(CityTilesOutcome Outcome, int Fetched, int Missing);

/// <summary>
/// The city map on the device (<see cref="CityTiles"/>): OpenFreeMap's style, letters, pictures and vector tiles, loaded
/// when the person asks for it and drawn by the vector map when there is no network. Its terms allow keeping an area:
/// up to 3,000 tiles and 50 MB per download, four requests at a time, a client that names itself.
/// </summary>
public sealed class CityTilesStore(ApiClient api)
{
	private const int AtATime = 4;

	/// <summary>Where the server is taken for gone: this many failures in a row.</summary>
	private const int GiveUpAfter = 8;

	/// <summary>Unpacked, which is about twice what goes over the network.</summary>
	private const long MaxBytes = 80L * 1024 * 1024;

	private static readonly TimeSpan _timeout = TimeSpan.FromSeconds(20);

	/// <summary>The app's name and where to find it; the map engines send the same.</summary>
	internal const string UserAgent = "DDjourneys (+https://github.com/Scharkenberg/DDjourneys)";

	// Asked for by the person, so not in the cache folder the system may empty.
	private static readonly string _root = Path.Combine(FileSystem.AppDataDirectory, "city-map");

	private static string StyleFile => Path.Combine(_root, "style.json");

	/// <summary>The folder of the city map, empty when none is kept.</summary>
	internal static string Folder => File.Exists(StyleFile) ? _root : string.Empty;

	/// <summary>A file of the city map, or null when it is not kept.</summary>
	internal static async Task<byte[]?> ReadAsync(string path)
	{
		string file = Path.GetFullPath(Path.Combine(_root, path));

		if (!file.StartsWith(_root + Path.DirectorySeparatorChar, StringComparison.Ordinal) || !File.Exists(file)) return null;

		try
		{
			return await File.ReadAllBytesAsync(file).ConfigureAwait(false);
		}
		catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return null; }
	}

	/// <summary>How much of the device the city map takes.</summary>
	public Task<long> MeasureAsync() =>
		Task.Run(
			() =>
			{
				try
				{
					return Directory.Exists(_root)
						? new DirectoryInfo(_root).EnumerateFiles("*", SearchOption.AllDirectories).Sum(file => file.Length)
						: 0;
				}
				catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return 0; }
			});

	/// <summary>
	/// Loads what is missing of the current edition, the overview first. An older edition stays in use until the new one
	/// is complete; without one the map can be used from the start, as far as it has come.
	/// </summary>
	/// <param name="progress">How many files are settled, and of how many.</param>
	public async Task<CityTilesDownload> DownloadAsync(IProgress<(int Settled, int Total)> progress, bool wifiOnly, CancellationToken cancellationToken)
	{
		if (wifiOnly && !Unmetered()) return new CityTilesDownload(CityTilesOutcome.Skipped, 0, 0);

		int fetched = 0, missing = 0, settled = 0, streak = 0;
		long bytes = 0;

		try
		{
			if (await LoadStyleAsync(cancellationToken).ConfigureAwait(false) is not { } style)
			{
				return new CityTilesDownload(CityTilesOutcome.Failed, 0, 0);
			}

			if (Folder.Length == 0) await WriteStyleAsync(style).ConfigureAwait(false);

#if IOS
			// Loaded again any time: not for the backup.
			Foundation.NSUrl.CreateFileUrl(_root, true, null).SetResource(Foundation.NSUrl.IsExcludedFromBackupKey, Foundation.NSNumber.FromBoolean(true));
#endif

			List<(string Url, string Path)> files = [.. style.Files, .. CityTiles.Tiles().Select(style.FileOf)];

			await Parallel.ForEachAsync(files, new ParallelOptions { MaxDegreeOfParallelism = AtATime },
				async (file, _) =>
				{
					if (cancellationToken.IsCancellationRequested || Volatile.Read(ref streak) >= GiveUpAfter)
					{
						Interlocked.Increment(ref missing);

						return;
					}

					if (!File.Exists(Path.Combine(_root, file.Path)))
					{
						int size = Interlocked.Read(ref bytes) < MaxBytes ? await FetchAsync(file, cancellationToken).ConfigureAwait(false) : -1;

						if (size < 0)
						{
							Interlocked.Increment(ref missing);
							Interlocked.Increment(ref streak);
						}
						else
						{
							Interlocked.Add(ref bytes, size);
							Interlocked.Increment(ref fetched);
							Interlocked.Exchange(ref streak, 0);
						}
					}

					progress.Report((Interlocked.Increment(ref settled), files.Count));
				}).ConfigureAwait(false);

			if (missing == 0) await FinishAsync(style).ConfigureAwait(false);
		}
		catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
		{
			// No room left, most likely.
			DiagnosticLog.Write($"[City map] not kept: {ex.Message}");

			return new CityTilesDownload(CityTilesOutcome.Failed, fetched, missing);
		}

		DiagnosticLog.Write($"[City map] {fetched} files loaded ({bytes / 1024} KiB unpacked), {missing} missing");

		CityTilesOutcome outcome =
			cancellationToken.IsCancellationRequested ? CityTilesOutcome.Stopped
			: streak >= GiveUpAfter ? CityTilesOutcome.Failed
			: CityTilesOutcome.Done;

		return new CityTilesDownload(outcome, fetched, missing);
	}

	/// <summary>Deletes the city map from the device.</summary>
	public Task RemoveAsync() => Task.Run(() => Delete(_root));

	/// <summary>The picture tiles earlier versions kept; nothing reads them any more.</summary>
	internal static void RemoveOldTiles() => Delete(Path.Combine(FileSystem.CacheDirectory, "city-tiles"));

	/// <summary>Whether a large download costs nothing.</summary>
	internal static bool Unmetered() =>
		Connectivity.Current.NetworkAccess == NetworkAccess.Internet
		&& Connectivity.Current.ConnectionProfiles.Any(profile => profile is ConnectionProfile.WiFi or ConnectionProfile.Ethernet);

	private async Task<CityStyle?> LoadStyleAsync(CancellationToken cancellationToken)
	{
		try
		{
			if (await LoadJsonAsync(InterfaceSchemas.OpenFreeMapUrl, cancellationToken).ConfigureAwait(false) is { } style
				&& CityTiles.SourceAddress(style) is { } source
				&& await LoadJsonAsync(source, cancellationToken).ConfigureAwait(false) is { } tiles)
			{
				return CityTiles.Keep(style, tiles);
			}
		}
		catch (Exception ex) when (ex is ApiException or HttpRequestException or IOException or JsonException or InvalidOperationException or OperationCanceledException)
		{
			DiagnosticLog.Write($"[City map] no style: {ex.Message}");
		}

		return null;
	}

	private async Task<JsonObject?> LoadJsonAsync(string address, CancellationToken cancellationToken)
	{
		(byte[] content, _) = await api.GetBytesAsync(address, "application/json", _timeout, UserAgent, cancellationToken).ConfigureAwait(false);

		return JsonNode.Parse(content) as JsonObject;
	}

	/// <summary>Loads one file; its size, or -1 when it did not come.</summary>
	private async Task<int> FetchAsync((string Url, string Path) file, CancellationToken cancellationToken)
	{
		try
		{
			(byte[] content, string? type) = await api.GetBytesAsync(file.Url, "*/*", _timeout, UserAgent, cancellationToken).ConfigureAwait(false);

			// An error page with status 200 is no tile.
			if (type == "text/html") return -1;

			await WriteAsync(file.Path, content).ConfigureAwait(false);

			return content.Length;
		}
		catch (Exception ex) when (ex is ApiException or HttpRequestException or OperationCanceledException) { return -1; }
	}

	private static async Task WriteAsync(string path, byte[] content)
	{
		string file = Path.Combine(_root, path);

		Directory.CreateDirectory(Path.GetDirectoryName(file)!);
		await File.WriteAllBytesAsync(file + ".part", content).ConfigureAwait(false);
		File.Move(file + ".part", file, overwrite: true);
	}

	private static Task WriteStyleAsync(CityStyle style) => WriteAsync("style.json", System.Text.Encoding.UTF8.GetBytes(style.Json));

	/// <summary>Everything is there: this edition from now on, and the older ones go.</summary>
	private static async Task FinishAsync(CityStyle style)
	{
		await WriteStyleAsync(style).ConfigureAwait(false);

		foreach (string edition in Directory.GetDirectories(_root))
		{
			if (Path.GetFileName(edition) != style.Edition) Delete(edition);
		}
	}

	private static void Delete(string folder)
	{
		try
		{
			if (Directory.Exists(folder)) Directory.Delete(folder, recursive: true);
		}
		catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
		{
			DiagnosticLog.Write($"[City map] {folder} not deleted: {ex.Message}");
		}
	}
}
