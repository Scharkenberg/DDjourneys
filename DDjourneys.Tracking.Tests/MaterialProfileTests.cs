using DDjourneys.Core.Theming;

namespace DDjourneys.Tracking.Tests;

public sealed class MaterialProfileTests
{
	[Theory]
	[InlineData("Bg")]
	[InlineData("Surface")]
	[InlineData("Raised")]
	public void Without_a_material_everything_is_opaque(string role)
	{
		Assert.Equal(255, MaterialProfile.Alpha(MaterialProfile.None, MaterialProfile.Immersive, role, true));
	}

	[Theory]
	[InlineData(MaterialProfile.Mica)]
	[InlineData(MaterialProfile.MicaAlt)]
	[InlineData(MaterialProfile.Acrylic)]
	public void The_page_background_is_always_the_material_itself(string material)
	{
		foreach (string coverage in MaterialProfile.Coverages)
		{
			Assert.Equal(0, MaterialProfile.Alpha(material, coverage, "Bg", false));
			Assert.Equal(0, MaterialProfile.Alpha(material, coverage, "Bg", true));
		}
	}

	[Fact]
	public void Cards_are_solid_on_the_backdrop_level_and_thinner_the_further_it_reaches()
	{
		foreach (bool dark in new[] { false, true })
		{
			byte backdrop = MaterialProfile.Alpha(MaterialProfile.Mica, MaterialProfile.Backdrop, "Surface", dark);
			byte layered = MaterialProfile.Alpha(MaterialProfile.Mica, MaterialProfile.Layered, "Surface", dark);
			byte immersive = MaterialProfile.Alpha(MaterialProfile.Mica, MaterialProfile.Immersive, "Surface", dark);

			Assert.Equal(255, backdrop);
			Assert.True(backdrop > layered && layered > immersive);
		}
	}

	[Fact]
	public void Raised_parts_stay_more_opaque_than_the_cards_they_sit_on()
	{
		foreach (string material in new[] { MaterialProfile.Mica, MaterialProfile.Acrylic })
		{
			foreach (string coverage in new[] { MaterialProfile.Layered, MaterialProfile.Immersive })
			{
				Assert.True(
					MaterialProfile.Alpha(material, coverage, "Raised", true)
					> MaterialProfile.Alpha(material, coverage, "Surface", true));
			}
		}
	}

	[Theory]
	[InlineData(MaterialProfile.Mica)]
	[InlineData(MaterialProfile.MicaAlt)]
	[InlineData(MaterialProfile.Acrylic)]
	public void The_further_the_material_reaches_the_more_of_it_shows(string material)
	{
		foreach (bool dark in new[] { false, true })
		{
			BackdropLook backdrop = MaterialProfile.Look(material, MaterialProfile.Backdrop, dark);
			BackdropLook layered = MaterialProfile.Look(material, MaterialProfile.Layered, dark);
			BackdropLook immersive = MaterialProfile.Look(material, MaterialProfile.Immersive, dark);

			Assert.True(backdrop.TintOpacity > layered.TintOpacity && layered.TintOpacity > immersive.TintOpacity);
			Assert.True(backdrop.LuminosityOpacity >= layered.LuminosityOpacity && layered.LuminosityOpacity > immersive.LuminosityOpacity);
			Assert.True(backdrop.AccentMix < layered.AccentMix && layered.AccentMix < immersive.AccentMix);
		}
	}

	[Fact]
	public void Acrylic_lets_more_through_than_mica_at_every_level()
	{
		foreach (string coverage in MaterialProfile.Coverages)
		{
			Assert.True(
				MaterialProfile.Look(MaterialProfile.Acrylic, coverage, false).LuminosityOpacity
				< MaterialProfile.Look(MaterialProfile.Mica, coverage, false).LuminosityOpacity);
		}
	}

	[Fact]
	public void Mica_is_the_calmer_of_the_two_and_both_stay_close()
	{
		foreach (string coverage in MaterialProfile.Coverages)
		{
			foreach (bool dark in new[] { false, true })
			{
				BackdropLook mica = MaterialProfile.Look(MaterialProfile.Mica, coverage, dark);
				BackdropLook alt = MaterialProfile.Look(MaterialProfile.MicaAlt, coverage, dark);

				Assert.True(mica.AccentMix < alt.AccentMix);
				Assert.True(mica.TintOpacity > alt.TintOpacity);

				// A finer difference, not another level.
				Assert.True(alt.AccentMix - mica.AccentMix < 0.15);
				Assert.True(mica.TintOpacity - alt.TintOpacity < 0.2);
			}
		}
	}

	[Theory]
	[InlineData("#16232A", "#5CC0DA")]
	[InlineData("#0E1622", "#B6FF3B")]
	[InlineData("#F2F4F5", "#0B6E8A")]
	public void The_tint_keeps_the_background_lightness(string background, string accent)
	{
		Rgb bg = Rgb.Parse(background);
		Rgb tint = MaterialProfile.Tint(bg, Rgb.Parse(accent), 0.2);

		Assert.InRange(tint.Luminance / bg.Luminance, 0.9, 1.1);
		Assert.NotEqual(bg, tint);
	}

	[Fact]
	public void A_vivid_accent_tints_less_than_a_calm_one()
	{
		Rgb bg = Rgb.Parse("#808080");
		Rgb neon = MaterialProfile.Tint(bg, Rgb.Parse("#00FF00"), 0.2);
		Rgb plain = bg.Mix(Rgb.Parse("#00FF00"), 0.2);

		Assert.True(neon.G - neon.R < plain.G - plain.R);
	}

	[Theory]
	[InlineData(null, MaterialProfile.Mica)]
	[InlineData("MICAALT", MaterialProfile.MicaAlt)]
	[InlineData("glass", MaterialProfile.Mica)]
	public void Material_ids_are_normalized(string? id, string expected)
	{
		Assert.Equal(expected, MaterialProfile.NormalizeMaterial(id));
	}
}
