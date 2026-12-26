using DDjourneys.Support;

namespace DDjourneys.Controls;

/// <summary>
/// How far an expected time is from the timetable, "(+2)", behind its time: small, in the good colour when early or on
/// time. Hidden while there is nothing to say.
/// </summary>
public sealed partial class DelayNote : Label
{
	public static readonly BindableProperty IsGoodProperty = BindableProperty.Create(nameof(IsGood), typeof(bool),
		typeof(DelayNote), false, propertyChanged: (note, _, value) => Themed.SetIsOn(note, (bool)value));

	public DelayNote()
	{
		IsVisible = false;
		LineBreakMode = LineBreakMode.NoWrap;
		VerticalOptions = LayoutOptions.Center;
		Themed.SetText(this, "Delay");
		Themed.SetOnText(this, "OnTime");
		Motion.SetPulse(this, true);
		this.SetDynamicResource(FontFamilyProperty, "FontSemibold");
		this.SetDynamicResource(FontSizeProperty, "FontMicro");
	}

	public bool IsGood { get => (bool)GetValue(IsGoodProperty); set => SetValue(IsGoodProperty, value); }

	protected override void OnPropertyChanged(string? propertyName = null)
	{
		base.OnPropertyChanged(propertyName);

		if (propertyName == TextProperty.PropertyName) IsVisible = !string.IsNullOrEmpty(Text);
	}
}

/// <summary>
/// A time with its <see cref="DelayNote"/> in the time column of a timeline: the notes stand in a column of their own,
/// right-aligned, and fall under the time only when the largest text leaves no room beside it.
/// </summary>
public sealed partial class TimeNote : FlexLayout
{
	public static readonly BindableProperty TimeProperty = BindableProperty.Create(nameof(Time), typeof(string),
		typeof(TimeNote), null, propertyChanged: (view, _, value) => ((TimeNote)view)._time.Text = (string?)value);

	public static readonly BindableProperty NoteProperty = BindableProperty.Create(nameof(Note), typeof(string),
		typeof(TimeNote), null, propertyChanged: (view, _, value) => ((TimeNote)view).Say((string?)value));

	public static readonly BindableProperty IsGoodProperty = BindableProperty.Create(nameof(IsGood), typeof(bool),
		typeof(TimeNote), false, propertyChanged: (view, _, value) => ((TimeNote)view)._note?.IsGood = (bool)value);

	/// <summary>The quieter time of a stop the ride only passes.</summary>
	public static readonly BindableProperty IsQuietProperty = BindableProperty.Create(nameof(IsQuiet), typeof(bool),
		typeof(TimeNote), false, propertyChanged: (view, _, value) => ((TimeNote)view).Dress((bool)value));

	private readonly Label _time = new() { Margin = new Thickness(0, 0, 2, 0) };
	private DelayNote? _note;

	public TimeNote()
	{
		AlignContent = Microsoft.Maui.Layouts.FlexAlignContent.Start;
		AlignItems = Microsoft.Maui.Layouts.FlexAlignItems.Center;
		JustifyContent = Microsoft.Maui.Layouts.FlexJustify.SpaceBetween;
		Wrap = Microsoft.Maui.Layouts.FlexWrap.Wrap;
		VerticalOptions = LayoutOptions.Start;
		Dress(false);
		Digits.SetTabular(_time, true);
		Add(_time);
	}

	public string? Time { get => (string?)GetValue(TimeProperty); set => SetValue(TimeProperty, value); }

	public string? Note { get => (string?)GetValue(NoteProperty); set => SetValue(NoteProperty, value); }

	public bool IsGood { get => (bool)GetValue(IsGoodProperty); set => SetValue(IsGoodProperty, value); }

	public bool IsQuiet { get => (bool)GetValue(IsQuietProperty); set => SetValue(IsQuietProperty, value); }

	// Most stops have no note: its label is made with the first one.
	private void Say(string? note)
	{
		if (_note is null)
		{
			if (string.IsNullOrEmpty(note)) return;

			Add(_note = new DelayNote { IsGood = IsGood });
		}

		_note.Text = note;
	}

	private void Dress(bool quiet)
	{
		_time.SetDynamicResource(Label.FontFamilyProperty, quiet ? "FontRegular" : "FontSemibold");
		_time.SetDynamicResource(Label.FontSizeProperty, quiet ? "FontCaption" : "FontBody");
		_time.SetDynamicResource(Label.TextColorProperty, quiet ? "InkMuted" : "Ink");
	}
}
