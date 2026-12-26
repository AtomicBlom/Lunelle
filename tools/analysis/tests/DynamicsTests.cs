using System.Text.Json.Nodes;
using Analysis.Fit;
using BinaryVibrance.Lunelle.Chip;

namespace Analysis.Tests;

/// <summary>Targets with their notes soft and loud, and patches that follow the velocity as they do.</summary>
public class DynamicsTests
{
	private const string Held = "adsr 0.02 0 1 0.05", Struck = "adsr 0.002 1.5 0 0.1";

	private static Target Of(JsonObject patch, string envelope, double[] midi, double[] velocities, Func<double[], double[]>? then = null) => new()
	{
		Name = "made", MaxHz = 15000, HeardEnvelope = envelope, ModulatorEnvelope = envelope, HoldSeconds = 1.1,
		Notes = [.. midi.SelectMany(m => velocities.Select(v => TargetNote.From((then ?? (x => x))(Listen.Render(patch, m, 1.1, 1.1, v)), Listen.Rate, m, 15000, velocity: v)!))],
	};

	// A modulator that follows the velocity, over a sine that does by half
	private static JsonObject Brass(string envelope, double modulator, double heard) => new()
	{
		["format"] = "lunelle-patch/2",
		["operators"] = new JsonArray(
			new JsonObject { ["name"] = "bend", ["kind"] = "sine", ["envelope"] = envelope, ["level"] = 0.12, ["velocity"] = modulator },
			new JsonObject { ["name"] = "note", ["kind"] = "sine", ["envelope"] = envelope, ["level"] = 0.4, ["velocity"] = heard,
				["modulatedBy"] = new JsonArray(new JsonObject { ["op"] = "bend", ["index"] = Math.Round(Genome.Index, 4) }) }),
		["out"] = new JsonArray(new JsonObject { ["op"] = "note" }),
	};

	private static Genome Pair(Target target) => new([new OpGene(1, false, false), new OpGene(1, false, true)], [(0, 1)]) { Pivot = 60, Dynamic = true, Time = target.Timing };

	private static double[] Numbers(Genome g, double modulator, double heard)
	{
		var u = g.Middle();
		(u[0], u[1], u[g.VelocityAt], u[g.VelocityAt + 1]) = (Genome.LevelToUnit(0.12), Genome.LevelToUnit(0.4), modulator, heard);
		return u;
	}

	[Test]
	[Arguments(Held)]
	[Arguments(Struck)]
	public void The_search_scores_soft_and_loud_as_Lunelle_is_heard(string envelope)
	{
		var target = Of(Brass(envelope, 0.9, 0.5), envelope, [48, 60, 72], [0.35, 0.95]);
		foreach (var filter in new FilterKind?[] { null, FilterKind.LowPass })
		{
			var g = Pair(target) with { Filter = filter };
			var u = Numbers(g, 0.2, 0.1);
			if (filter is not null)
				(u[g.FilterAt], u[^1]) = (0.6, 0.8);
			var (cost, bright, odd) = new Analysis.Fit.Judge(target).Score(g, u);
			var heard = Listen.Hear("made", new Scored(g, u, cost, bright, odd), target);
			cost.ShouldBeGreaterThan(0.3);
			heard.FullCost.ShouldBe(cost, 0.15 * cost + 0.05, $"{envelope}, filter {filter}");
		}
	}

	[Test]
	public void The_velocity_each_operator_follows_is_found()
	{
		var target = Of(Brass(Held, 0.9, 0.5), Held, [48, 60, 72], [0.35, 0.95]);
		var g = Pair(target);
		var judge = new Analysis.Fit.Judge(target);
		// An index has wrong answers near the start that look right from close by, so a few tries, as a fit has
		var (best, cost) = Enumerable.Range(1, 6).AsParallel().Select(seed => Cmaes.Minimize(u => judge.Score(g, u).Cost, g.Middle(), 0.2, 1500, new Random(seed))).MinBy(r => r.Cost);
		cost.ShouldBeLessThan(0.1);
		g.Follows(0, best).ShouldBe(0.9, 0.05);
		// Every note's own bands are the same whatever the heard one follows: only the loudness tells it, to within what's free
		var patch = g.ToPatch(best, "", Held, Held);
		((double?)patch["operators"]![0]!["velocity"]).ShouldBe(g.Follows(0, best));
		judge.Score(g, Numbers(g, 0, 0.5)).Cost.ShouldBeGreaterThan(cost + 0.3);
	}

	[Test]
	public void How_far_soft_is_under_loud_counts_only_where_the_recordings_kept_it()
	{
		var kept = Of(Brass(Held, 0, 1), Held, [48, 72], [0.35, 0.95]);
		// The velocity squared, and once more from the operator
		kept.LoudnessStep!.Value.ShouldBe(60 * Math.Log10(0.95 / 0.35), 0.5);
		Dynamics.Follow(kept).ShouldBe(1, 0.05);
		var levelled = Of(Brass(Held, 0, 1), Held, [48, 72], [0.35, 0.95], x => [.. x.Select(v => v / x.Max(Math.Abs))]);
		levelled.LoudnessStep.ShouldBeNull();
		Dynamics.Follow(levelled).ShouldBe(0);
		// Pitches at one velocity have no step, though one may be louder
		Of(Brass(Held, 0.5, 1), Held, [48, 72], [0.95]).LoudnessStep.ShouldBeNull();

		var g = Pair(kept);
		double At(Target t, double heard) => new Analysis.Fit.Judge(t).Score(g, Numbers(g, 0, heard)).Cost;
		At(kept, 0).ShouldBeGreaterThan(At(kept, 1) + 0.5);
		At(levelled, 0).ShouldBe(At(levelled, 1), 0.02);
	}

	[Test]
	public void A_keyboard_is_even_among_notes_played_alike()
	{
		var target = Of(Brass(Held, 0, 0), Held, [48, 60, 72], [0.35, 0.95]);
		target.PlayedAlike.Select(g => g.Length).ShouldBe([3, 3]);
		Dynamics.Charge(target, [-20, 0, -20, 0, -20, 0], true).ShouldBe(0, 0.01);
		Dynamics.Charge(target, [-26, -6, -20, 0, -14, 6], true).ShouldBe(0.5, 0.01);
		Dynamics.Charge(target, [-26, -6, -20, 0, -14, 6], false).ShouldBe(0, 0.01);
	}

	[Test]
	public void A_target_file_says_how_hard_each_note_is_played()
	{
		var dir = Path.Combine(Path.GetTempPath(), $"dynamics-{Guid.NewGuid():n}");
		try
		{
			var path = Path.Combine(dir, "made.target.json");
			Of(Brass(Held, 0.5, 0), Held, [60, 48], [0.95, 0.35]).Save(path);
			var read = Target.Load(path);
			read.Notes.Select(n => (n.Midi, n.Velocity)).ShouldBe([(48, 0.35), (48, 0.95), (60, 0.35), (60, 0.95)]);
			read.Dynamic.ShouldBeTrue();
			read.Describe().ShouldContain("48.0 at 0.35, 48.0 at 0.95");
			var text = File.ReadAllText(path);
			File.WriteAllText(path, text.Replace("0.35", "35"));
			Should.Throw<InvalidDataException>(() => Target.Load(path)).Message.ShouldContain("35");
			// One that doesn't say is played as hard as it goes
			var json = JsonNode.Parse(text)!;
			foreach (var note in json["notes"]!.AsArray())
				note!.AsObject().Remove("velocity");
			File.WriteAllText(path, json.ToJsonString());
			Target.Load(path).Notes.ShouldAllBe(n => n.Velocity == 1);
		}
		finally
		{
			Directory.Delete(dir, true);
		}
	}

	[Test]
	public void Every_mutation_keeps_what_each_operator_follows()
	{
		var rng = new Random(7);
		var struck = new Analysis.Fit.Timing(true, Shape.Of(Struck), Shape.Of(Struck));
		for (var i = 0; i < 300; i++)
		{
			var g = Genome.Random(rng) with { Pivot = i % 2 == 0 ? 60 : null, Time = i % 3 == 0 ? null : struck, Dynamic = true };
			var unit = Enumerable.Range(0, g.Dims).Select(k => 0.2 + 0.6 * k / g.Dims).ToArray();
			if (Mutations.Mutate(g, rng, null, true) is not { } child)
				continue;
			var u = Mutations.Inherit(new Candidate(g, unit, 1), child);
			u.Length.ShouldBe(child.Dims);
			for (var k = 0; k < child.Ops.Length; k++)
				if (Array.FindIndex(g.Ops, o => ReferenceEquals(o, child.Ops[k])) is >= 0 and var from)
					u[child.VelocityAt + k].ShouldBe(unit[g.VelocityAt + from]);
			if (child.Time is not null && child.Pivot is not null)
				u[(child.VelocityAt - 2)..child.VelocityAt].ShouldBe(unit[(g.VelocityAt - 2)..g.VelocityAt]);
			if (child.Filter is not null)
				u[^1].ShouldBe(g.Filter is null ? 0 : unit[^1]);
		}
	}

	[Test]
	public void A_bank_rings_at_each_velocity_as_it_is_worked_out()
	{
		var bank = new ModesFit.Bank([1, 2.76], 2, 60, true, true);
		double[] u = [ModesFit.Bank.LevelToUnit(0), ModesFit.Bank.LevelToUnit(-6), ModesFit.Bank.DecayToUnit(1.2), ModesFit.Bank.DecayToUnit(0.5),
			ModesFit.Bank.KeyLevelToUnit(0), ModesFit.Bank.KeyLevelToUnit(0), 0.3, 0.3, 0.1, 0.9];
		u.Length.ShouldBe(bank.Dims);
		var patch = bank.ToPatch(u, "made");
		patch["gain"] = -50;
		foreach (var velocity in new[] { 0.35, 0.95 })
			ModesFit.Ringing(bank, u, 60, 15000, velocity).Off(Moments.Of(Listen.Render(patch, 60, 1, 1, velocity), Listen.Rate, 15000)).ShouldBeLessThan(2.5, $"at {velocity}");
	}
}
