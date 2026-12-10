using Microsoft.Maui.Controls.Handlers;
using Microsoft.Maui.Platform;
using Microsoft.UI.Xaml.Media.Animation;

namespace DDjourneys.Platforms.Windows;

/// <summary>
/// Shell pages change at once on Windows, as on Android (Resources/anim): MAUI's navigation manager plays WinUI's
/// slide transition on every animated push and pop, which no app setting reaches. The content fade of
/// <c>Motion.EnterPage</c> is the only page motion left, and it follows the Animations setting.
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
