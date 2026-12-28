namespace DDjourneys.Support;

/// <summary>A page that only binds its view model and fades in (settings, lists).</summary>
public abstract class PlainPage : PanePage
{
	/// <summary>Sections a long page is opened with; more than a phone shows at once.</summary>
	private const int FirstSections = 6;

	/// <summary>Binds the view model; call it after InitializeComponent (the entrance needs the content).</summary>
	protected void Bind(object viewModel)
	{
		Motion.Prepare(this);
		HoldBackTheRest();
		BindingContext = viewModel;
	}

	protected override void OnAppearing()
	{
		base.OnAppearing();
		Motion.EnterPage(this);
	}

	/// <summary>A long page shows its first sections at once; the others, further down, get their native views a moment later.</summary>
	private void HoldBackTheRest()
	{
		if (Body is not ScrollView { Content: VerticalStackLayout sections } || sections.Count <= FirstSections) return;

		List<IView> rest = [.. sections.Skip(FirstSections)];

		foreach (IView section in rest) sections.Remove(section);

		void Shown(object? sender, EventArgs e)
		{
			sections.Loaded -= Shown;
			sections.Dispatcher.DispatchDelayed(TimeSpan.FromMilliseconds(48), () =>
			{
				foreach (IView section in rest) sections.Add(section);
			});
		}

		sections.Loaded += Shown;
	}
}
