using DDjourneys.Support;

namespace DDjourneys.Pages;

public partial class DisruptionsPage : PlainPage
{
	private readonly DisruptionsViewModel _vm;

	// Shell hands the navigation query to the BindingContext (IQueryAttributable).
	public DisruptionsPage(DisruptionsViewModel vm)
	{
		InitializeComponent();
		PageSides.Widen(Area);

		// As in the place search: beside the keyboard of a phone on its side no disruption was left to see. The switch goes
		// along, and "your lines" are named only when they have something.
		if (!OperatingSystem.IsWindows() && Narrow.IsLow)
		{
			Above.Remove(Field);
			Header.Take(Field);

			Above.Remove(ShortTerm);
#if IOS
			// The glass around it is as high as what it holds: a height that did not count left a stripe through the words.
			ShortTerm.Margin = new Thickness(14, 0, 4, 0);
			Dense.SetMinHeight(ShortTerm, 36);
#else
			ShortTerm.Margin = new Thickness(0, -8, 8, -8);
#endif
			ShortTerm.VerticalOptions = LayoutOptions.Center;
			HeaderActions.Add(ShortTerm);
			Above.SetBinding(IsVisibleProperty, static (DisruptionsViewModel model) => model.IsLimited);

			YourLinesNote.RemoveBinding(IsVisibleProperty);
			YourLinesNote.IsVisible = false;
			YourLinesTitle.SetBinding(IsVisibleProperty, static (DisruptionsViewModel model) => model.HasYourLines);
		}

		Bind(_vm = vm);
	}

	protected override void OnAppearing()
	{
		base.OnAppearing();

		Gaps.ItemSpacing = Density.Profile.SpaceM;
	}

	protected override void OnDisappearing()
	{
		_vm.Fold();

		base.OnDisappearing();
	}
}
