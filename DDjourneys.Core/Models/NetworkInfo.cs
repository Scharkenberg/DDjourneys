namespace DDjourneys.Core.Models;

/// <summary>A line named by a disruption.</summary>
public sealed class DisruptionLine
{
	public required string Id { get; init; }

	public required string Name { get; init; }

	public TransitMode Mode { get; init; }

	public string? Operator { get; init; }
}

public sealed class DisruptionPeriod
{
	public DateTimeOffset? Begin { get; init; }

	public DateTimeOffset? End { get; init; }
}

/// <summary>A route change: construction, detour, closure, disruption.</summary>
public sealed class Disruption
{
	public required string Id { get; init; }

	public required string Title { get; init; }

	/// <summary>Plain text (the provider sends HTML).</summary>
	public string Description { get; init; } = string.Empty;

	/// <summary>The description as the provider sent it (HTML, may contain links, images and PDF links).</summary>
	public string DescriptionHtml { get; init; } = string.Empty;

	/// <summary>Planned (construction) as opposed to a short-term disruption.</summary>
	public bool IsPlanned { get; init; }

	/// <summary>The journey planner takes this change into account.</summary>
	public bool AffectsRouting { get; init; }

	public DateTimeOffset? Published { get; init; }

	public IReadOnlyList<DisruptionLine> Lines { get; init; } = [];

	public IReadOnlyList<DisruptionPeriod> Periods { get; init; } = [];

	/// <summary>True when any period contains <paramref name="moment"/> (or the change names no period).</summary>
	public bool IsActiveAt(DateTimeOffset moment) =>
		Periods.Count == 0
		|| Periods.Any(
			period => (period.Begin is null || period.Begin <= moment)
				&& (period.End is null || period.End >= moment));

	/// <summary>The period in force at <paramref name="moment"/>, else the next one to come, else the last one.</summary>
	public DisruptionPeriod? PeriodAt(DateTimeOffset moment) =>
		Periods.Where(period => period.End is null || period.End >= moment)
			.MinBy(period => period.Begin ?? DateTimeOffset.MinValue)
			?? Periods.MaxBy(period => period.End);
}

/// <summary>A general notice of the network (not tied to a line).</summary>
public sealed class NetworkBanner
{
	public required string Title { get; init; }

	public string Description { get; init; } = string.Empty;

	public string DescriptionHtml { get; init; } = string.Empty;

	public DateTimeOffset? Modified { get; init; }
}

public sealed class DisruptionReport
{
	public static DisruptionReport Empty { get; } = new();

	public IReadOnlyList<Disruption> Changes { get; init; } = [];

	public IReadOnlyList<NetworkBanner> Banners { get; init; } = [];
}

public sealed class StopLineDirection
{
	public required string Name { get; init; }

	/// <summary>Names of the timetables (e.g. holiday schedules).</summary>
	public IReadOnlyList<string> Timetables { get; init; } = [];
}

/// <summary>A line that serves a stop.</summary>
public sealed class StopLine
{
	public required string Name { get; init; }

	public TransitMode Mode { get; init; }

	public IReadOnlyList<StopLineDirection> Directions { get; init; } = [];

	/// <summary>Ids of the route changes that affect the line at this stop.</summary>
	public IReadOnlyList<string> RouteChangeIds { get; init; } = [];
}

/// <summary>A stop near a position.</summary>
public sealed class NearbyStop
{
	public required Location Stop { get; init; }

	public int DistanceMeters { get; init; }
}

/// <summary>
/// A tariff zone as a shape on the map: number, name, colour, a point inside it (for the label) and its
/// outline in WGS84, one closed ring for every part of the zone. Only providers that publish zone outlines fill
/// this (VVO <c>map/polygons</c>).
/// </summary>
public sealed record TariffZoneShape(int Number, string Name, string? Color, double CenterLat,
	double CenterLon, IReadOnlyList<IReadOnlyList<(double Latitude, double Longitude)>> Rings);

/// <summary>A tariff zone (fare area) of the network.</summary>
public sealed class TariffZone
{
	public required string Number { get; init; }

	public required string Name { get; init; }

	/// <summary>Display colour as "#RRGGBB", when the provider names one.</summary>
	public string? Color { get; init; }

	public override string ToString() => string.IsNullOrWhiteSpace(Name) ? Number : $"{Number} · {Name}";
}

/// <summary>Great-circle distance, for ranking and showing "how far", and compass directions.</summary>
public static class GeoMath
{
	private const double EarthRadiusMeters = 6_371_000;

	public static double DistanceMeters(double latitude1, double longitude1, double latitude2,
		double longitude2)
	{
		double dLat = ToRadians(latitude2 - latitude1);
		double dLon = ToRadians(longitude2 - longitude1);

		double a =
			(Math.Sin(dLat / 2) * Math.Sin(dLat / 2)) + (Math.Cos(ToRadians(latitude1))
				* Math.Cos(ToRadians(latitude2))
				* Math.Sin(dLon / 2)
				* Math.Sin(dLon / 2));

		return EarthRadiusMeters * 2 * Math.Atan2(Math.Sqrt(a), Math.Sqrt(1 - a));
	}

	/// <summary>Compass bearing in degrees (0 = north, clockwise) of the move from the first point to the second.</summary>
	public static double Bearing(double latitude1, double longitude1, double latitude2, double longitude2)
	{
		double east = (longitude2 - longitude1) * Math.Cos(ToRadians(latitude1));

		return (Math.Atan2(east, latitude2 - latitude1) * 180 / Math.PI + 360) % 360;
	}

	/// <summary>The direction a way ends in (its last <paramref name="meters"/>: a single point may be off); null without a way.</summary>
	public static double? HeadingAtEnd(IReadOnlyList<(double Latitude, double Longitude)> path, double meters = 30)
	{
		if (path.Count < 2) return null;

		(double latitude, double longitude) = path[^1];

		for (int i = path.Count - 2; i >= 0; i--)
		{
			if (DistanceMeters(path[i].Latitude, path[i].Longitude, latitude, longitude) >= meters)
			{
				return Bearing(path[i].Latitude, path[i].Longitude, latitude, longitude);
			}
		}

		return null;
	}

	/// <summary>Whether a point lies inside a closed or open ring (ray casting; either order of the axes).</summary>
	public static bool IsInside(ReadOnlySpan<(double Latitude, double Longitude)> ring,
		(double Latitude, double Longitude) point)
	{
		bool inside = false;

		for (int i = 0, j = ring.Length - 1; i < ring.Length; j = i++)
		{
			(double yi, double xi) = ring[i];
			(double yj, double xj) = ring[j];

			if ((yi > point.Latitude) != (yj > point.Latitude)
				&& point.Longitude < ((xj - xi) * (point.Latitude - yi) / (yj - yi)) + xi)
			{
				inside = !inside;
			}
		}

		return inside;
	}

	private static double ToRadians(double degrees) => degrees * Math.PI / 180;
}
