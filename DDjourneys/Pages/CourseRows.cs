using DDjourneys.Support;

namespace DDjourneys.Pages;

/// <summary>One line of a followed journey's course; <paramref name="IsReached"/> colours the rail as far as the journey has come.</summary>
public abstract record CourseRow(bool IsPassed, bool IsReached)
{
	/// <summary>Of the texts alone: the rail keeps one colour beside passed and coming stops.</summary>
	public double Fade => IsPassed ? 0.55 : 1.0;
}

/// <summary>
/// A ride (line chip, where it goes) or a walk (its minutes); <paramref name="Description"/> is what a screen reader says.
/// Above the first stop there is no way yet (<paramref name="HasRail"/>).
/// </summary>
public sealed record CourseHeading(bool IsPassed, bool IsReached, bool IsWalk, string Text, string Towards, ChipLook Look, string Description, bool HasRail = true)
	: CourseRow(IsPassed, IsReached);

/// <summary>
/// A stop of the ride. The mark says where the vehicle is: a big ring at the stop it stands at, a small one at the next,
/// dots before and after.
/// </summary>
public sealed record CourseStopRow(bool IsPassed, bool IsCurrent, bool IsNext, string Time, string? Note, bool IsGood, string Name, string Platform, string Eta)
	: CourseRow(IsPassed, IsPassed || IsCurrent)
{
	/// <summary>The journey starts here: no rail above the mark.</summary>
	public bool HasRailAbove { get; init; } = true;

	/// <summary>The journey ends here: no rail below the mark.</summary>
	public bool HasRailBelow { get; init; } = true;

	public bool IsMarked => IsCurrent || IsNext;

	public bool IsQuiet => !IsMarked;

	public bool IsAccent => IsReached || IsNext;

	public double Mark => IsCurrent ? 18 : IsNext ? 14 : 8;

	/// <summary>A dot is filled: its rim meets in the middle.</summary>
	public double Rim => IsMarked ? 4 : 5;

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
