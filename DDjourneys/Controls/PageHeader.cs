using DDjourneys.Core.Diagnostics;
using DDjourneys.Localization;
using DDjourneys.Support;

namespace DDjourneys.Controls;

/// <summary>
/// The one page header: a back arrow (when there is somewhere to go back to), the page's title and the page's own
/// actions. Shell's title bar is off on every page and every page wears this header at the same height, so no page
/// change moves content up or down (a title bar on some pages and not on others moved everything by its height).
/// </summary>
public sealed partial class PageHeader : Grid
{
	private readonly IconButton _back;
	private readonly HorizontalStackLayout _actions = new() { Spacing = 0, VerticalOptions = LayoutOptions.Center };

	public PageHeader(Page page)
	{
		ColumnDefinitions = [new(GridLength.Auto), new(GridLength.Star), new(GridLength.Auto)];
		ColumnSpacing = 4;
		SetDynamicResource(PaddingProperty, "PadHeader");
		Dense.SetMinHeight(this, 40);

		_back = new IconButton { Glyph = IconGlyph.ArrowLeft, IsVisible = false };
		SemanticProperties.SetDescription(_back, LocalizationService.Current.CurrentStrings.Common.Back);
		_back.Clicked += async (_, _) =>
		{
			try
			{
				await (Back ?? PopAsync)();
			}
			catch (Exception ex) { DiagnosticLog.Write($"[Page] back failed: {ex.Message}"); }
		};

		var title =
			new Label
			{
				LineBreakMode = LineBreakMode.TailTruncation,
				MaxLines = 1,
				VerticalOptions = LayoutOptions.Center,
				StyleClass = ["Headline"]
			};
		SemanticProperties.SetHeadingLevel(title, SemanticHeadingLevel.Level1);
		title.SetBinding(Label.TextProperty, static (Page p) => p.Title, source: page);

		this.Add(_back, 0);
		this.Add(title, 1);
		this.Add(_actions, 2);
	}

	/// <summary>Whether the back arrow shows.</summary>
	public bool CanGoBack { get => _back.IsVisible; set => _back.IsVisible = value; }

	/// <summary>What the back arrow does; by default one step back in the Shell stack.</summary>
	public Func<Task>? Back { get; set; }

	/// <summary>The page's own buttons, right of the title.</summary>
	public IList<IView> Actions => _actions.Children;

	private static Task PopAsync() => Shell.Current is { } shell ? shell.GoToAsync("..") : Task.CompletedTask;

	/// <summary>
	/// Puts the header above whatever <paramref name="page"/> shows (call it in the constructor, before the content is
	/// set): the content moves into the row under the header before it has native views. For pages that are neither a
	/// <see cref="PanePage"/> nor a <see cref="PlainPage"/>, which build their header themselves.
	/// </summary>
	public static PageHeader Attach(ContentPage page)
	{
		var header = new PageHeader(page);
		Grid root = Frame(page, header);

		page.PropertyChanged += (_, e) =>
		{
			if (e.PropertyName != ContentPage.ContentProperty.PropertyName || page.Content is not { } content
				|| ReferenceEquals(content, root)) return;

			Grid.SetRow(content, 1);
			root.Add(content);
			page.Content = root;
		};
		page.Appearing += (_, _) => header.CanGoBack = Shell.Current?.Navigation.NavigationStack.Count > 1;

		return header;
	}

	/// <summary>The root of a page: the header in the first row, the content in the second.</summary>
	internal static Grid Frame(Page page, PageHeader header)
	{
		Shell.SetNavBarIsVisible(page, false);

		var root = new Grid { RowSpacing = 0, RowDefinitions = [new(GridLength.Auto), new(GridLength.Star)] };
		root.Add(header, 0, 0);

		return root;
	}
}
