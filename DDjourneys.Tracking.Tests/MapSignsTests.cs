using DDjourneys.Core.Mapping;
using DDjourneys.Core.Models;
using DDjourneys.Core.Providers.OpenData;

namespace DDjourneys.Tracking.Tests;

/// <summary>What stands on the map around a chosen stop: its platform signs, and the names of the service points.</summary>
public sealed class MapSignsTests
{
	private static MapMarker Sign(string label, double latitude, double longitude) => new(label, latitude, longitude, label, MapMarkerKind.Platform);

	[Fact]
	public void Two_signs_that_overlap_move_apart_and_the_third_stays()
	{
		// Postplatz: platforms 2 and 10 are about 12 m apart, 16 units at zoom 16.
		MapMarker[] signs = [Sign("2", 51.05082, 13.73396), Sign("10", 51.05088, 13.73410), Sign("5", 51.05150, 13.73300)];

		IReadOnlyList<MapMarker> apart = MapSigns.Apart(signs, 0.75);

		Assert.True(GeoMath.DistanceMeters(apart[0].Latitude, apart[0].Longitude, apart[1].Latitude, apart[1].Longitude) >= 20);
		Assert.All(apart.Zip(signs), pair =>
			Assert.InRange(GeoMath.DistanceMeters(pair.First.Latitude, pair.First.Longitude, pair.Second.Latitude, pair.Second.Longitude), 0, 10));
		Assert.Equal(signs[2].Latitude, apart[2].Latitude, 9);
		Assert.Equal(signs[2].Longitude, apart[2].Longitude, 9);
	}

	[Fact]
	public void Close_enough_every_sign_stands_at_its_exact_place()
	{
		MapMarker[] signs = [Sign("2", 51.05082, 13.73396), Sign("10", 51.05088, 13.73410)];

		Assert.All(MapSigns.Apart(signs, 0.2).Zip(signs), pair =>
		{
			Assert.Equal(pair.Second.Latitude, pair.First.Latitude, 9);
			Assert.Equal(pair.Second.Longitude, pair.First.Longitude, 9);
		});
	}

	[Fact]
	public void Signs_at_one_place_part_too()
	{
		IReadOnlyList<MapMarker> apart = MapSigns.Apart([Sign("1", 51.05, 13.73), Sign("2", 51.05, 13.73), Sign("3", 51.05, 13.73)], 0.75);

		Assert.Equal(3, apart.Select(sign => (sign.Latitude, sign.Longitude)).Distinct().Count());
	}

	[Fact]
	public void A_service_point_is_called_by_its_name()
	{
		// As the city publishes it: the address of the web page comes first, the name is "name0".
		const string answer = """
			{"type":"FeatureCollection","features":[
			{"type":"Feature","geometry":{"type":"Point","coordinates":[13.737083,51.047001]},"properties":{"url":"https://www.dvb.de/x/#pra","x":5411574.4,"id":3,"art":"Servicepunkt","name0":"DVB-Servicepunkt Prager Straße"}},
			{"type":"Feature","geometry":{"type":"Point","coordinates":[13.734074,51.051071]},"properties":{"url":"https://www.dvb.de/x/#kuz","art":"Kundenzentrum","name0":"DVB-Kundenzentrum"}},
			{"type":"Feature","geometry":{"type":"Point","coordinates":[13.734074,51.051071]},"properties":{"url":"https://www.dvb.de/x/#none"}}]}
			""";

		Assert.Equal(["DVB-Kundenzentrum", "DVB-Servicepunkt Prager Straße"],
			DresdenOpenDataProvider.ServicePointsOf(DresdenOpenDataProvider.ParseFeatures(answer), 51.0511, 13.7340, 3000).Select(point => point.Name));
	}
}
