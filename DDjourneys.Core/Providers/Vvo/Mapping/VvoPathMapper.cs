using System.Globalization;
using DDjourneys.Core.Providers.Vvo.Models;

namespace DDjourneys.Core.Providers.Vvo.Mapping;

/// <summary>Map geometry of a partial route and of a run (GK4 pairs to WGS84).</summary>
public static class VvoPathMapper
{
	public static IReadOnlyList<(double Latitude, double Longitude)> MapPath(VvoRoute route,
		VvoPartialRoute partialRoute)
	{
		int index = partialRoute.MapDataIndex;

		if (index < 0 || index >= route.MapData.Count) return [];

		return Parse(route.MapData[index]);
	}

	/// <summary>
	/// The real line of a run (dm/trip asked with map data): every entry of the answer in travel order. Empty when
	/// the answer carries none.
	/// </summary>
	public static IReadOnlyList<(double Latitude, double Longitude)> MapRunPath(VvoRunResponse response)
	{
		// Null when the answer says "MapData": null: the serializer does not ask the converter for it.
		if (response.MapData is not { Count: > 0 }) return [];

		List<(double Latitude, double Longitude)> path = [];

		foreach (string entry in response.MapData)
		{
			path.AddRange(Parse(entry));
		}

		return path;
	}

	/// <summary>One map data entry ("Tram|5660211|4630082|…"): the mode prefix, then GK4 pairs.</summary>
	private static List<(double Latitude, double Longitude)> Parse(string mapData)
	{
		List<(double Latitude, double Longitude)> path = [with(capacity: mapData.AsSpan().Count('|') / 2)];

		int index = 0;
		double first = 0;

		foreach (Range range in mapData.AsSpan().Split('|'))
		{
			ReadOnlySpan<char> field = mapData.AsSpan(range);

			if (field.IsEmpty || index++ == 0) continue;

			double value =
				double.TryParse(field, NumberStyles.Float, CultureInfo.InvariantCulture, out double number) ? number : 0;

			if (index % 2 == 0)
			{
				first = value;
			}
			else if (VvoCoordinateConverter.TryFromPair(first, value, out (double Latitude, double Longitude) point))
			{
				// A pair outside the grid (an empty "0|0") would drag the map's fit out of Saxony.
				path.Add(point);
			}
		}

		return path;
	}
}
