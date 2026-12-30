using DDjourneys.Support;

namespace DDjourneys.Controls;

/// <summary>
/// Placeholder cards in the shape of a journey card, shown while connections load. They breathe (a slow fade between
/// two opacities) so the wait reads as "something is coming" rather than "nothing is there". With animations off
/// they stay still.
/// </summary>
public sealed partial class Skeleton : ContentView
{
	public static readonly BindableProperty CountProperty = BindableProperty.Create(nameof(Count),
		typeof(int), typeof(Skeleton), 3, propertyChanged: (bindable, _, _) => ((Skeleton)bindable).Build());

	private bool _breathing;

	public Skeleton()
	{
		Build();
		Loaded += (_, _) => _ = BreatheAsync();
	}

	protected override void OnPropertyChanged([System.Runtime.CompilerServices.CallerMemberName] string? propertyName = null)
	{
		base.OnPropertyChanged(propertyName);

		if (propertyName == nameof(IsVisible)) _ = BreatheAsync();
	}

	/// <summary>Only while someone waits and looks: hidden, unloaded or minimised it ends.</summary>
	private async Task BreatheAsync()
	{
		if (_breathing) return;

		_breathing = true;

		while (IsVisible && IsLoaded && Motion.Enabled && AppVisibility.IsShown)
		{
			long started = Environment.TickCount64;

			await this.FadeToAsync(0.45, 1000, Curves.Emphasized);
			await this.FadeToAsync(1, 1000, Curves.Emphasized);

			// MAUI jumps to the end while the system allows no animations (battery saver): do not spin.
			if (Environment.TickCount64 - started < 1500) break;
		}

		_breathing = false;
	}

	/// <summary>Number of placeholder cards.</summary>
	public int Count { get => (int)GetValue(CountProperty); set => SetValue(CountProperty, value); }

	private void Build()
	{
		var stack = new VerticalStackLayout { Spacing = 10 };

		for (int i = 0; i < Math.Clamp(Count, 1, 6); i++)
		{
			stack.Add(Card(i));
		}

		Content = stack;
	}

	private static Border Card(int index)
	{
		// Slightly different widths per card, so the stack does not look stamped.
		double[] stops = [150, 120, 170];
		double stop = stops[index % stops.Length];

		var times = new Grid
		{
			ColumnDefinitions =
			[
				new ColumnDefinition(GridLength.Auto),
				new ColumnDefinition(GridLength.Star),
				new ColumnDefinition(GridLength.Auto)],
			ColumnSpacing = 12
		};

		times.Add(Bar(56, 24), 0);
		times.Add(Bar(double.NaN, 4, 2), 1);
		times.Add(Bar(56, 24), 2);

		var places = new Grid
		{
			ColumnDefinitions =
			[
				new ColumnDefinition(GridLength.Star),
				new ColumnDefinition(GridLength.Star)]
		};

		places.Add(Bar(stop, 12), 0);

		View end = Bar(stop * 0.8, 12);

		end.HorizontalOptions = LayoutOptions.End;
		places.Add(end, 1);

		var chips = new HorizontalStackLayout { Spacing = 6 };

		chips.Add(Bar(70, 26, 13));
		chips.Add(Bar(46, 26, 13));
		chips.Add(Bar(90, 26, 13));

		View facts = Bar(80, 12);
		facts.HorizontalOptions = LayoutOptions.Center;

		var body = new VerticalStackLayout { Spacing = 8 };

		body.Add(times);
		body.Add(places);
		body.Add(facts);
		body.Add(chips);

		var card = new Border
		{
			Content = body,
			StrokeThickness = 0,
			StrokeShape = Corners.CardShape
		};

		card.SetDynamicResource(VisualElement.BackgroundColorProperty, "Surface");
		card.SetDynamicResource(Border.PaddingProperty, "PadCard");

		return card;
	}

	private static BoxView Bar(double width, double height, double corner = 4)
	{
		var bar = new BoxView
		{
			HeightRequest = height,
			CornerRadius = corner,
			HorizontalOptions = double.IsNaN(width) ? LayoutOptions.Fill : LayoutOptions.Start,
			VerticalOptions = LayoutOptions.Center
		};

		if (!double.IsNaN(width))
		{
			bar.WidthRequest = width;
		}

		bar.SetDynamicResource(BoxView.ColorProperty, "Raised");

		return bar;
	}
}
