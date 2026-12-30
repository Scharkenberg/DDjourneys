using DDjourneys.Controls;

namespace DDjourneys.Support;

/// <summary>
/// One lent page inside its host (<see cref="PanePage"/>): the page's content, which keeps the page's view model, and the
/// page's own header (<see cref="Head"/>), which stands in the host's title row above it.
/// </summary>
internal sealed partial class PaneSlot : Grid
{
	private View? _content;

	public PaneSlot(PanePage page, PageHeader head, View? content)
	{
		Page = page;
		Head = head;
		_content = content;

		// The content no longer inherits the view model from its page.
		BindingContext = page.BindingContext;

		// The frame keeps off the bars; on iOS the content runs on under the title row and the tab bar, as on a page of its own.
		SafeAreaEdges = SafeAreaEdges.None;

		if (content is not null) Add(content);

		// Both hang outside their page, which is no longer an ancestor: they hear theme changes themselves. All of it was
		// just made, with the colours of this moment.
		foreach (VisualElement root in (VisualElement[])[this, head])
		{
			Theme.Track(root);
			Theme.Born(root);
		}
	}

	public PanePage Page { get; }

	public PageHeader Head { get; }

	/// <summary>
	/// What carries the tokens of the pane's width: the page's content, which was made with some of its own
	/// (<see cref="Narrow"/>). On the slot around it they would not reach what the content already says otherwise.
	/// </summary>
	public View Dressed => _content ?? this;

	/// <summary>Lets go of the page: hands the content back (it goes home to its page or is dropped).</summary>
	public View? Detach()
	{
		View? content = _content;
		_content = null;
		Head.BindingContext = null;

		if (content is not null)
		{
			Remove(content);
			content.BindingContext = null;
		}

		return content;
	}
}
