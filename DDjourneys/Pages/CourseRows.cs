using DDjourneys.Support;

namespace DDjourneys.Pages;

/// <summary>One line of a followed journey's course; <paramref name="IsReached"/> colours the rail as far as the journey has come.</summary>
public abstract record CourseRow(bool IsPassed, bool IsReached)
{
	public double Fade => IsPassed ? 0.55 : 1.0;
}

/// <summary>A ride (line chip, where it goes) or a walk (its minutes); <paramref name="Description"/> is what a screen reader says.</summary>
public sealed record CourseHeading(bool IsPassed, bool IsReached, bool IsWalk, string Text, string Towards, ChipLook Look, string Description)
	: CourseRow(IsPassed, IsReached)
{
	// The look is an object without a text of its own: its colour tells two of them apart.
	public override string ToString() => $"{IsPassed}|{IsReached}|{IsWalk}|{Text}|{Towards}|{Look.Fill.ToArgbHex()}|{Description}";
}

/// <summary>
/// A stop of the ride. The mark says where the vehicle is: a big ring at the stop it stands at, a small one at the next,
/// dots before and after.
/// </summary>
public sealed record CourseStopRow(bool IsPassed, bool IsCurrent, bool IsNext, string Time, string? Note, bool IsGood, string Name, string Platform, string Eta)
	: CourseRow(IsPassed, IsPassed || IsCurrent)
{
	public bool IsMarked => IsCurrent || IsNext;

	public bool IsQuiet => !IsMarked;

	public bool IsAccent => IsReached || IsNext;

	public double Mark => IsCurrent ? 18 : IsNext ? 14 : 8;

	public bool HasPlatform => Platform.Length > 0;
}

/// <summary>Under the stops of the ride under way: it also reaches the destination, the change may be unnecessary.</summary>
public sealed record CourseHint(string Text) : CourseRow(false, true);

/// <summary>Picks the template of a course line by its kind.</summary>
public sealed class CourseTemplateSelector : DataTemplateSelector
{
	public DataTemplate? Heading { get; set; }

	public DataTemplate? Stop { get; set; }

	public DataTemplate? Hint { get; set; }

	protected override DataTemplate OnSelectTemplate(object item, BindableObject container) =>
		(item switch { CourseHeading => Heading, CourseStopRow => Stop, _ => Hint })!;
}
