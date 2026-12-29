using System.ComponentModel;
using System.Runtime.CompilerServices;
using Microsoft.Maui.Controls.Handlers;
using Microsoft.Maui.Platform;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using DDjourneys.Support;
using AccessibilityView = Microsoft.UI.Xaml.Automation.Peers.AccessibilityView;
using AutomationProperties = Microsoft.UI.Xaml.Automation.AutomationProperties;
using Grid = Microsoft.UI.Xaml.Controls.Grid;

namespace DDjourneys.WinUI;

/// <summary>
/// A tab of the bar at the window's top: its icon, and its name only while it is the tab in front. WinUI draws an item
/// without content as the icon alone (its own "icon only" state), so nothing of its template is touched and four tabs fit
/// the narrowest window without a "More" menu. The name stays the tooltip and what a screen reader says.
/// MAUI's model of a tab is internal and has no generated bindings, so a {Binding} to it stays empty under Native AOT: its
/// values are read here instead. No tab has tabs below it, so its MenuItemsSource is left out.
/// </summary>
[Microsoft.UI.Xaml.Data.Bindable]
public sealed partial class TabItem : NavigationViewItem
{
	private const string ModelName = "Microsoft.Maui.Platform.NavigationViewItemViewModel, Microsoft.Maui";

	private static readonly Type? ModelType = Type.GetType(ModelName);

	private INotifyPropertyChanged? _model;
	private string _name = string.Empty;

	public TabItem()
	{
		DataContextChanged += (_, e) => Follow(ModelType?.IsInstanceOfType(e.NewValue) == true ? e.NewValue as INotifyPropertyChanged : null);
		RegisterPropertyChangedCallback(IsSelectedProperty, (_, _) =>
		{
			if (_model is { } model && GetIsSelected(model) != IsSelected) SetIsSelected(model, IsSelected);

			Show();
		});

		// The app's text size; the event is static, so only while the tab stands in a window.
		Loaded += (_, _) =>
		{
			Theme.Changed -= OnThemeChanged;
			Theme.Changed += OnThemeChanged;
			Show();
		};
		Unloaded += (_, _) => Theme.Changed -= OnThemeChanged;
	}

	private void OnThemeChanged(object? sender, EventArgs e) => Show();

	private void Follow(INotifyPropertyChanged? model)
	{
		if (ReferenceEquals(model, _model)) return;

		_model?.PropertyChanged -= OnModelChanged;
		_model = model;

		if (model is null) return;

		model.PropertyChanged += OnModelChanged;
		AutomationProperties.SetAutomationId(this, GetAutomationId(model) ?? string.Empty);
		AutomationProperties.SetAccessibilityView(this, GetAccessibilityView(model));
		Icon = GetIcon(model);
		IsSelected = GetIsSelected(model);
		TakeState(model);
	}

	private void OnModelChanged(object? sender, PropertyChangedEventArgs e)
	{
		if (_model is not { } model) return;

		switch (e.PropertyName)
		{
			case "Icon": Icon = GetIcon(model); break;
			case "AutomationId": AutomationProperties.SetAutomationId(this, GetAutomationId(model) ?? string.Empty); break;
			case "AccessibilityView": AutomationProperties.SetAccessibilityView(this, GetAccessibilityView(model)); break;
			case "Content" or "IsEnabled" or "Background": TakeState(model); break;
		}
	}

	private void TakeState(object model)
	{
		_name = GetContent(model) as string ?? string.Empty;
		IsEnabled = GetIsEnabled(model);
		Background = GetBackground(model);
		Show();
	}

	private void Show()
	{
		FontSize = 14 * Theme.TextFactor;
		Content = IsSelected ? _name : null;
		AutomationProperties.SetName(this, _name);
		ToolTipService.SetToolTip(this, IsSelected || _name.Length == 0 ? null : _name);
	}

	[UnsafeAccessor(UnsafeAccessorKind.Method, Name = "get_Content")]
	private static extern object? GetContent([UnsafeAccessorType(ModelName)] object model);

	[UnsafeAccessor(UnsafeAccessorKind.Method, Name = "get_Icon")]
	private static extern IconElement? GetIcon([UnsafeAccessorType(ModelName)] object model);

	[UnsafeAccessor(UnsafeAccessorKind.Method, Name = "get_Background")]
	private static extern Microsoft.UI.Xaml.Media.Brush? GetBackground([UnsafeAccessorType(ModelName)] object model);

	[UnsafeAccessor(UnsafeAccessorKind.Method, Name = "get_AutomationId")]
	private static extern string? GetAutomationId([UnsafeAccessorType(ModelName)] object model);

	[UnsafeAccessor(UnsafeAccessorKind.Method, Name = "get_AccessibilityView")]
	private static extern AccessibilityView GetAccessibilityView([UnsafeAccessorType(ModelName)] object model);

	[UnsafeAccessor(UnsafeAccessorKind.Method, Name = "get_IsEnabled")]
	private static extern bool GetIsEnabled([UnsafeAccessorType(ModelName)] object model);

	[UnsafeAccessor(UnsafeAccessorKind.Method, Name = "get_IsSelected")]
	private static extern bool GetIsSelected([UnsafeAccessorType(ModelName)] object model);

	[UnsafeAccessor(UnsafeAccessorKind.Method, Name = "set_IsSelected")]
	private static extern void SetIsSelected([UnsafeAccessorType(ModelName)] object model, bool value);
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
