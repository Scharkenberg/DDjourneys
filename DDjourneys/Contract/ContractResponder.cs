using DDjourneys.Core.Diagnostics;
using DDjourneys.Core.Contract;

namespace DDjourneys.Contract;

/// <summary>Opens a callback URI (the other app). Platform-specific.</summary>
public interface ICallbackLauncher
{
	/// <summary>True when something took the link; false when no app can open it.</summary>
	Task<bool> OpenAsync(Uri uri);
}

/// <summary>Sends replies to callers: builds the callback URI, re-checks it, opens it. Never throws.</summary>
public sealed class ContractResponder(ICallbackLauncher launcher, Func<Uri, Task<bool>>? confirmation = null)
{
	private readonly Func<Uri, Task<bool>> confirm = confirmation ?? AskAsync;

	/// <summary>
	/// A reply nobody tapped for: the answer to <c>capabilities</c>, or a refusal. It opens whatever the
	/// caller named as its callback, and the caller may be nothing but a link on a web page - so the app
	/// would start another app (or a web page) by itself. A companion app of the project is answered at
	/// once; for anything else the person is asked first, and without an answer nothing is opened.
	/// </summary>
	public async Task<bool> SendAutomaticAsync(
		ContractReply reply,
		ContractCallbacks callbacks)
	{
		ArgumentNullException.ThrowIfNull(reply);
		ArgumentNullException.ThrowIfNull(callbacks);

		try
		{
			Uri? uri = reply.ToCallbackUri(callbacks, []);

			if (uri is null || !ContractCallbackPolicy.IsAllowed(uri))
			{
				return false;
			}

			if (!ContractCallbackPolicy.IsCompanion(uri)
				&& !await confirm(uri).ConfigureAwait(false))
			{
				DiagnosticLog.Write($"[Contract v{ContractVersion.Current}] reply to '{uri.Scheme}' not sent: not confirmed");

				return false;
			}
		}
		catch (Exception ex)
		{
			DiagnosticLog.Write($"Contract reply failed: {ex.Message}");

			return false;
		}

		return await SendAsync(reply, callbacks).ConfigureAwait(false);
	}

	/// <summary>Asks on the page in front; no page (a start without a window) is a "no".</summary>
	private static Task<bool> AskAsync(Uri uri) =>
		MainThread.InvokeOnMainThreadAsync(
			async () =>
			{
				if (Shell.Current?.CurrentPage is not { } page)
				{
					return false;
				}

				DDjourneys.Localization.IUiStrings strings = DDjourneys.Localization.LocalizationService.Current.CurrentStrings;

				// What is opened, in words a person can judge: the web host, or the app's link scheme.
				string target = uri.Scheme == "https" ? uri.Host : uri.Scheme + "://";

				return await page.DisplayAlertAsync(
					strings.Extras.ContractReplyTitle,
					string.Format(System.Globalization.CultureInfo.CurrentCulture, strings.Extras.ContractReplyText, target),
					strings.Extras.ContractReplyOpen,
					strings.Common.Cancel);
			});

	/// <summary>False when there was nothing to send to, or the other app could not be opened.</summary>
	public async Task<bool> SendAsync(
		ContractReply reply,
		ContractCallbacks callbacks,
		params string[] droppable)
	{
		ArgumentNullException.ThrowIfNull(reply);
		ArgumentNullException.ThrowIfNull(callbacks);

		try
		{
			Uri? uri = reply.ToCallbackUri(callbacks, droppable);

			// The policy ran at parse time; running it again costs nothing and guards the boundary.
			if (uri is null || !ContractCallbackPolicy.IsAllowed(uri))
			{
				return false;
			}

			return await MainThread.InvokeOnMainThreadAsync(() => launcher.OpenAsync(uri));
		}
		catch (Exception ex)
		{
			DiagnosticLog.Write($"Contract reply failed: {ex.Message}");

			return false;
		}
	}
}

/// <summary>The platform's way to open another app's link.</summary>
internal sealed class PlatformCallbackLauncher : ICallbackLauncher
{
	public Task<bool> OpenAsync(Uri uri)
	{
		try
		{
#if ANDROID
			// No visibility query needed: starting an activity for a VIEW intent works for any scheme.
			var intent = new global::Android.Content.Intent(
				global::Android.Content.Intent.ActionView,
				global::Android.Net.Uri.Parse(uri.OriginalString));

			intent.AddFlags(global::Android.Content.ActivityFlags.NewTask);

			global::Android.App.Application.Context.StartActivity(intent);

			return Task.FromResult(true);
#else
			return Launcher.Default.TryOpenAsync(uri);
#endif
		}
		catch (Exception ex)
		{
			DiagnosticLog.Write($"Opening the callback failed: {ex.Message}");

			return Task.FromResult(false);
		}
	}
}
