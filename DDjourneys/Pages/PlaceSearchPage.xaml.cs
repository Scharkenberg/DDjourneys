using DDjourneys.Controls;
using DDjourneys.Core.Diagnostics;
using DDjourneys.Support;

namespace DDjourneys.Pages;

public partial class PlaceSearchPage : FramedPage
{
	private readonly PlaceSearchViewModel _vm;

	// Shell hands the navigation query to the BindingContext when it is an
	// IQueryAttributable, so the page itself does not need to forward it.
	public PlaceSearchPage(PlaceSearchViewModel vm)
	{
		// The keyboard goes before the step back (it would stay up over the planner).
		Header.Back = () =>
		{
			HideKeyboard();
			return Shell.Current.GoToAsync("..");
		};
		InitializeComponent();
		Motion.Prepare(this);
		BindingContext = _vm = vm;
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

		// The field takes focus the moment it is in the window (no fixed delay).
		if (QueryEntry.IsLoaded)
		{
			_ = ShowKeyboardAsync(retry: true);
		}
		else
		{
			QueryEntry.Loaded += EntryLoaded;
		}
	}

	private void EntryLoaded(object? sender, EventArgs e)
	{
		QueryEntry.Loaded -= EntryLoaded;
		_ = ShowKeyboardAsync(retry: true);
	}

	private async Task ShowKeyboardAsync(bool retry)
	{
		try
		{
			if (!IsLoaded || QueryEntry.IsFocused) return;

			if (!QueryEntry.Focus())
			{
				DiagnosticLog.Write($"[Perf] search field refused focus{(retry ? ", once more in 120 ms" : "")}");

				if (retry)
				{
					Dispatcher.DispatchDelayed(TimeSpan.FromMilliseconds(120), () => _ = ShowKeyboardAsync(retry: false));
				}

				return;
			}

			await QueryEntry.ShowSoftInputAsync(CancellationToken.None);
		}
		catch (Exception ex) { DiagnosticLog.Write($"Focus failed: {ex.Message}"); }
	}

	/// <summary>Closes the keyboard before the page leaves, so the previous page never jumps under it.</summary>
	private void HideKeyboard()
	{
		try
		{
			QueryEntry.Unfocus();
			_ = QueryEntry.HideSoftInputAsync(CancellationToken.None);
		}
		catch (Exception ex) { DiagnosticLog.Write($"Hiding keyboard failed: {ex.Message}"); }
	}

	protected override bool OnBackButtonPressed()
	{
		HideKeyboard();
		return base.OnBackButtonPressed();
	}

	protected override void OnDisappearing()
	{
		HideKeyboard();
		base.OnDisappearing();
		_vm.Cancel(); // no request outlives the page
	}

	private void PlaceTapped(object? sender, TappedEventArgs e)
	{
		if (sender is BindableObject { BindingContext: PlaceRow place })
		{
			HideKeyboard();
			_vm.SelectPlaceCommand.Execute(place.Place);
		}
	}

	/// <summary>Enter (the keyboard's search key) takes the first place found.</summary>
	private void QueryCompleted(object? sender, EventArgs e)
	{
		if (_vm.Results.Count == 0) return;

		HideKeyboard();
		_vm.SelectPlaceCommand.Execute(_vm.Results[0].Place);
	}

	/// <summary>"My location" as the journey start.</summary>
	private void LocationTapped(object? sender, TappedEventArgs e)
	{
		HideKeyboard();
		_vm.UseLocationCommand.Execute(null);
	}

	/// <summary>A line row of the line search: shows the course of the whole line (the page stays under the map).</summary>
	private void LineTapped(object? sender, TappedEventArgs e)
	{
		if (sender is BindableObject { BindingContext: LineRow line })
		{
			HideKeyboard();
			_vm.SelectLineCommand.Execute(line);
		}
	}
}
