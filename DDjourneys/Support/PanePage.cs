using DDjourneys.Controls;
using DDjourneys.Core.Diagnostics;
using DDjourneys.Localization;

namespace DDjourneys.Support;

/// <summary>
/// The base of every page: one that can show the pages opened from it beside itself. The current Shell page is the host: a
/// page opened from it (<see cref="Panes"/>) is not pushed but lent to it, and its content shows in the next column, its
/// header beside the host's in one title row. The host shows the deepest pages of its chain that fit
/// (<see cref="PaneRules.MinPaneWidth"/> per pane, up to <see cref="PaneRules.MaxPanes"/>), in a narrow window the last one
/// alone; each further step moves the chain one column to the left. iOS pushes in a narrow window (UIKit's own back swipe). Back (Android back and gesture, the arrow in
/// the first column when something lies before it, the cross of the last one) closes the deepest pane first. The host owns
/// the chain. Another window width shows more or fewer of it and builds nothing anew; only pages iOS has pushed become panes
/// in a wide window as new instances on the same view models: native views are never moved from one page to another. The frame (<see cref="PaneFrame"/>) is one grid; across a fold (<see cref="Folds"/>) the panes sit
/// on either side of it, and a vertical fold always shows at least two panes.
/// </summary>
public abstract partial class PanePage : FramedPage
{
	private const uint MoveDuration = 120;

	private readonly List<PaneSlot> _slots = [];
	private readonly PaneFrame _frame;
	private View? _own;
	private List<(View View, double FromX, bool Fade)> _moving = [];
	private int _capacity = 1;
	private PanePage? _host;
	private bool _wide;
	private bool _appeared;
	private bool _shownAsPane;
	private bool _ownShown = true;
	private bool _gone;
	private bool _evaluationQueued;
	private double _outdated;

	protected PanePage()
	{
		// The frame is under the header from the start; the page's own content goes into it when XAML sets it, so it
		// never has to move later (moving a view that already has native views breaks its layout on Windows).
		_frame = new PaneFrame(Heads);

		// Another fold or density: how many panes fit is decided again.
		_frame.RoomChanged += (_, _) => QueueEvaluation();

		base.Place(_frame);
		Header.Back = GoBackAsync;

		Theme.Track(this);
	}

	/// <summary>The page's own buttons in its header, right of the title.</summary>
	public IList<IView> HeaderActions => Header.Actions;

	/// <summary>The page that dialogs and popups go to: the host while lent.</summary>
	internal ContentPage DialogPage => _host ?? (ContentPage)this;

	/// <summary>
	/// State that is not in the view model, as a navigation query: a new instance of the page gets it when the page
	/// moves between Shell stack and panes. Pages whose state lives in their view model need nothing.
	/// </summary>
	protected internal virtual IDictionary<string, object>? RecreationQuery => null;

	/// <summary>
	/// The answer of a place search leads to another one (the start, then the destination): the page takes the answer and
	/// says what the open search is to ask next. Null: the search closes and the answer comes the usual way.
	/// </summary>
	protected internal virtual ShellNavigationQueryParameters? NextQuestion(IDictionary<string, object> answer) => null;

	/// <summary>The page is done and about to close.</summary>
	protected internal virtual void OnReturning() { }

	/// <summary>
	/// The route the page was opened by. Kept here for a page made anew: with the route on the page itself, Shell pushes
	/// another, empty page of that route in its place (Routing.GetOrCreateContent).
	/// </summary>
	internal string OpenedAs { get => field ?? Routing.GetRoute(this); set; }

	internal bool IsWide => _wide;

	/// <summary>Shown as a pane of another page (never pushed, no window of its own).</summary>
	internal bool IsLent => _host is not null;

	/// <summary>Panes lent to this page; Back closes the deepest.</summary>
	internal int PaneCount => _slots.Count;

	/// <summary>The page's content while lent (it hangs in the host's frame).</summary>
	internal View? LentContent { get; private set; }

	/// <summary>How many panes fit now.</summary>
	internal int Capacity => _capacity;

	// ---------------------------------------------------------------- dialogs (a lent page has no window)

	/// <summary>Opens a page from this one (a pane beside it in a wide window, see Panes); a failure is shown.</summary>
	/// <param name="atEnd">It belongs to nothing that is open: after everything, so that Back leads to what was there.</param>
	protected async Task NavigateAsync(string route, ShellNavigationQueryParameters parameters, bool atEnd = false)
	{
		try
		{
			await Panes.GoToAsync(route, parameters, atEnd ? null : this);
		}
		catch (Exception ex)
		{
			DiagnosticLog.Write($"Navigation to '{route}' failed:\n{ex}");

			CommonStrings common = LocalizationService.Current.CurrentStrings.Common;
			await DisplayAlertAsync(common.NavigationError, UserError.Text(ex), common.Ok);
		}
	}

	public new Task DisplayAlertAsync(string? title, string? message, string cancel) =>
		_host is { } host
			? host.DisplayAlertAsync(title, message, cancel)
			: base.DisplayAlertAsync(title!, message!, cancel);

	public new Task<bool> DisplayAlertAsync(string? title, string? message, string? accept, string cancel) =>
		_host is { } host
			? host.DisplayAlertAsync(title, message, accept, cancel)
			: base.DisplayAlertAsync(title!, message!, accept!, cancel);

	public new Task<string> DisplayActionSheetAsync(string? title, string? cancel, string? destruction, params string[] buttons) =>
		_host is { } host
			? host.DisplayActionSheetAsync(title, cancel, destruction, buttons)
			: base.DisplayActionSheetAsync(title!, cancel!, destruction!, buttons);

	// ---------------------------------------------------------------- content

	/// <summary>The page's own content is the first pane of the frame.</summary>
	protected override void Place(View body)
	{
		_own = body;

		// A narrow window: the page is made with its tokens, not corrected after its first layout.
		if (Shell.Current?.CurrentPage?.Width is double width and > 0) Narrow.Fit(body, width);

		_frame.Insert(0, body);
	}

	/// <summary>
	/// A long page shows its first sections at once; the others, further down, get their native views once it stands on
	/// screen, one per pass of the UI loop, so that a tap or a scroll never waits for all of them. Call it in the
	/// constructor, before the view model is set.
	/// </summary>
	private protected void HoldBackAfter(int first, Action? shown = null)
	{
		View? body = Body is RefreshView refresh ? refresh.Content : Body;

		if (body is not ScrollView { Content: VerticalStackLayout sections } || sections.Count <= first) return;

		List<IView> rest = [.. sections.Skip(first)];

		foreach (IView section in rest) sections.Remove(section);

		void Shown(object? sender, EventArgs e)
		{
			sections.Loaded -= Shown;
			sections.Dispatcher.DispatchDelayed(TimeSpan.FromMilliseconds(48), () =>
			{
				shown?.Invoke();
				AddNext(0);
			});
		}

		void AddNext(int index)
		{
			sections.Add(rest[index]);

			if (index + 1 < rest.Count) sections.Dispatcher.Dispatch(() => AddNext(index + 1));
		}

		sections.Loaded += Shown;
	}

	// ---------------------------------------------------------------- lifecycle

	protected override void OnAppearing()
	{
		base.OnAppearing();

		if (_host is null)
		{
			_appeared = true;
			SyncPanes();
			QueueEvaluation();
			Panes.NotifyBackChanged();
		}
	}

	protected override void OnDisappearing()
	{
		if (_host is null)
		{
			_appeared = false;
			SyncPanes();
		}

		base.OnDisappearing();
	}

	protected override void OnSizeAllocated(double width, double height)
	{
		base.OnSizeAllocated(width, height);
		QueueEvaluation();
	}

	/// <summary>The header's back arrow: the deepest pane first, then one step back in the Shell stack.</summary>
	private Task GoBackAsync() =>
		ClosePane() || Shell.Current is not { } shell ? Task.CompletedTask : shell.GoToAsync("..");

	/// <summary>Android back closes the right pane first.</summary>
	protected override bool OnBackButtonPressed() => ClosePane() || base.OnBackButtonPressed();

	/// <summary>A page popped or replaced is gone; one that a new instance took over from (panes) or whose tab was left is not.</summary>
	protected override void OnNavigatedFrom(NavigatedFromEventArgs args)
	{
		base.OnNavigatedFrom(args);

		if (_host is null && !_gone && !Panes.IsRearranging && PageTeardown.IsLeavingForGood(args, this))
		{
			LeaveForGood();
		}
	}

	protected internal override void OnLeftUnseen()
	{
		if (_host is null && !Panes.IsRearranging) LeaveForGood();
	}

	/// <summary>The page is gone for good: by default its view model is disposed.</summary>
	protected virtual void OnLeftForGood()
	{
		if (BindingContext is DisposableViewModel viewModel)
		{
			viewModel.Dispose();
		}
	}

	/// <summary>A new instance of the page took over its view model: let go of the view model without disposing it.</summary>
	protected virtual void OnRetired() { }

	internal void LeaveForGood()
	{
		if (_gone) return;

		_gone = true;

		while (_slots.Count > 0)
		{
			Drop(_slots[^1]);
		}

		OnLeftForGood();
	}

	internal void Retire()
	{
		if (_gone) return;

		_gone = true;
		OnRetired();
	}

	/// <summary>A lent page is told when it becomes visible or hidden, as if it were a page of its own.</summary>
	private void SetShownAsPane(bool shown)
	{
		if (_shownAsPane == shown) return;

		_shownAsPane = shown;

		if (shown)
		{
			OnAppearing();
		}
		else
		{
			OnDisappearing();
		}
	}

	/// <summary>Whether the page's own content is in view. A wide window hides it behind deeper panes of the
	/// chain (Back brings it back); the page itself stays the current one, so a page with work of its own asks
	/// here instead of running it while nobody looks.</summary>
	protected bool IsOwnVisible => _ownShown;

	/// <summary>The page's own content was hidden behind deeper panes of its chain, or came back into view. A
	/// lent page is told through OnAppearing/OnDisappearing instead; this is for the page the chain stands on.</summary>
	protected virtual void OnOwnVisibility(bool shown) { }

	/// <summary>The page that now stands right of this one (null: none, or a window without panes): a list marks what is open there.</summary>
	protected virtual void OnBeside(PanePage? next) { }

	private void SyncPanes()
	{
		foreach (PaneSlot slot in _slots)
		{
			slot.Page.SetShownAsPane(_appeared && slot.IsVisible);
		}
	}

	// ---------------------------------------------------------------- width

	internal void QueueEvaluation()
	{
		if (_host is not null || _gone || _evaluationQueued) return;

		_evaluationQueued = true;

		// Never rearrange inside a layout pass.
		Dispatcher.Dispatch(
			() =>
			{
				_evaluationQueued = false;
				ShowHeads();
				Evaluate();
			});
	}

	/// <summary>
	/// The title row: every page in view has its header above its column. The arrow stands in the first one when something
	/// lies before it (a page under this one, or one of the chain that has no room), the cross on the last one.
	/// </summary>
	private void ShowHeads()
	{
		// Asked of the stack in front, so only the page in front may ask (the others do when they appear).
		bool inFront = ReferenceEquals(Shell.Current?.CurrentPage, this);

		foreach (PageHeader head in Heads.Children.Cast<PageHeader>())
		{
			head.IsVisible = _frame.Heads.Contains(head);
			// Alone in view it has the arrow, no cross beside it.
			head.Close = _capacity > 1 && _slots.Count > 0 && ReferenceEquals(head, _slots[^1].Head) ? CloseLast : null;

			if (inFront) head.CanGoBack = ReferenceEquals(head, _frame.Heads[0]) && (HasWayBack || !_ownShown);
		}
#if IOS
		LayOutHeader();
#endif
	}

	private void CloseLast() => ClosePane();

#if IOS
	private protected override View LeadingHead => _frame is { Heads: [View first, ..] } ? first : Header;
#endif

	private void Evaluate()
	{
		if (_host is not null
			|| _gone
			|| Panes.IsRearranging
			|| Width <= 0
			|| Width == _outdated
			|| !ReferenceEquals(Shell.Current?.CurrentPage, this))
		{
			return;
		}

		// Width, and a vertical fold (book posture, a dual screen: always one pane on each side of it).
		int previous = _capacity;
		_capacity = _frame.Capacity(previous);
		_wide = _capacity >= 2;

		try
		{
#if IOS
			if (_wide && _slots.Count == 0) Panes.Gather(this, _capacity);
#endif
			if (_slots.Count > 0 && _capacity != previous)
			{
				// More or fewer panes fit: the same chain, more or fewer of it shown (no motion for a resize).
				Arrange(animate: false);
			}
		}
		catch (Exception ex) { DiagnosticLog.Write($"[Panes] rearranging failed: {ex}"); }
	}

	/// <summary>
	/// The window is about to get another width (a turned phone): the panes that will fit stand before the first layout, so no
	/// frame shows the old number of them. <see cref="Evaluate"/> corrects it where the guess was wrong.
	/// </summary>
	internal void Expect(double width)
	{
		if (width <= 0 || Folds.Possible) return;

		int fits = PaneRules.Columns(width, _capacity);

		if (fits == _capacity) return;

		if (_slots.Count == 0)
		{
#if IOS
			if (fits >= 2) Panes.Gather(this, fits);
#endif
			return;
		}

		_capacity = fits;
		_wide = fits >= 2;
		AwaitLayout();
		Arrange(animate: false);
	}

	/// <summary>Until the layout has run the page still has its old width, and an evaluation would bring the old panes back.</summary>
	private void AwaitLayout()
	{
		_outdated = Width;
		Dispatcher.DispatchDelayed(TimeSpan.FromMilliseconds(500), () =>
		{
			_outdated = 0;
			QueueEvaluation();
		});
	}

	// ---------------------------------------------------------------- chain

	/// <summary>Position of <paramref name="source"/> (a page or its view model) in the chain: 0 is this page, -1 not found.</summary>
	internal int IndexOf(object? source)
	{
		if (source is null) return -1;

		if (ReferenceEquals(source, this) || ReferenceEquals(source, BindingContext)) return 0;

		for (int i = 0; i < _slots.Count; i++)
		{
			PanePage page = _slots[i].Page;

			if (ReferenceEquals(source, page) || ReferenceEquals(source, page.BindingContext)) return i + 1;
		}

		return -1;
	}

	internal PanePage PageAt(int index) => index == 0 ? this : _slots[index - 1].Page;

	/// <summary>Shows <paramref name="page"/> right of the chain position <paramref name="index"/>; panes further right are closed.</summary>
	internal void Open(PanePage page, int index)
	{
		while (_slots.Count > index)
		{
			Drop(_slots[^1]);
		}

		Adopt(page);
		Arrange();

		// A search goes to its field.
		if (SystemAccessibility.ScreenReader && page is not Pages.PlaceSearchPage) _slots[^1].Head.Announce();
	}

	/// <summary>Closes the pane at the chain position <paramref name="index"/> and everything right of it.</summary>
	internal void CloseFrom(int index)
	{
		while (_slots.Count > index)
		{
			Drop(_slots[^1]);
		}

		ClosePane();
	}

	/// <summary>Closes the right-most pane (animated). False when there is none.</summary>
	internal bool ClosePane()
	{
		if (_slots.Count == 0) return false;

		PaneSlot slot = _slots[^1];
		_slots.RemoveAt(_slots.Count - 1);
		Heads.Remove(slot.Head);
		slot.InputTransparent = true;

		// A page one comes back to has been there all along: it stands there at once, only new ones fade in.
		Motion.QuietEntrances(400);
		Arrange(animate: _capacity > 1);
		_ = RetireSlotAsync(slot);

		return true;
	}

	/// <summary>Closes every pane at once (the app goes back to the start).</summary>
	internal void CloseAllPanes()
	{
		if (_slots.Count == 0) return;

		while (_slots.Count > 0)
		{
			Drop(_slots[^1]);
		}

		Arrange();
	}

#if IOS
	/// <summary>Narrow to wide: new instances of the pages taken off the Shell stack become panes.</summary>
	internal void Gather(IReadOnlyList<PanePage> pages, int capacity)
	{
		_wide = true;
		_capacity = Math.Max(2, capacity);

		foreach (PanePage page in pages)
		{
			Adopt(page);
		}

		AwaitLayout();
		Arrange(animate: false);
	}
#endif

	/// <summary>The page's own content leaves its (never shown) frame for a pane.</summary>
	private View? TakeContent()
	{
		View? content = _own;
		_own = null;

		if (content is not null)
		{
			// Its view model stays while it has no parent, else every binding would run empty and then again.
			content.BindingContext = BindingContext;
			_frame.Remove(content);
		}

		return content;
	}

	private void Adopt(PanePage page)
	{
		View? content = page.TakeContent();
		page._host = this;
		page.LentContent = content;
		// Like the content, it keeps its view model while it has no parent.
		page.Header.BindingContext = page.BindingContext;
		page.Heads.Remove(page.Header);
		page.Header.Back = GoBackAsync;

		var slot = new PaneSlot(page, page.Header, content);
		_slots.Add(slot);
		_frame.Add(slot);
		Heads.Add(slot.Head);
	}

	private void TakeDown(PaneSlot slot)
	{
		slot.Detach();
		Heads.Remove(slot.Head);
		_frame.Remove(slot);
	}

	/// <summary>Removes a pane without motion and lets its page go.</summary>
	private void Drop(PaneSlot slot)
	{
		_slots.Remove(slot);
		slot.Page.SetShownAsPane(false);
		TakeDown(slot);
		slot.Page.LeaveForGood();
	}

	private async Task RetireSlotAsync(PaneSlot slot)
	{
		slot.Page.SetShownAsPane(false);

		// Alone in view it goes at once, as a page does.
		if (_capacity > 1 && PaneWidth(_capacity) > 0)
		{
			try
			{
				await Task.WhenAll(slot.TranslateToAsync(PaneWidth(_capacity), 0, 120, Curves.Accelerate),
					slot.FadeToAsync(0, 100, Curves.Accelerate));
			}
			catch (Exception ex) { DiagnosticLog.Write($"Pane exit skipped: {ex.Message}"); }
		}
		else
		{
			// Taking its views apart costs up to 80 ms (Xiaomi 15): what lay under it comes to the screen first.
			slot.IsVisible = false;
			await Task.Delay(150);
		}

		TakeDown(slot);
		slot.Page.LeaveForGood();
	}

	// ---------------------------------------------------------------- layout and motion

	/// <summary>
	/// Shows the deepest pages of the chain that fit (or the page alone) and keeps back, headers and lifecycle in step.
	/// </summary>
	private void Arrange(bool animate = true)
	{
		List<View> chain = [];

		if (_own is not null)
		{
			chain.Add(_own);
		}

		chain.AddRange(_slots);

		if (chain.Count == 0) return;

		int shown = _slots.Count == 0 ? 1 : Math.Clamp(_capacity, 1, chain.Count);
		List<View> visible = chain.GetRange(chain.Count - shown, shown);

		// Where each pane is on screen now (a running motion included), before the cells change.
		Dictionary<View, double> before = [];

		foreach (View view in chain)
		{
			if (view.IsVisible && view.Width > 0)
			{
				before[view] = view.X + view.TranslationX;
			}
		}

		foreach (View view in chain)
		{
			view.IsVisible = visible.Contains(view);
		}

		if (before.Keys.Any(view => !view.IsVisible)) PressFeedback.Settle();

		bool ownShown = _own?.IsVisible ?? _ownShown;

		if (ownShown != _ownShown)
		{
			_ownShown = ownShown;
			OnOwnVisibility(ownShown);
		}

		_frame.Layout(visible, [.. visible.Select(HeadOf)]);

		ShowHeads();

		for (int i = 0; i <= _slots.Count; i++) PageAt(i).OnBeside(i < _slots.Count ? _slots[i].Page : null);

		Animate(visible, before, animate);

		SyncPanes();
		Panes.NotifyBackChanged();
	}

	/// <summary>
	/// One motion for all panes (FLIP): each pane that stays starts where it was on screen and glides into its new cell; a
	/// new deepest pane slides in from the right, a pane coming back into view on the left fades in. The new cells are
	/// known exactly (<see cref="PaneFrame.LeftOf"/>), so the start offset is set in the same pass as the cell and no frame
	/// shows a pane in the wrong place. A single animation drives every pane, so they move in step; a new arrangement
	/// takes over from a running one where it stands. Every header moves with its pane. Entrances inside the panes stay quiet
	/// meanwhile.
	/// </summary>
	private void Animate(List<View> visible, Dictionary<View, double> before, bool animate)
	{
		// One pane is a page: it fades in like one and nothing glides.
		if (visible.Count == 1)
		{
			FinishMotion();
			if (animate && !before.ContainsKey(visible[0])) Motion.EnterPane(visible[0]);
			return;
		}

		if (!animate || before.Count == 0)
		{
			FinishMotion();
			return;
		}

		List<(View View, double FromX, bool Fade)> items = [];

		for (int i = 0; i < visible.Count; i++)
		{
			View view = visible[i];

			if (before.TryGetValue(view, out double was))
			{
				double offset = was - _frame.LeftOf(i);

				if (Math.Abs(offset) > 0.5)
				{
					items.Add((view, offset, false));
				}
			}
			else
			{
				items.Add((view, i == visible.Count - 1 ? 48 : 0, true));
			}
		}

		RunMotion(items);
	}

	private void RunMotion(List<(View View, double FromX, bool Fade)> items)
	{
		FinishMotion();

		if (items.Count == 0) return;

		Motion.QuietEntrances(MoveDuration + 200);

		foreach ((View view, double from, bool fade) in items)
		{
			view.CancelAnimations();
			Move(view, from);

			if (fade) Show(view, 0);
		}

		_moving = items;

		var motion =
			new Animation(
				progress =>
				{
					foreach ((View view, double from, bool fade) in items)
					{
						Move(view, from * (1 - progress));

						if (fade) Show(view, Math.Min(1, progress * 1.6));
					}
				},
				0,
				1,
				Curves.Decelerate);

		motion.Commit(_frame, PaneMotion, 16, MoveDuration, finished: (_, _) => Settle(items));
	}

	/// <summary>The header of a pane, or of the page's own content.</summary>
	private PageHeader HeadOf(View pane) => (pane as PaneSlot)?.Head ?? Header;

	private void Move(View pane, double x) => pane.TranslationX = HeadOf(pane).TranslationX = x;

	private void Show(View pane, double opacity) => pane.Opacity = HeadOf(pane).Opacity = opacity;

	private const string PaneMotion = "DDjourneysPanes";

	/// <summary>Ends a running pane motion with every pane in place.</summary>
	private void FinishMotion()
	{
		List<(View View, double FromX, bool Fade)> running = _moving;
		_moving = [];

		if (running.Count > 0)
		{
			_frame.AbortAnimation(PaneMotion);
			Settle(running);
		}
	}

	private void Settle(List<(View View, double FromX, bool Fade)> items)
	{
		foreach ((View view, _, _) in items)
		{
			Move(view, 0);
			Show(view, 1);
		}
	}

	/// <summary>One column (the page's width before the frame has been laid out).</summary>
	private double PaneWidth(int columns) => (_frame.Width > 0 ? _frame.Width : Width) / Math.Max(1, columns);
}
