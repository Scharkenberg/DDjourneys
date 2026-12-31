using System.Globalization;
using DDjourneys.Localization;
using DDjourneys.Support;

namespace DDjourneys.Controls;

/// <summary>
/// Date and time. A strip of day chips (today, tomorrow and the five days after; swipe for more) picks the usual
/// days with one tap; below it the native date picker (any day) and the native time picker, each with its icon.
/// The two pickers share a row while they fit and wrap otherwise (FlexLayout measures; no code reacts to sizes,
/// so nothing is rebuilt while the card is laid out and nothing can end up outside the card). On Android and iOS they
/// are two columns. A wide pane has the days and the pickers in one row.
/// </summary>
public sealed partial class WhenPicker : ContentView
{
	private const int StripDays = 7;

#if WINDOWS
	/// <summary>Two columns of two digits, and the flyout (as wide as the picker) still has room for its wheels.</summary>
	private const double CompactTimeWidth = 124;
#endif

	public static readonly BindableProperty DateProperty = BindableProperty.Create(nameof(Date),
		typeof(DateTime), typeof(WhenPicker), DateTime.Today, BindingMode.TwoWay,
		propertyChanged: (bindable, _, _) => ((WhenPicker)bindable).BuildStrip());

	public static readonly BindableProperty TimeProperty = BindableProperty.Create(nameof(Time),
		typeof(TimeSpan), typeof(WhenPicker), TimeSpan.Zero, BindingMode.TwoWay);

	public static readonly BindableProperty MinimumDateProperty = BindableProperty.Create(nameof(MinimumDate),
		typeof(DateTime), typeof(WhenPicker), new DateTime(1900, 1, 1),
		propertyChanged: (bindable, _, _) => ((WhenPicker)bindable).BuildStrip());

	public static readonly BindableProperty MaximumDateProperty = BindableProperty.Create(nameof(MaximumDate),
		typeof(DateTime), typeof(WhenPicker), new DateTime(2100, 12, 31),
		propertyChanged: (bindable, _, _) => ((WhenPicker)bindable).BuildStrip());

	private readonly HorizontalStackLayout _strip;
	private readonly List<(DateTime Day, Border Chip, Label Text)> _chips = [];
	private DateTime _stripStart;
	private readonly DatePicker _date;

	public WhenPicker()
	{
		// No icons in front: the fields say what they are, and in the narrowest Windows window icons pushed the time into a
		// second row (the WinUI time field cannot be made narrower).
		var date = new DatePicker { Format = Format.DayPattern(brief: true), VerticalOptions = LayoutOptions.Center, Margin = new(0, 2, 4, 2) };
		_date = date;
		date.SetBinding(DatePicker.DateProperty, static (WhenPicker w) => w.Date, BindingMode.TwoWay, source: this);
		date.SetBinding(DatePicker.MinimumDateProperty, static (WhenPicker w) => w.MinimumDate, source: this);
		date.SetBinding(DatePicker.MaximumDateProperty, static (WhenPicker w) => w.MaximumDate, source: this);
		date.SetBinding(SemanticProperties.DescriptionProperty, static (LocalizationService l) => l.CurrentStrings.Plan.Date, source: LocalizationService.Current);

		var time = new TimePicker { Format = "HH:mm", VerticalOptions = LayoutOptions.Center, Margin = new(0, 2) };
		time.SetBinding(TimePicker.TimeProperty, static (WhenPicker w) => w.Time, BindingMode.TwoWay, source: this);
		time.SetBinding(SemanticProperties.DescriptionProperty, static (LocalizationService l) => l.CurrentStrings.Plan.Time, source: LocalizationService.Current);

#if WINDOWS
		// WinUI gives its time picker a theme minimum of 242 px (room for hour, minute and AM/PM columns) and the
		// calendar date picker one of its own: with "HH:mm" two short columns are all there is, so both may be as
		// narrow as their content and the two fields share one row down to a narrow window.
		date.HandlerChanged += (_, _) =>
		{
			if (date.Handler?.PlatformView is Microsoft.UI.Xaml.FrameworkElement native)
			{
				native.MinWidth = 0;
			}
		};
		time.HandlerChanged += (_, _) =>
		{
			if (time.Handler?.PlatformView is Microsoft.UI.Xaml.Controls.TimePicker native)
			{
				native.MinWidth = CompactTimeWidth;
			}
		};
#endif

#if IOS
		// Text fields without their frame: the fill and the height of a button say that they can be tapped.
		foreach (View field in (View[])[date, time])
		{
			field.SetDynamicResource(BackgroundColorProperty, "Raised");
			field.SetDynamicResource(Dense.MinHeightProperty, "HitButton");
		}
#endif

		// The same edges as the rows above and below it in the planner's card, at every density.
		_strip = new HorizontalStackLayout { Spacing = 6 };
		Dense.SetPadding(_strip, new Thickness(10, 0));

		var strip =
			new ScrollView
			{
				Orientation = ScrollOrientation.Horizontal,
				HorizontalScrollBarVisibility = ScrollBarVisibility.Never,
				Content = _strip
			};

#if ANDROID || IOS
		// A Material 3 field fills the width it is offered (its edit text is match_parent), so in a FlexLayout each
		// took a whole row of its own: two fixed columns keep date and time side by side, the date with the room.
		// On iOS the native field measures its text without the room at its sides, and "01:21" stood there as "01:…".
		var pickers =
			new Grid
			{
				ColumnDefinitions = { new ColumnDefinition(new GridLength(3, GridUnitType.Star)), new ColumnDefinition(new GridLength(2, GridUnitType.Star)) },
				RowDefinitions = { new RowDefinition(GridLength.Auto), new RowDefinition(GridLength.Auto) },
				ColumnSpacing = 4
			};
		pickers.Add(date, 0, 0);
		pickers.Add(time, 1, 0);
		pickers.SetDynamicResource(Stacks.BelowProperty, "Huge");
#else
		var pickers =
			new FlexLayout
			{
				Wrap = Microsoft.Maui.Layouts.FlexWrap.Wrap,
				JustifyContent = Microsoft.Maui.Layouts.FlexJustify.SpaceBetween,
				AlignItems = Microsoft.Maui.Layouts.FlexAlignItems.Center,
				AlignContent = Microsoft.Maui.Layouts.FlexAlignContent.Start,
				Children = { date, time }
			};
#endif
		Dense.SetPadding(pickers, new Thickness(10, 0));

		strip.VerticalOptions = LayoutOptions.Center;
		strip.SetDynamicResource(IsVisibleProperty, "DayStrip");
		_days = strip;
		pickers.VerticalOptions = LayoutOptions.Center;

		// No wider than the two need: Material puts the icon at the far end of a field, and in a wide one the calendar
		// stood next to the time.
		Content = new BesideOrBelow { From = 480, SecondWidth = 300, Above = 8, Children = { strip, pickers } };

		BuildStrip();

		// Past midnight "today" moves on; the chips follow the language while the control is on screen.
		Loaded += (_, _) =>
		{
			LocalizationService.Current.PropertyChanged -= OnLanguageChanged;
			LocalizationService.Current.PropertyChanged += OnLanguageChanged;

			// The language may have changed while the page was not shown: the date field words its day anew.
			_date.Format = Support.Format.DayPattern(brief: true);

			if (_stripStart != Support.Format.NowLocal().Date)
			{
				BuildStrip();
			}
		};

		Unloaded += (_, _) => LocalizationService.Current.PropertyChanged -= OnLanguageChanged;
	}

	private readonly View _days;

	/// <summary>The pane's token that says whether there is room for the row of days (<see cref="Narrow"/>).</summary>
	public string StripToken { get; set { field = value; _days.SetDynamicResource(IsVisibleProperty, value); } } = "DayStrip";

	private void OnLanguageChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
	{
		// The chips carry words: another language is another strip.
		_built = null;
		_date.Format = Support.Format.DayPattern(brief: true);

		BuildStrip();
	}

	public DateTime Date { get => (DateTime)GetValue(DateProperty); set => SetValue(DateProperty, value); }

	public TimeSpan Time { get => (TimeSpan)GetValue(TimeProperty); set => SetValue(TimeProperty, value); }

	public DateTime MinimumDate
	{
		get => (DateTime)GetValue(MinimumDateProperty);
		set => SetValue(MinimumDateProperty, value);
	}

	public DateTime MaximumDate
	{
		get => (DateTime)GetValue(MaximumDateProperty);
		set => SetValue(MaximumDateProperty, value);
	}

	/// <summary>Rectangular chips (they are tappable, so never pills): today, tomorrow, then weekday and day.</summary>
	private (DateTime Start, DateTime Minimum, DateTime Maximum)? _built;

	private void BuildStrip()
	{
		if (_strip is null) return;

		// The network's day, not the device's (see Format): abroad the two differ around midnight.
		DateTime start = Support.Format.NowLocal().Date;

		// The same strip again (the minimum and the maximum each ask for it while the picker is set up, and a
		// page that returns asks once more): the seven chips are not torn down and built for nothing.
		(DateTime, DateTime, DateTime) wanted = (start, MinimumDate.Date, MaximumDate.Date);

		if (_built is { } built && built == wanted && _chips.Count > 0)
		{
			MarkSelection();

			return;
		}

		_built = wanted;

		_strip.Clear();
		_chips.Clear();
		_stripStart = start;

		CommonStrings strings = LocalizationService.Current.CurrentStrings.Common;

		for (int i = 0; i < StripDays; i++)
		{
			DateTime day = _stripStart.AddDays(i);

			if (day < MinimumDate.Date || day > MaximumDate.Date) continue;

			string text =
				i switch
				{
					0 => strings.Today,
					1 => strings.Tomorrow,
					_ => day.ToString("ddd d", CultureInfo.CurrentCulture)
				};

			var label =
				new Label
				{
					Text = text,
					LineBreakMode = LineBreakMode.NoWrap,
					VerticalTextAlignment = TextAlignment.Center
				};
			label.SetDynamicResource(Label.FontFamilyProperty, "FontSemibold");
			label.SetDynamicResource(Label.FontSizeProperty, "FontCaption");

			var chip =
				new Border
				{
					Content = label,
					StrokeThickness = 0,
					StrokeShape = Corners.ChipShape,
					Padding = new Thickness(12, 0)
				};
			chip.SetDynamicResource(Dense.MinHeightProperty, "HitButton");
			SemanticProperties.SetDescription(chip, day.ToString("D", CultureInfo.CurrentCulture));

			Motion.SetFeedback(chip, true);

			var tap = new TapGestureRecognizer();
			tap.Tapped += (_, _) => Date = day + (Date - Date.Date);
			chip.GestureRecognizers.Add(tap);

			_chips.Add((day, chip, label));
			_strip.Add(chip);
		}

		MarkSelection();
	}

	private void MarkSelection()
	{
		foreach ((DateTime day, Border chip, Label label) in _chips)
		{
			bool on = day == Date.Date;

			Chosen.SetIsOn(chip, on);
			chip.SetDynamicResource(BackgroundColorProperty, on ? "Accent" : "AccentSoft");
			label.SetDynamicResource(Label.TextColorProperty, on ? "OnAccent" : "Accent");
		}
	}
}
