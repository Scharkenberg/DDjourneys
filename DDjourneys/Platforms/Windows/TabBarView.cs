using Microsoft.Maui.Controls.Handlers;
using Microsoft.Maui.Platform;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using DDjourneys.Support;
using AutomationProperties = Microsoft.UI.Xaml.Automation.AutomationProperties;
using Grid = Microsoft.UI.Xaml.Controls.Grid;

namespace DDjourneys.WinUI;

/// <summary>
/// A tab of the bar at the window's top: its icon, and its name only while it is the tab in front. WinUI draws an item
/// without content as the icon alone (its own "icon only" state), so nothing of its template is touched and four tabs fit
/// the narrowest window without a "More" menu. The name stays the tooltip and what a screen reader says.
/// </summary>
[Microsoft.UI.Xaml.Data.Bindable]
public sealed partial class TabItem : NavigationViewItem
{
	public static readonly DependencyProperty LabelProperty = DependencyProperty.Register(nameof(Label), typeof(object),
		typeof(TabItem), new PropertyMetadata(null, (item, _) => ((TabItem)item).Show()));

	public TabItem()
	{
		RegisterPropertyChangedCallback(IsSelectedProperty, (_, _) => Show());

		// The app's text size; the event is static, so only while the tab stands in a window.
		Loaded += (_, _) =>
		{
			Theme.Changed -= OnThemeChanged;
			Theme.Changed += OnThemeChanged;
			Show();
		};
		Unloaded += (_, _) => Theme.Changed -= OnThemeChanged;
	}

	public object? Label { get => GetValue(LabelProperty); set => SetValue(LabelProperty, value); }

	private void OnThemeChanged(object? sender, EventArgs e) => Show();

	private void Show()
	{
		string name = Label as string ?? string.Empty;

		FontSize = 14 * Theme.TextFactor;
		Content = IsSelected ? Label : null;
		AutomationProperties.SetName(this, name);
		ToolTipService.SetToolTip(this, IsSelected || name.Length == 0 ? null : name);
	}
}

/// <summary>The bar itself: as low as the density allows (WinUI's own 48 are a fifth more than its items need).</summary>
[Microsoft.UI.Xaml.Data.Bindable]
public sealed partial class TabBarView : MauiNavigationView
{
	// An item is 36 high with 2 around it.
	private const double Least = 40;

	private Grid? _row;
	private DependencyObject? _front;

	public TabBarView()
	{
		Loaded += (_, _) =>
		{
			Density.Changed -= OnDensityChanged;
			Density.Changed += OnDensityChanged;
			Fit();
		};
		Unloaded += (_, _) => Density.Changed -= OnDensityChanged;

		// A click on the tab one is on goes to its first page. The click that changes the tab raises both events, in either
		// order: the tab in front is noted behind them.
		SelectionChanged += (_, _) => DispatcherQueue.TryEnqueue(() => _front = SelectedItem is { } item ? ContainerFromMenuItem(item) : null);
		ItemInvoked += (sender, e) =>
		{
			if (e.InvokedItemContainer is { } tab && ReferenceEquals(tab, _front) && Microsoft.Maui.Controls.Shell.Current?.CurrentItem?.CurrentItem is { } section)
			{
				_ = TabRoots.ToRootAsync(section);
			}
		};
	}

	protected override void OnApplyTemplate()
	{
		base.OnApplyTemplate();
		_row = GetTemplateChild("TopNavGrid") as Grid;
		Fit();
	}

	private void OnDensityChanged(object? sender, EventArgs e) => Fit();

	private void Fit() => _row?.Height = Math.Max(Least, Density.Profile.Hit(Least));
}

/// <summary>Gives the shell's tabs the app's own bar.</summary>
internal sealed partial class TabBarHandler : ShellItemHandler
{
	protected override FrameworkElement CreatePlatformElement() => new TabBarView();
}
