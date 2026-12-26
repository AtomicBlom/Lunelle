using System.Text.Json.Nodes;
using Analysis.Fit;
using BinaryVibrance.Lunelle.Chip;

namespace Analysis.Tests;

/// <summary>Saws, pulses and the filter: the fast path against Lunelle, and what the search makes of them.</summary>
public class WaveTests
{
	private static OpGene Heard(OpKind kind, double ratio = 1) => new(ratio, false, true, kind);

	// The harmonics' levels, fast and through Lunelle, at the notes a keyboard has
	private static void Agree(Genome g, double[] u, double within = 0.6)
	{
		foreach (var midi in new[] { 40.0, 60, 76 })
		{
			var (hz, period) = FastPath.Snap(Pitch.Hz(midi));
			var note = Pitch.Midi(hz);
			var (levels, fb) = g.Numbers(u);
			var fast = FastPath.Tone(g, g.LevelsAt(note, levels, g.KeyLevels(u)), fb, period, 14, 14000);
			if (g.FilterFor(note, u) is { } filter)
				fast = filter.Through(fast, hz, FastPath.Rate);
			var full = Harmonics.FromAudio(Listen.Render(g.ToPatch(u, "", "gate", "gate"), note, 0.6, 0.8), Listen.Rate, hz, 4800, 14, 14000);
			double a = fast.Power.Skip(1).Sum(), b = full.Power.Skip(1).Sum();
			for (var k = 1; k < Math.Min(fast.Power.Length, full.Power.Length); k++)
			{
				var (x, y) = (10 * Math.Log10(fast.Power[k] / a + 1e-9), 10 * Math.Log10(full.Power[k] / b + 1e-9));
				if (x > -45 || y > -45)
					x.ShouldBe(y, within, $"harmonic {k} of {g} at {midi}");
			}
		}
	}

	[Test]
	public void The_fast_path_makes_Lunelles_waves()
	{
		Agree(new([Heard(OpKind.Saw)], []), [1]);
		Agree(new([Heard(OpKind.Pulse)], []), [1, 1]);
		Agree(new([Heard(OpKind.Pulse)], []), [1, 0.3]);
		Agree(new([Heard(OpKind.Saw), Heard(OpKind.Pulse, 2)], []), [1, 0.9, 0.6]);
	}

	[Test]
	public void A_wave_modulates_a_sine_as_in_Lunelle() =>
		Agree(new([new OpGene(1, false, false, OpKind.Saw), Heard(OpKind.Sine)], [(0, 1)]), [0.45, 1]);

	[Test]
	[Arguments(FilterKind.LowPass)]
	[Arguments(FilterKind.BandPass)]
	[Arguments(FilterKind.HighPass)]
	public void The_fast_path_filters_as_Lunelle_does(FilterKind kind)
	{
		var g = new Genome([Heard(OpKind.Saw)], []) { Filter = kind };
		// Quiet enough that the resonance doesn't reach full scale
		Agree(g, [0.7, 0.5, 0.5]);
		// Following the note from the pivot, sharply resonant
		Agree(g with { Pivot = 72 }, [0.6, Genome.KeyLevelNone, Genome.KeyLevelNone, 0.6, 0.8, 0.7]);
	}

	[Test]
	public void Every_mutation_is_a_patch_Lunelle_builds_and_has_its_numbers()
	{
		var rng = new Random(3);
		var kinds = new HashSet<OpKind>();
		var filters = new HashSet<FilterKind?>();
		for (var i = 0; i < 40; i++)
		{
			var g = Genome.Random(rng) with { Pivot = i % 2 == 0 ? 60 : null };
			var c = new Candidate(g, g.Middle(), 1);
			for (var step = 0; step < 25; step++)
			{
				if (Mutations.Mutate(c.Genome, rng, null, true) is not { } child)
					continue;
				var u = Mutations.Inherit(c, child);
				u.Length.ShouldBe(child.Dims);
				u.ShouldAllBe(v => v >= 0 && v <= 1);
				PatchFile.Load(child.ToPatch(u, "", "gate", "gate").ToJsonString());
				kinds.UnionWith(child.Ops.Select(o => o.Kind));
				filters.Add(child.Filter);
				c = new Candidate(child, u, 1);
			}
		}
		kinds.Count.ShouldBe(3);
		filters.Count.ShouldBe(4);
	}

	[Test]
	public void A_filter_put_in_starts_open()
	{
		var g = new Genome([Heard(OpKind.Saw)], []);
		var with = g with { Filter = FilterKind.LowPass };
		var u = Mutations.Inherit(new Candidate(g, [0.8], 1), with);
		var filter = with.FilterFor(60, u)!.Value;
		for (var hz = 100.0; hz < 10000; hz *= 1.5)
			(10 * Math.Log10(filter.Power(hz, Listen.Rate))).ShouldBe(0, 1.5);
	}

	[Test]
	public void The_search_finds_a_filtered_saw()
	{
		var made = new Genome([Heard(OpKind.Saw)], []) { Filter = FilterKind.LowPass, Pivot = 60 };
		var patch = made.ToPatch([0.8, Genome.KeyLevelNone, Genome.KeyLevelNone, 0.5, 0.4, 0.5], "", "gate", "gate");
		var target = new Target
		{
			Name = "saw", MaxHz = 15000, HeardEnvelope = "gate", ModulatorEnvelope = "gate",
			Notes = [.. new[] { 48.0, 60, 72 }.Select(m => TargetNote.From(Listen.Render(patch, m, 1, 1), Listen.Rate, m, 15000)!)],
		};
		var chosen = VoiceFit.Run(target, new VoiceFitOptions { Open = true, Rounds = 3, Searches = 1 }, TextWriter.Null).Chosen;
		chosen.FullCost.ShouldBeLessThan(0.3);
		chosen.Parts.ShouldBeLessThanOrEqualTo(3);
		// And the loudest note is where every patch's is
		chosen.Audio.Max(x => x.Max(Math.Abs)).ShouldBe(Listen.Peak, 0.02);
	}
}
