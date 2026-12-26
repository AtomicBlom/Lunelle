using System.Text.Json.Nodes;
using Analysis.Fit;
using Timing = Analysis.Fit.Timing;

namespace Analysis.Tests;

/// <summary>Envelopes the search finds: how long each operator of something struck rings, and how a held note comes in.</summary>
public class TimingTests
{
	private const string Struck = "adsr 0.002 1.5 0 0.1", Held = "adsr 0.02 0 1 0.05";

	private static readonly Genome Two = new([new OpGene(3, false, true), new OpGene(1, false, true)], []) { Pivot = 60 };

	private static Target Of(JsonObject patch, string envelope, params double[] midi) => new()
	{
		Name = "made", MaxHz = 15000, HeardEnvelope = envelope, ModulatorEnvelope = envelope, HoldSeconds = 1.1,
		Notes = [.. midi.Select(m => TargetNote.From(Listen.Render(patch, m, 1.1, 1.1), Listen.Rate, m, 15000)!)],
	};

	private static JsonObject Tone(string overtone, string note) => new()
	{
		["format"] = "lunelle-patch/2",
		["operators"] = new JsonArray(
			new JsonObject { ["name"] = "over", ["kind"] = "sine", ["ratio"] = 3, ["envelope"] = overtone, ["level"] = 0.3 },
			new JsonObject { ["name"] = "note", ["kind"] = "sine", ["envelope"] = note, ["level"] = 0.4 }),
		["out"] = new JsonArray(new JsonObject { ["op"] = "over" }, new JsonObject { ["op"] = "note" }),
	};

	[Test]
	[Arguments("adsr 0.05 0.4 0.3 0.1")]
	[Arguments("adsr 0.002 0.8 0 0.1")]
	[Arguments("decay 0.3")]
	[Arguments("gate")]
	public void An_envelope_is_as_Lunelle_plays_it(string envelope)
	{
		var shape = Shape.Of(envelope);
		var x = Listen.Render(Tone("gate", envelope), 69, 1, 0.9);
		foreach (var at in new[] { 0, 0.03, 0.1, 0.25, 0.6 })
		{
			double re = 0, im = 0, all = 0;
			var (from, length) = ((int)(at * Listen.Rate), (int)(0.04 * Listen.Rate));
			for (var i = 0; i < length; i++)
			{
				var w = Moments.Shape((i + 0.5) / length);
				re += w * x[from + i] * Math.Cos(2 * Math.PI * 440 * i / Listen.Rate);
				im += w * x[from + i] * Math.Sin(2 * Math.PI * 440 * i / Listen.Rate);
				all += w;
			}
			(2 * Math.Sqrt(re * re + im * im) / all / 0.4).ShouldBe(shape.Over(at, 0.04) * Gain(), 0.06, $"{envelope} at {at}");
		}
		// What a level of 1 comes out as, from a gate held open
		double Gain() => Listen.Render(Tone("gate", "gate"), 69, 1, 0.9)[(Listen.Rate / 2)..(Listen.Rate / 2 + 4800)].Max(Math.Abs) is var both ? both / Peak() : 1;
		double Peak() => Enumerable.Range(0, 4800).Max(i => Math.Abs(0.4 * Math.Sin(2 * Math.PI * i / 109.09) + 0.3 * Math.Sin(6 * Math.PI * i / 109.09)));
	}

	[Test]
	public void The_search_scores_a_dying_tone_as_Lunelle_is_heard()
	{
		var target = Of(Tone("adsr 0.002 0.3 0 0.1", "adsr 0.002 2 0 0.1"), Struck, 48, 60, 72);
		var g = Two with { Time = target.Timing };
		var u = g.Middle();
		(u[0], u[1]) = (Genome.LevelToUnit(0.3), Genome.LevelToUnit(0.4));
		u[^1] = u[^2] = 0;
		foreach (var (over, note) in new[] { (0.3, 2.0), (2.0, 2.0), (0.3, 0.5) })
		{
			(u[g.TimeAt], u[g.TimeAt + 1]) = (Timing.DecayToUnit(over), Timing.DecayToUnit(note));
			var cost = new Analysis.Fit.Judge(target).Score(g, u).Cost;
			Listen.Hear("", new Scored(g, u, cost, 0, 0), target).FullCost.ShouldBe(cost, 0.15 + 0.1 * cost, $"{over} {note}");
			if ((over, note) == (0.3, 2.0))
				cost.ShouldBeLessThan(0.3);
			else
				cost.ShouldBeGreaterThan(0.6);
		}
	}

	[Test]
	public void An_overtone_that_dies_first_is_found()
	{
		var target = Of(Tone("adsr 0.002 0.25 0 0.1", "adsr 0.002 2.5 0 0.1"), Struck, 48, 60, 72);
		var g = Two with { Time = target.Timing };
		var judge = new Analysis.Fit.Judge(target);
		var (best, cost) = Cmaes.Minimize(u => judge.Score(g, u).Cost, g.Middle(), 0.2, 2500, new Random(1));
		cost.ShouldBeLessThan(0.3);
		Timing.Decay(best[g.TimeAt]).ShouldBe(0.25, 0.08);
		Timing.Decay(best[g.TimeAt + 1]).ShouldBeGreaterThan(1.5);
	}

	[Test]
	public void An_attack_is_fitted_only_where_the_recordings_have_one()
	{
		var slow = Of(Tone("adsr 0.3 0 1 0.1", "adsr 0.12 0 1 0.1"), Held, 48, 60, 72);
		slow.ComesIn.ShouldBeTrue();
		// Its slower overtone counts too
		slow.Attack!.Value.ShouldBeInRange(0.1, 0.25);
		// The same, its first half second cut off
		var cut = new Target { Name = "cut", MaxHz = 15000, HeardEnvelope = Held, ModulatorEnvelope = Held, Notes = [.. slow.Notes.Select(n => TargetNote.From(n.Audio[24000..], n.Rate, n.Midi, 15000)!)] };
		cut.ComesIn.ShouldBeFalse();
		cut.Timing.ShouldBeNull();

		var g = Two with { Time = slow.Timing };
		var u = g.Middle();
		(u[0], u[1]) = (Genome.LevelToUnit(0.3), Genome.LevelToUnit(0.4));
		double At(double seconds) { u[g.TimeAt] = Timing.AttackToUnit(seconds); return new Analysis.Fit.Judge(slow).Score(g, u).Cost; }
		At(0.15).ShouldBeLessThan(At(0.004));
		At(0.15).ShouldBeLessThan(At(0.6));
	}

	[Test]
	public void Every_mutation_keeps_each_operators_own_decay()
	{
		var rng = new Random(5);
		var time = new Timing(true, Shape.Of(Struck), Shape.Of(Struck));
		for (var i = 0; i < 300; i++)
		{
			var g = Genome.Random(rng) with { Pivot = i % 2 == 0 ? 60 : null, Time = time };
			var unit = Enumerable.Range(0, g.Dims).Select(k => 0.2 + 0.6 * k / g.Dims).ToArray();
			if (Mutations.Mutate(g, rng, null, true) is not { } child)
				continue;
			var u = Mutations.Inherit(new Candidate(g, unit, 1), child);
			u.Length.ShouldBe(child.Dims);
			if (child.Pivot is not null)
				u[^2..].ShouldBe(unit[^2..]);
			for (var k = 0; k < child.Ops.Length; k++)
				if (Array.FindIndex(g.Ops, o => ReferenceEquals(o, child.Ops[k])) is >= 0 and var from)
					u[child.TimeAt + k].ShouldBe(unit[g.TimeAt + from]);
			BinaryVibrance.Lunelle.Chip.PatchFile.Load(child.ToPatch(u, "", Struck, Struck).ToJsonString());
		}
	}
}
