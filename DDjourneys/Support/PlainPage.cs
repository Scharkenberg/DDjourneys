namespace DDjourneys.Support;

/// <summary>A page that only binds its view model and fades in (settings, lists).</summary>
public abstract class PlainPage : PanePage
{
	/// <summary>Binds the view model; call it after InitializeComponent (the entrance needs the content).</summary>
	protected void Bind(object viewModel)
	{
		Motion.Prepare(this);
		HoldBackAfter(6);
		BindingContext = viewModel;
	}

	protected override void OnAppearing()
	{
		base.OnAppearing();
		Motion.EnterPage(this);
	}
}
