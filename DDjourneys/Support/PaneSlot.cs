using System.Collections.Specialized;
using DDjourneys.Controls;
using DDjourneys.Localization;

namespace DDjourneys.Support;

/// <summary>
/// One lent page inside its host (<see cref="PanePage"/>): a slim header (the page's title, its toolbar items and a close
/// button on the right-most pane) above the page's content. The content keeps the page's view model. Back (the host's
/// header arrow, Android back) and close both close the right-most pane.
/// </summary>
internal sealed partial class PaneSlot : Grid
{
	private readonly Label _title;
	private readonly HorizontalStackLayout _actions;
	private readonly IconButton _close;
	private View? _content;

	public PaneSlot(PanePage page, View? content, Action close)
	{
		Page = page;
		_content = content;

		// The content no longer inherits the view model from its page.
		BindingContext = page.BindingContext;
		SafeAreaEdges = SafeAreaEdges.None;
		RowSpacing = 0;
		RowDefinitions.Add(new RowDefinition(GridLength.Auto));
		RowDefinitions.Add(new RowDefinition(GridLength.Auto));
		RowDefinitions.Add(new RowDefinition(GridLength.Star));

		_title =
			new Label
			{
				VerticalOptions = LayoutOptions.Center,
				LineBreakMode = LineBreakMode.TailTruncation,
				MaxLines = 1,
				StyleClass = ["Subtitle"]
			};
		SemanticProperties.SetHeadingLevel(_title, SemanticHeadingLevel.Level1);
		_title.SetBinding(Label.TextProperty, static (Page p) => p.Title, source: page);

		_actions = new HorizontalStackLayout { Spacing = 4, VerticalOptions = LayoutOptions.Center };

		_close =
			new IconButton
			{
				Glyph = IconGlyph.Close,
				TargetSize = 36,
				Command = new Command(close),
				IsVisible = false
			};

		var header =
			new Grid
			{
				ColumnSpacing = 4,
				Padding = new Thickness(16, 0, 8, 0),
				SafeAreaEdges = SafeAreaEdges.None
			};
		header.ColumnDefinitions.Add(new ColumnDefinition(GridLength.Star));
		header.ColumnDefinitions.Add(new ColumnDefinition(GridLength.Auto));
		header.ColumnDefinitions.Add(new ColumnDefinition(GridLength.Auto));
		// One fixed height for every pane header, whatever buttons it shows (actions, close).
		header.SetDynamicResource(HeightRequestProperty, "HitRow");
		header.Add(_title, 0);
		header.Add(_actions, 1);
		header.Add(_close, 2);

		this.Add(header, 0, 0);
		this.Add(new BoxView { StyleClass = ["Divider"] }, 0, 1);

		if (content is not null)
		{
			this.Add(content, 0, 2);
		}

		if (page.ToolbarItems is INotifyCollectionChanged items)
		{
			items.CollectionChanged += OnToolbarChanged;
		}

		UpdateActions();

		// The slot hangs outside its page, which is no longer an ancestor of the content: it hears theme changes itself.
		Theme.Revalidate(this);
	}

	public PanePage Page { get; }

	/// <summary><paramref name="close"/>: the close button (right-most pane).</summary>
	public void SetNavigation(bool close)
	{
		_close.IsVisible = close;
		SemanticProperties.SetDescription(_close, LocalizationService.Current.CurrentStrings.Common.Close);
	}

	/// <summary>Lets go of the page: unsubscribes and hands the content back (it goes home to its page or is dropped).</summary>
	public View? Detach()
	{
		_title.RemoveBinding(Label.TextProperty);

		if (Page.ToolbarItems is INotifyCollectionChanged items)
		{
			items.CollectionChanged -= OnToolbarChanged;
		}

		_actions.Clear();

		View? content = _content;
		_content = null;

		if (content is not null)
		{
			Remove(content);
		}

		return content;
	}

	private void OnToolbarChanged(object? sender, NotifyCollectionChangedEventArgs e) => UpdateActions();

	/// <summary>The page's toolbar items as small tonal buttons (a lent page has no toolbar of its own).</summary>
	private void UpdateActions()
	{
		_actions.Clear();

		foreach (ToolbarItem item in Page.ToolbarItems)
		{
			var button = new Button { Padding = new Thickness(12, 0), StyleClass = ["Tonal"] };
			button.SetBinding(Button.TextProperty, static (ToolbarItem i) => i.Text, source: item);
			Dense.SetMinHeight(button, 36);
			button.Clicked += (_, _) => ((IMenuItemController)item).Activate();

			_actions.Add(button);
		}

		_actions.IsVisible = _actions.Count > 0;
	}
}
