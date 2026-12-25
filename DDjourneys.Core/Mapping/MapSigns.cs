namespace DDjourneys.Core.Mapping;

/// <summary>Small signs on a map (the platforms of a stop) that do not cover each other.</summary>
public static class MapSigns
{
	/// <summary>The size of a sign in the map's units: its height, and its width by the length of its label.</summary>
	private const double Height = 27, Letter = 8, Rim = 16;

	/// <summary>Seen from further away than this (metres per unit) the signs may touch: moved apart they would stand in other streets.</summary>
	private const double Farthest = 1.5;

	private const double MetersPerDegree = 111_320;

	/// <summary>
	/// The markers, each pair moved apart just as far as their signs overlap at this scale; whoever has room stays at its
	/// exact place, and close enough all do.
	/// </summary>
	/// <param name="metersPerUnit">How many metres one unit of the map shows.</param>
	/// <param name="textFactor">The app's text size: the signs grow with it.</param>
	public static IReadOnlyList<MapMarker> Apart(IReadOnlyList<MapMarker> markers, double metersPerUnit, double textFactor = 1)
	{
		if (markers.Count < 2 || metersPerUnit <= 0) return markers;

		double scale = Math.Min(metersPerUnit, Farthest) * textFactor;
		double north = MetersPerDegree;
		double east = MetersPerDegree * Math.Cos(markers[0].Latitude * Math.PI / 180);
		(double X, double Y)[] at = [.. markers.Select(marker => (marker.Longitude * east, marker.Latitude * north))];
		double[] widths = [.. markers.Select(marker => Math.Max(Height, (marker.Label.Length * Letter) + Rim) * scale)];
		bool moved = true;

		for (int round = 0; moved && round < 40; round++)
		{
			moved = false;

			for (int i = 0; i < at.Length; i++)
			{
				for (int j = i + 1; j < at.Length; j++)
				{
					double dx = at[j].X - at[i].X;
					double dy = at[j].Y - at[i].Y;
					double overX = ((widths[i] + widths[j]) / 2) - Math.Abs(dx);
					double overY = (Height * scale) - Math.Abs(dy);

					if (overX <= 0.01 || overY <= 0.01) continue;

					moved = true;

					// The shorter way out, half of it each, away from each other.
					if (overX < overY)
					{
						double half = (dx < 0 ? -overX : overX) / 2;

						at[i].X -= half;
						at[j].X += half;
					}
					else
					{
						double half = (dy < 0 ? -overY : overY) / 2;

						at[i].Y -= half;
						at[j].Y += half;
					}
				}
			}
		}

		return (List<MapMarker>)[.. markers.Select((marker, i) => marker with { Latitude = at[i].Y / north, Longitude = at[i].X / east })];
	}
}
