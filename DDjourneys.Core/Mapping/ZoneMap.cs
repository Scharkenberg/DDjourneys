using System.Runtime.InteropServices;
using DDjourneys.Core.Models;
using Path = System.Collections.Generic.IReadOnlyList<(double Latitude, double Longitude)>;
using Point = (double Latitude, double Longitude);

namespace DDjourneys.Core.Mapping;

/// <summary>One fare zone ready to draw: its simplified outline and a hue none of its neighbours has.</summary>
public sealed record ZoneArea(TariffZoneShape Zone, IReadOnlyList<Path> Rings, int Hue);

/// <summary>
/// The fare zones as one picture instead of a pile of outlines. The provider's zones share their borders point by
/// point, and they overlap on purpose: in a border area both zones hold. So a border two zones share is one line,
/// simplified once for both (each ring on its own left slivers between them), and what bounds a border area inside
/// another zone (<see cref="Inner"/>) is told from what ends a zone (<see cref="Borders"/>).
/// </summary>
public sealed record ZoneMap(IReadOnlyList<ZoneArea> Areas, IReadOnlyList<Path> Borders, IReadOnlyList<Path> Inner)
{
	/// <summary>How far a drawn border may lie from the provider's, in metres (4 px at zoom 14).</summary>
	private const double Tolerance = 25;

	/// <summary>A border is looked at in pieces of this length: another zone may begin in the middle of a long one.</summary>
	private const double PieceMeters = 150;

	/// <summary>A gap up to about this width inside one zone (a railway cut out of it) does not end the zone.</summary>
	private const double SlitMeters = 120;

	private const double MetersPerDegree = 111320;

	/// <param name="zones">The zones with closed rings.</param>
	/// <param name="hues">How many hues there are to choose from.</param>
	public static ZoneMap Build(IReadOnlyList<TariffZoneShape> zones, int hues)
	{
		HashSet<Point> junctions = Junctions(zones);
		Dictionary<(Point, Point, Point), (Path Points, HashSet<int> Owners)> arcs = [];
		Outline[] outlines = [.. zones.Select((zone, index) => new Outline(
			[.. zone.Rings.Select(ring => Simplify(ring, index, junctions, arcs)).Where(ring => ring.Count > 3)]))];

		List<Path> borders = [], inner = [];
		var near = new bool[zones.Count, zones.Count];

		foreach ((Path points, HashSet<int> owners) in arcs.Values)
		{
			foreach (int a in owners)
			{
				foreach (int b in owners) near[a, b] = true;
			}

			List<Point>? line = null;
			bool within = false;

			for (int i = 1; i < points.Count; i++)
			{
				(Point from, Point to) = (points[i - 1], points[i]);
				int pieces = Math.Max(1, (int)Math.Ceiling(Meters(from, to) / PieceMeters));

				for (int piece = 0; piece < pieces; piece++)
				{
					bool inside = IsWithin(from, to, (piece + 0.5) / pieces, owners);

					if (line is not null && inside == within) continue;

					Point start = Between(from, to, (double)piece / pieces);

					if (piece > 0) line?.Add(start);

					line = [start];
					within = inside;
					(inside ? inner : borders).Add(line);
				}

				line!.Add(to);
			}
		}

		return new([.. Hues(near, hues).Select((hue, index) => new ZoneArea(zones[index], outlines[index].Rings, hue))],
			borders, inner);

		bool IsWithin(Point from, Point to, double share, HashSet<int> owners)
		{
			Point at = Between(from, to, share);
			bool found = false;

			for (int zone = 0; zone < outlines.Length; zone++)
			{
				if (owners.Contains(zone) || !outlines[zone].Contains(at)) continue;

				found = true;

				foreach (int owner in owners) near[zone, owner] = near[owner, zone] = true;
			}

			if (found || owners.Count > 1) return found;

			// The same zone on both sides: a slit in it, not its end.
			double scale = SlitMeters / Meters(from, to);
			double north = (to.Longitude - from.Longitude) * PolylineSimplify.LongitudeScale * scale;
			double east = (to.Latitude - from.Latitude) / PolylineSimplify.LongitudeScale * scale;
			Outline own = outlines[owners.First()];

			return own.Contains((at.Latitude + north, at.Longitude - east))
				&& own.Contains((at.Latitude - north, at.Longitude + east));
		}
	}

	/// <summary>
	/// The ring simplified arc by arc, from one junction to the next. An arc is always walked the same way round, so
	/// every zone it belongs to gets the same points.
	/// </summary>
	private static List<Point> Simplify(Path ring, int zone, HashSet<Point> junctions,
		Dictionary<(Point, Point, Point), (Path Points, HashSet<int> Owners)> arcs)
	{
		int first = 0;

		while (first < ring.Count && !junctions.Contains(ring[first])) first++;

		if (first == ring.Count) first = 0;

		Point[] loop = [.. ring.Skip(first), .. ring.Skip(1).Take(first)];
		List<Point> outline = [loop[0]];

		for (int from = 0, to = 1; to < loop.Length; to++)
		{
			if (to < loop.Length - 1 && !junctions.Contains(loop[to])) continue;

			Point[] arc = loop[from..(to + 1)];
			bool turned = (arc[0], arc[1]).CompareTo((arc[^1], arc[^2])) > 0;

			if (turned) Array.Reverse(arc);

			(Point, Point, Point) key = (arc[0], arc[1], arc[^1]);

			if (!arcs.TryGetValue(key, out (Path Points, HashSet<int> Owners) known))
			{
				arcs[key] = known = (PolylineSimplify.Simplify(arc, Tolerance), []);
			}

			known.Owners.Add(zone);
			outline.AddRange((turned ? known.Points.Reverse() : known.Points).Skip(1));
			from = to;
		}

		return outline;
	}

	/// <summary>The points where borders meet, part or turn back: those without exactly two neighbours.</summary>
	private static HashSet<Point> Junctions(IReadOnlyList<TariffZoneShape> zones)
	{
		Dictionary<Point, (Point First, Point? Second)> neighbours = [];
		HashSet<Point> junctions = [];

		foreach (Path ring in zones.SelectMany(zone => zone.Rings))
		{
			for (int i = 1; i < ring.Count; i++)
			{
				Link(ring[i - 1], ring[i]);
				Link(ring[i], ring[i - 1]);
			}
		}

		junctions.UnionWith(neighbours.Where(pair => pair.Value.Second is null).Select(pair => pair.Key));

		return junctions;

		void Link(Point point, Point neighbour)
		{
			if (!neighbours.TryGetValue(point, out (Point First, Point? Second) known))
			{
				neighbours[point] = (neighbour, null);
				return;
			}

			if (known.First == neighbour || known.Second == neighbour) return;

			if (known.Second is null)
			{
				neighbours[point] = (known.First, neighbour);
			}
			else
			{
				junctions.Add(point);
			}
		}
	}

	/// <summary>One zone after the other takes the hue used least so far among those no neighbour has.</summary>
	private static int[] Hues(bool[,] near, int hues)
	{
		var chosen = new int[near.GetLength(0)];
		var used = new int[hues];

		for (int zone = 0; zone < chosen.Length; zone++)
		{
			HashSet<int> taken = [.. Enumerable.Range(0, zone).Where(other => near[zone, other]).Select(other => chosen[other])];

			chosen[zone] = Enumerable.Range(0, hues).OrderBy(hue => taken.Contains(hue)).ThenBy(hue => used[hue]).First();
			used[chosen[zone]]++;
		}

		return chosen;
	}

	private static Point Between(Point from, Point to, double share) =>
		(from.Latitude + ((to.Latitude - from.Latitude) * share), from.Longitude + ((to.Longitude - from.Longitude) * share));

	private static double Meters(Point a, Point b) => MetersPerDegree
		* Math.Sqrt(Math.Pow(b.Latitude - a.Latitude, 2) + Math.Pow((b.Longitude - a.Longitude) * PolylineSimplify.LongitudeScale, 2));

	/// <summary>The rings of a zone with their bounds, for the many questions whether a point lies inside.</summary>
	private sealed class Outline(List<List<Point>> rings)
	{
		private readonly (double South, double West, double North, double East)[] _bounds = [.. rings.Select(ring =>
			(ring.Min(p => p.Latitude), ring.Min(p => p.Longitude), ring.Max(p => p.Latitude), ring.Max(p => p.Longitude)))];

		public IReadOnlyList<Path> Rings => rings;

		public bool Contains(Point point)
		{
			for (int i = 0; i < _bounds.Length; i++)
			{
				(double south, double west, double north, double east) = _bounds[i];

				if (point.Latitude > south && point.Latitude < north && point.Longitude > west && point.Longitude < east
					&& GeoMath.IsInside(CollectionsMarshal.AsSpan(rings[i]), point))
				{
					return true;
				}
			}

			return false;
		}
	}
}
