using DDjourneys.Core.Api;
using DDjourneys.Core.Diagnostics;
using DDjourneys.Core.Providers.Vvo;

namespace DDjourneys.Support;

/// <summary>The network map on the device: its file, and whether it is the current one.</summary>
/// <param name="Path">The cached PDF (or JPG) on the device.</param>
/// <param name="Fresh">False when the update failed and the last saved plan is shown instead.</param>
public sealed record NetworkMapFile(string Path, bool Fresh);

/// <summary>
/// The DVB's plan catalog on demand: the Liniennetzplan page is read for the links of one of its plans (the
/// standard network plan, the GuteNachtLinien plan of the night traffic, the barrier-free line network plan,
/// the MOBI city map; see <see cref="VvoNetworkMap"/>) and the file downloaded and kept for a week, exactly as
/// it comes (nothing is scaled down). The PDF is the plan the app shows - vector, so it keeps its detail at any
/// zoom (<see cref="PdfPlanTiles"/>) - and the one the system viewer opens; the JPG is only the fallback when
/// the PDF cannot be had or read (the barrier-free line network plan has no JPG; asking for it is the friendly
/// no-plan error). One download at a time (single flight); a failure keeps the old file, because a stale plan
/// is better than none. The standard plan keeps its legacy file names, so a saved plan survives an update. All
/// rights to the plans stay with the DVB.
/// </summary>
public sealed class NetworkMapStore(ApiClient api)
{
	private static readonly TimeSpan DownloadTimeout = TimeSpan.FromSeconds(60);

	private readonly SemaphoreSlim _gate = new(1, 1);

	private static string Directory => FileSystem.AppDataDirectory;

	private static string JpgPath(VvoNetworkMapKind kind) => Path.Combine(Directory, VvoNetworkMap.FileName(kind) + ".jpg");

	private static string PdfPath(VvoNetworkMapKind kind) => Path.Combine(Directory, VvoNetworkMap.FileName(kind) + ".pdf");

	public Task<NetworkMapFile> GetPdfAsync(VvoNetworkMapKind kind, CancellationToken cancellationToken = default) =>
			GetAsync(kind, pdf: true, force: false, known: null, cancellationToken);

	/// <summary>Fetches the current PDF whatever the cache says (the viewer's refresh button).</summary>
	/// <remarks>The saved plan is kept until the new one is in: offline, a refresh shows the old plan as stale instead of nothing.</remarks>
	public Task<NetworkMapFile> RefreshPdfAsync(VvoNetworkMapKind kind, CancellationToken cancellationToken = default) =>
			GetAsync(kind, pdf: true, force: true, known: null, cancellationToken);

	/// <summary>The JPG, for when the PDF cannot be shown. The barrier-free line network plan publishes none;
	/// that ask is the friendly no-plan error, like a plan the page does not name.</summary>
	public Task<NetworkMapFile> GetJpgAsync(VvoNetworkMapKind kind, bool force = false, CancellationToken cancellationToken = default) =>
			GetAsync(kind, pdf: false, force, known: null, cancellationToken);

	// "known": the catalog a caller has just read (the weekly check reads the page once for all plans).
	private async Task<NetworkMapFile> GetAsync(VvoNetworkMapKind kind, bool pdf, bool force, VvoNetworkMapCatalog? known, CancellationToken cancellationToken)
	{
		string name = VvoNetworkMap.FileName(kind);
		string path = pdf ? PdfPath(kind) : JpgPath(kind);

		await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);

		try
		{
			if (!force && Cached(path) is { } file) return new NetworkMapFile(file, Fresh: true);

			try
			{
				// The zone plan has a fixed address: no page is read for it.
				VvoNetworkMapPlan? plan = kind == VvoNetworkMapKind.Zones ? VvoNetworkMap.ZonesPlan
					: (known ?? await FindCatalogAsync(cancellationToken).ConfigureAwait(false)).Of(kind);

				Uri? link = (pdf ? plan?.Pdf : plan?.Jpg)
						?? throw new NetworkMapNotPublishedException(name);

				(byte[] content, _) = await api
						.GetBytesAsync(link.ToString(), pdf ? "application/pdf" : "image/jpeg", DownloadTimeout, cancellationToken: cancellationToken)
						.ConfigureAwait(false);

				// The magic bytes decide, not the server's word.
				bool valid = pdf
						? content.Length > 4 && content[0] == 0x25 && content[1] == 0x50 && content[2] == 0x44 && content[3] == 0x46
						: content.Length > 3 && content[0] == 0xFF && content[1] == 0xD8 && content[2] == 0xFF;

				if (!valid)
				{
					throw new ApiException($"The network map download is no {(pdf ? "PDF" : "JPEG")}.", (int)System.Net.HttpStatusCode.OK);
				}

				// Written aside and moved over, so a cut-off write never replaces a good plan.
				string part = path + ".part";

				await File.WriteAllBytesAsync(part, content, cancellationToken).ConfigureAwait(false);
				File.Move(part, path, overwrite: true);

				// The edition on the device, by the name of its file on the page: the weekly check compares with
				// it, so a plan a page fetched is not downloaded a second time by the first check after it.
				if (pdf)
				{
					Preferences.Default.Set("networkMapLink." + kind, link.ToString());
				}

				return new NetworkMapFile(path, Fresh: true);
			}
			catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
			{
				throw;
			}
			catch (Exception ex) when (ex is ApiException or HttpRequestException or IOException or OperationCanceledException)
			{
				// A plan that is past its week is still a plan: serve it as stale instead of nothing.
				if (File.Exists(path))
				{
					DiagnosticLog.Write($"[Network map] {name}: update failed, showing the saved one: {ex.Message}");

					return new NetworkMapFile(path, Fresh: false);
				}

				throw;
			}
		}
		finally
		{
			_gate.Release();
		}
	}

	private async Task<VvoNetworkMapCatalog> FindCatalogAsync(CancellationToken cancellationToken)
	{
		string html = await api.GetAsync(VvoNetworkMap.PageUrl, cancellationToken: cancellationToken)
				.ConfigureAwait(false);

		VvoNetworkMapCatalog catalog = VvoNetworkMap.FromHtml(html);

		static string Links(VvoNetworkMapPlan? plan) => plan is null ? "none" : $"pdf {plan.Pdf?.AbsolutePath ?? "-"}, jpg {plan.Jpg?.AbsolutePath ?? "-"}";

		DiagnosticLog.Write($"[Network map] catalog ({html.Length / 1024} KB page): night {Links(catalog.Night)}; barrier-free {Links(catalog.BarrierFree)}; city {Links(catalog.CityMap)}");

		return catalog;
	}

	/// <summary>A plan on the device is shown whatever its age: the plans hardly change, and the weekly
	/// <see cref="SyncAsync"/> (or the refresh button) brings the new edition - a page never downloads because a file is old.</summary>
	private static string? Cached(string path) => File.Exists(path) ? path : null;

	private const string CheckedKey = "networkMapsCheckedAt";

	private static readonly TimeSpan CheckEvery = TimeSpan.FromDays(7);

	private static readonly VvoNetworkMapKind[] Synced = [VvoNetworkMapKind.Night, VvoNetworkMapKind.BarrierFree, VvoNetworkMapKind.CityMap, VvoNetworkMapKind.Standard];

	/// <summary>The zone plan's address does not name its edition: a saved one is simply fetched again after this time.</summary>
	private static readonly TimeSpan ZonesEvery = TimeSpan.FromDays(30);

	/// <summary>
	/// The offline upkeep of the plans: at most once a week (or when asked, <paramref name="force"/>) the DVB page is read and every
	/// plan whose file name (it carries the edition) differs from the one on the device is downloaded. Not on a metered connection
	/// when <paramref name="wifiOnly"/> is set (the same switch as the offline city map). A plan that did not change costs nothing
	/// but the page read. The two plans that only stand in for the VVO's own (network, fare zones) are kept up when they are on the
	/// device, not fetched for it. Returns the number of plans that were updated.
	/// </summary>
	public async Task<int> SyncAsync(bool wifiOnly, bool force = false, CancellationToken cancellationToken = default)
	{
		if (!force
			&& Preferences.Default.Get(CheckedKey, 0L) is > 0 and var ticks
			&& DateTime.UtcNow - new DateTime(ticks, DateTimeKind.Utc) < CheckEvery)
		{
			return 0;
		}

		if (wifiOnly && !CityTilesStore.Unmetered())
		{
			DiagnosticLog.Write("[Network map] weekly check skipped: the connection is metered");

			return 0;
		}

		int updated = 0;

		try
		{
			VvoNetworkMapCatalog catalog = await FindCatalogAsync(cancellationToken).ConfigureAwait(false);

			foreach (VvoNetworkMapKind kind in Synced)
			{
				if (catalog.Of(kind)?.Pdf is not { } link) continue;

				string key = "networkMapLink." + kind;
				string path = PdfPath(kind);

				if (kind == VvoNetworkMapKind.Standard && !File.Exists(path)) continue;

				if (File.Exists(path) && string.Equals(Preferences.Default.Get(key, string.Empty), link.ToString(), StringComparison.Ordinal))
				{
					continue;
				}

				NetworkMapFile file = await GetAsync(kind, pdf: true, force: true, catalog, cancellationToken).ConfigureAwait(false);

				if (file.Fresh)
				{
					Preferences.Default.Set(key, link.ToString());
					updated++;
				}
			}

			string zones = PdfPath(VvoNetworkMapKind.Zones);

			if (File.Exists(zones) && DateTime.UtcNow - File.GetLastWriteTimeUtc(zones) > ZonesEvery
				&& (await GetAsync(VvoNetworkMapKind.Zones, pdf: true, force: true, catalog, cancellationToken).ConfigureAwait(false)).Fresh)
			{
				updated++;
			}

			Preferences.Default.Set(CheckedKey, DateTime.UtcNow.Ticks);
			DiagnosticLog.Write($"[Network map] weekly check done: {updated} plan(s) updated");
		}
		catch (Exception ex) when (ex is ApiException or HttpRequestException or IOException)
		{
			DiagnosticLog.Write($"[Network map] weekly check failed: {ex.Message}");
		}

		return updated;
	}
}

/// <summary>The DVB page names no such plan right now (the night plan between editions): no failure of the app or the network.</summary>
public sealed class NetworkMapNotPublishedException(string plan) : IOException($"The DVB page names no {plan} plan.");
