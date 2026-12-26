using System.Text.Json.Nodes;
using Analysis.Fit;

namespace Analysis.Tests;

/// <summary>Noise under a note: how it's measured, and how it's put to a patch that lacks it.</summary>
public class BreathTests
{
	private const int Rate = 48000;

	private static double[] Tone(double hz, double cents, double noise, double drone = 0)
	{
		var rng = new Random(4);
		var x = new double[Rate];
		double phase = 0;
		for (var i = 0; i < x.Length; i++)
		{
			phase += 2 * Math.PI * hz * Math.Pow(2, cents * Math.Sin(2 * Math.PI * 5 * i / Rate) / 1200) / Rate;
			for (var k = 1; k <= 12; k++)
				x[i] += 0.2 / k * Math.Sin(k * phase);
			x[i] += drone * Math.Sin(2 * Math.PI * hz * 2.5 * i / Rate) + noise * (rng.NextDouble() - 0.5);
		}
		return x;
	}

	private static double At(Breath b, double hz) => b.Db[(int)Ear.ErbRate(hz)];

	[Test]
	public void Noise_is_read_between_the_harmonics_whatever_wavers_or_drones_beside_them()
	{
		Breath Of(double cents, double noise, double drone = 0) => Breath.Of(Tone(440, cents, noise, drone), Rate, 440, Rate / 10, 12000);
		var plain = Of(0, 0.1);
		// White, 0.1 wide: the share of its power in the band, against the tone's
		var hz = 3000.0;
		var band = (int)Ear.ErbRate(hz);
		double Edge(int b) => (Math.Pow(10, b / 21.4) - 1) / 0.00437;
		var tone = Enumerable.Range(1, 12).Sum(k => 0.04 / k / k / 2);
		At(plain, hz).ShouldBe(10 * Math.Log10(0.01 / 12 * (Edge(band + 1) - Edge(band)) / 24000 / tone), 2);
		At(Of(12, 0.1), hz).ShouldBe(At(plain, hz), 2);
		At(Of(0, 0.1, 0.1), 1100).ShouldBe(At(plain, 1100), 2.5);
		At(Of(12, 0), hz).ShouldBeLessThan(At(plain, hz) - 15);
	}

	private static Target Of(JsonObject patch, string envelope, params double[] midi) => new()
	{
		Name = "made", MaxHz = 12000, HeardEnvelope = envelope, ModulatorEnvelope = envelope, HoldSeconds = 1,
		Notes = [.. midi.Select(m => TargetNote.From(Listen.Render(patch, m, 1, 1), Rate, m, 12000)!)],
	};

	private static JsonObject Patch(string envelope, bool noise, string noiseEnvelope)
	{
		var ops = new JsonArray(new JsonObject { ["name"] = "tone", ["kind"] = "saw", ["envelope"] = envelope, ["level"] = 0.3 });
		var outs = new JsonArray(new JsonObject { ["op"] = "tone" });
		if (noise)
		{
			ops.Add((JsonNode)new JsonObject { ["name"] = "air", ["kind"] = "noise", ["envelope"] = noiseEnvelope, ["level"] = 0.1 });
			outs.Add((JsonNode)new JsonObject { ["op"] = "air" });
		}
		return new JsonObject { ["format"] = "lunelle-patch/2", ["operators"] = ops, ["out"] = outs, ["filter"] = new JsonObject { ["kind"] = "lowPass", ["cutoff"] = 3000, ["q"] = 0.7 } };
	}

	[Test]
	[Arguments("adsr 0.02 0 1 0.05", "adsr 0.02 0 1 0.05")]
	[Arguments("decay 1.5", "decay 0.15")]
	public void A_patch_without_its_noise_is_given_it(string envelope, string noiseEnvelope)
	{
		var target = Of(Patch(envelope, true, noiseEnvelope), envelope, 52, 64, 76);
		var bare = Listen.Hear("bare", Patch(envelope, false, noiseEnvelope), "a saw", double.NaN, 1, target);
		var best = NoiseFit.Add(bare, target, 1).MinBy(h => h.FullCost)!;
		best.FullCost.ShouldBeLessThan(0.6 * bare.FullCost);
		// As much noise against the saw as it was made with, to a few dB: a knock's level and its decay trade against each other
		var white = NoiseFit.Add(bare, target, 1).Single(h => h.Label == "bare+white");
		var noise = white.Patch["operators"]!.AsArray().Single(o => (string?)o!["kind"] == "noise")!;
		double Energy(double level, string shape) => 20 * Math.Log10(level) + (shape.StartsWith("decay ") ? 10 * Math.Log10(double.Parse(shape[6..], System.Globalization.CultureInfo.InvariantCulture)) : 0);
		Energy((double)noise["level"]!, (string)noise["envelope"]!).ShouldBe(Energy(0.1, noiseEnvelope), 3);
	}

	[Test]
	public void A_clean_tone_is_given_none()
	{
		var target = Of(Patch("gate", false, ""), "gate", 52, 64, 76);
		NoiseFit.Add(Listen.Hear("bare", Patch("gate", false, ""), "a saw", double.NaN, 1, target), target, 1).ShouldBeEmpty();
	}
}
