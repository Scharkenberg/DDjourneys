namespace DDjourneys.Support;

/// <summary>A page outside the panes: it fades in with its sections cascading, and its view model is disposed once the
/// page is left for good.</summary>
public abstract class PlainPage : ContentPage
{
	/// <summary>Binds the view model; call it after InitializeComponent (the entrance needs the content).</summary>
	protected void Bind(object viewModel)
	{
		Motion.Prepare(this);
		BindingContext = viewModel;
	}

	protected override void OnNavigatedFrom(NavigatedFromEventArgs args)
	{
		base.OnNavigatedFrom(args);
		PageTeardown.DisposeIfLeft(args, this);
	}

	protected override void OnAppearing()
	{
		base.OnAppearing();
		Motion.EnterPage(this);
	}
}
