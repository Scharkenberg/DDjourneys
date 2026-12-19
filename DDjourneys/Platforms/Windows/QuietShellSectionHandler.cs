using Microsoft.Maui.Controls.Handlers;
using Microsoft.Maui.Platform;
using Microsoft.UI.Xaml.Media.Animation;

namespace DDjourneys.Platforms.Windows;

/// <summary>
/// Shell pages change at once on Windows, as on Android (Resources/anim): MAUI's navigation manager plays WinUI's
/// slide transition on every animated push and pop, which no app setting reaches. Pages appear complete, with no
/// motion of their own (<c>Motion</c>).
/// </summary>
internal sealed partial class QuietShellSectionHandler : ShellSectionHandler
{
	protected override StackNavigationManager CreateNavigationManager() =>
		new QuietNavigationManager(MauiContext ?? throw new InvalidOperationException("MauiContext cannot be null"));

	private sealed class QuietNavigationManager(IMauiContext mauiContext) : StackNavigationManager(mauiContext)
	{
		private static readonly SuppressNavigationTransitionInfo Suppress = new();

		protected override NavigationTransitionInfo? GetNavigationTransition(NavigationRequest args) => Suppress;
	}
}
