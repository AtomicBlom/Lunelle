using Analysis.Fit;
using Sources = Analysis.Fit.Sources;

namespace Analysis.Tests;

/// <summary>A fit over several pitches: levels that follow the keyboard, and what sounds between the harmonics.</summary>
public class KeyboardTests
{
	private const int Rate = 48000;
	private static readonly Genome Fm = new([new OpGene(2, false, false), new OpGene(1, false, true)], [(0, 1)]) { Pivot = 72 };

	// A sound that's purer the higher it's played: its harmonics fall 6 dB an octave more for each octave
	private static TargetNote Purer(double midi)
	{
		var f0 = Pitch.Hz(midi);
		var slope = Math.Pow(10, -(12 + (midi - 48) * 0.75) / 20);
		return TargetNote.From([.. Enumerable.Range(0, Rate).Select(i =>
			Enumerable.Range(1, 8).Sum(k => Math.Pow(slope, Math.Log2(k)) * Math.Sin(2 * Math.PI * k * f0 * i / Rate)) * 0.3)], Rate, midi, 15000)!;
	}

	private static Target Over(params double[] notes) => new()
	{
		Name = "purer",
		Notes = [.. notes.Select(Purer)],
		MaxHz = 15000,
		HeardEnvelope = "adsr 0.002 0 1 0.02",
		ModulatorEnvelope = "adsr 0.002 0 1 0.02",
	};

	[Test]
	[Arguments(48.0)]
	[Arguments(72.0)]
	[Arguments(89.0)]
	public void Lunelle_scales_a_patch_by_key_as_the_fast_path_does(double midi)
	{
		// −9 dB an octave on the modulator
		double[] u = [0.75, 1, 0.375, Genome.KeyLevelNone];
		var (levels, fb) = Fm.Numbers(u);
		var (hz, period) = FastPath.Snap(Pitch.Hz(midi));
		var fast = FastPath.Tone(Fm, Fm.LevelsAt(Pitch.Midi(hz), levels, Fm.KeyLevels(u)), fb, period, 9, 20000);
		var full = Harmonics.FromAudio(Listen.Render(Fm.ToPatch(u, "", "gate", "gate"), Pitch.Midi(hz), 0.6, 0.8), Rate, hz, 4800, 9, 20000);
		double Db(Harmonics h, int k) => 10 * Math.Log10(h.Power[k] / h.Power.Sum() + 1e-5);
		for (var k = 1; k <= 9; k++)
			Db(fast, k).ShouldBe(Db(full, k), 0.5, $"harmonic {k}");
	}

	[Test]
	public void A_tone_that_changes_with_pitch_is_fitted_by_levels_that_do()
	{
		var chosen = VoiceFit.Run(Over(48, 60, 72, 84), new VoiceFitOptions { Rounds = 2, Searches = 1 }, TextWriter.Null).Chosen;
		chosen.Harmonic.ShouldBeFalse();
		chosen.FullCost.ShouldBeLessThan(0.6);
		chosen.Patch["operators"]!.AsArray().ShouldContain(o => o!["keyLevel"] != null);
	}

	[Test]
	public void A_patch_louder_at_one_end_is_charged_for_it()
	{
		Evenness.Charge([-10, -12, -8]).ShouldBe(0);
		Evenness.Charge([0, -18]).ShouldBe(1, 1e-9);
		// An upper operator that takes over as it climbs, against one that holds still
		var g = new Genome([new OpGene(2, false, true), new OpGene(1, false, true)], []) { Pivot = 60 };
		var target = Over(36, 60, 84);
		var judge = new Analysis.Fit.Judge(target);
		double[] climbs = [0.6, 0.6, Genome.KeyLevelNone, 1], level = [0.6, 0.6, Genome.KeyLevelNone, Genome.KeyLevelNone];
		foreach (var u in new[] { climbs, level })
			Listen.Hear("", new Scored(g, u, judge.Score(g, u).Cost, 0, 0), target).FullCost.ShouldBe(judge.Score(g, u).Cost, 0.15);
	}

	[Test]
	public void A_struck_patch_is_searched_with_its_modulators_as_far_fallen_as_Lunelle_plays_them()
	{
		Listen.LevelLeft("adsr 0.002 0 1 0.02", 0.6).ShouldBe(1, 0.01);
		Listen.LevelLeft("adsr 0.002 1 0 0.1", 0.6).ShouldBeInRange(0.02, 0.7);
		var struck = Over(48, 60, 72);
		struck = new Target { Name = "struck", Notes = struck.Notes, MaxHz = 15000, HeardEnvelope = "adsr 0.002 1.5 0 0.1", ModulatorEnvelope = "adsr 0.002 1.5 0 0.1" };
		var g = Fm with { Pivot = 60 };
		double[] u = [0.55, 1, 0.5, Genome.KeyLevelNone];
		// By brightness: how far the modulators have fallen is how bright it is
		var (cost, bright, _) = new Analysis.Fit.Judge(struck).Score(g, u);
		Listen.Hear("", new Scored(g, u, cost, 0, 0), struck).BrightnessOff.ShouldBe(bright, 0.15);
	}

	[Test]
	public void One_pitch_says_nothing_of_the_keyboard()
	{
		var chosen = VoiceFit.Run(Over(60), new VoiceFitOptions { Rounds = 1, Searches = 1 }, TextWriter.Null).Chosen;
		chosen.Patch["operators"]!.AsArray().ShouldAllBe(o => o!["keyLevel"] == null);
	}

	[Test]
	public void Noise_between_the_harmonics_is_told_from_the_tone()
	{
		var rng = new Random(1);
		double[] Tone(double hz, double noise) => [.. Enumerable.Range(0, Rate).Select(i =>
			Math.Sin(2 * Math.PI * hz * i / Rate) + 0.5 * Math.Sin(4 * Math.PI * hz * i / Rate) + noise * (rng.NextDouble() - 0.5))];
		Noise.Between(Tone(440, 0), Rate, 440, 4800).ShouldBeLessThan(Noise.Floor - 5);
		var breath = Noise.Between(Tone(440, 1), Rate, 440, 4800);
		breath.ShouldBeInRange(-14, -8);
		// A recording 20 cents sharp of its note is still its own tone
		Noise.Between(Tone(440 * Math.Pow(2, 20 / 1200.0), 0), Rate, 440, 4800, tune: true).ShouldBeLessThan(-40);
		Noise.Charge(-7, -26).ShouldBe(19 / 6.0, 1e-9);
		Noise.Charge(-30, -26).ShouldBe(0);
		Noise.Charge(-50, -90).ShouldBe(0);
	}

	[Test]
	public void An_index_past_the_rate_is_noise_in_Lunelle_and_the_search_expects_it()
	{
		// A ×5 modulator at an index of 12 on C6: the hiss a solo violin's fit had
		var g = new Genome([new OpGene(5, false, false), new OpGene(1, false, true)], [(0, 1)]);
		var deep = new[] { Genome.LevelToUnit(12 / Genome.Index), 1.0 };
		var gentle = new[] { Genome.LevelToUnit(1 / Genome.Index), 1.0 };
		double Fast(double[] u) => FastPath.Tone(g, g.Numbers(u).Levels, g.Numbers(u).Feedback, FastPath.Snap(Pitch.Hz(84)).Period, 14, 15000).NoiseDb;
		double Full(double[] u) => Noise.Between(Listen.Render(g.ToPatch(u, "", "gate", "gate"), 84, 0.6, 0.6), Rate, Pitch.Hz(84), 4800);
		Full(deep).ShouldBeGreaterThan(-15);
		Fast(deep).ShouldBeGreaterThan(-15);
		Full(gentle).ShouldBeLessThan(-35);
		Fast(gentle).ShouldBeLessThan(-35);
	}

	[Test]
	public void The_stage_plays_a_keyed_patch_lower_at_the_levels_of_its_own_note()
	{
		// Above 48 kHz a sample's patch is rendered an octave down and sped up: the tone must be the note's all the same
		var saw = Enumerable.Range(0, 128).Select(i => Enumerable.Range(1, 15).Sum(k => Math.Sin(2 * Math.PI * k * i / 32) / k) * 0.4).ToArray();
		var target = Sources.FromZones("saw", [new SampleZone("saw", saw, 16000, Pitch.Midi(500), 0, 128)], "adsr 0.002 0 1 0.02", [95], snesStage: true);
		double[] keyed = [0.6, 1, 0.375, Genome.KeyLevelNone];
		var plain = Fm with { Pivot = null };
		var there = Fm.LevelsAt(95, Fm.Numbers(keyed).Levels, Fm.KeyLevels(keyed));
		Heard Hear(System.Text.Json.Nodes.JsonObject patch) => Listen.Hear("", patch, "", double.NaN, 1, target, snesStage: true);
		Hear(Fm.ToPatch(keyed, "", "gate", "gate")).FullCost
			.ShouldBe(Hear(plain.ToPatch([Genome.LevelToUnit(there[0]), 1], "", "gate", "gate")).FullCost, 0.02);
	}

	[Test]
	public void Another_search_only_adds_to_what_the_first_found()
	{
		var target = Over(60);
		double Best(int searches) => VoiceFit.Run(target, new VoiceFitOptions { Rounds = 1, Searches = searches }, TextWriter.Null)
			.Finalists.Where(h => !h.Harmonic).Min(h => h.FastCost);
		Best(2).ShouldBeLessThanOrEqualTo(Best(1));
	}
}
