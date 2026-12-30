using DDjourneys.Core.Diagnostics;
using DDjourneys.Support;

namespace DDjourneys.Pages;

public partial class PlaceSearchPage : PanePage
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
			return Panes.ReturnAsync(this);
		};
		InitializeComponent();

		// A phone on its side: header, field and keyboard left no line for what is found. The field takes the title's place,
		// before anything has a native view, and keeps it when the phone is turned.
		if (!OperatingSystem.IsWindows() && Narrow.IsLow)
		{
			Area.Remove(Field);
			Field.MaximumWidthRequest = double.PositiveInfinity;
			Header.Take(Field);
		}

		Motion.Prepare(this);
		BindingContext = _vm = vm;
	}

	protected override void OnAppearing()
	{
		base.OnAppearing();
		Motion.EnterPage(this);
		_vm.Resume();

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
			if (!QueryEntry.IsLoaded || QueryEntry.IsFocused) return;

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
		HideKeyboard();
		_vm.TakeFirst();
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
