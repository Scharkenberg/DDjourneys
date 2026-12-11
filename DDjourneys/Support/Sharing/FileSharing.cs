namespace DDjourneys.Support.Sharing;

/// <summary>
/// Shares one file through the system share sheet. On Android the intent is built here: MAUI's own file share sets
/// the intent's ClipData with <c>ClipData.newRawUri</c>, whose description says <c>text/uri-list</c>, and targets
/// that read the ClipData (WhatsApp among them) take the picture for something that is not an image - generic
/// thumbnail, and its preview crashed. Here the ClipData carries the file's real type, the stream extra and the
/// read grant, from the app's own FileProvider (<c>{package}.share</c>, named in AndroidManifest.xml, the cache folder <c>share/</c>).
/// Elsewhere MAUI's share is used as before.
/// </summary>
public static class FileSharing
{
	/// <summary>The cache folder the Android provider serves (res/xml/share_paths.xml names it).</summary>
	private const string Folder = "share";

	public static Task ShareAsync(string path, string contentType, string title)
	{
		ArgumentException.ThrowIfNullOrEmpty(path);
		ArgumentException.ThrowIfNullOrEmpty(contentType);

#if ANDROID
		string folder = Path.Combine(FileSystem.CacheDirectory, Folder);
		Directory.CreateDirectory(folder);

		// Only files in the served folder can get a content address: anything else is copied there first.
		string shared = path;

		if (!string.Equals(Path.GetDirectoryName(Path.GetFullPath(path)), Path.GetFullPath(folder), StringComparison.Ordinal))
		{
			shared = Path.Combine(folder, Path.GetFileName(path));
			File.Copy(path, shared, overwrite: true);
		}

		global::Android.Content.Context context =
			Platform.CurrentActivity
			?? global::Android.App.Application.Context;

		global::Android.Net.Uri uri =
			AndroidX.Core.Content.FileProvider.GetUriForFile(
				context,
				$"{context.PackageName}.share",
				new Java.IO.File(shared))!;

		var send = new global::Android.Content.Intent(global::Android.Content.Intent.ActionSend);
		send.SetType(contentType);
		send.PutExtra(global::Android.Content.Intent.ExtraStream, uri);
		send.ClipData = new global::Android.Content.ClipData(title, [contentType], new global::Android.Content.ClipData.Item(uri));
		send.AddFlags(global::Android.Content.ActivityFlags.GrantReadUriPermission);

		global::Android.Content.Intent chooser = global::Android.Content.Intent.CreateChooser(send, title)!;
		chooser.AddFlags(global::Android.Content.ActivityFlags.GrantReadUriPermission);

		if (Platform.CurrentActivity is null)
		{
			chooser.AddFlags(global::Android.Content.ActivityFlags.NewTask);
		}

		context.StartActivity(chooser);

		return Task.CompletedTask;
#else
		return Share.Default.RequestAsync(
			new ShareFileRequest
			{
				Title = title,
				File = new ShareFile(path, contentType)
			});
#endif
	}
}
