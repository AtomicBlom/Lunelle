using System.Collections.Concurrent;

namespace Analysis.Fit;

/// <summary>A scored genome, and where it falls on the palette: brightness against the target's, how hollow, how many operators.</summary>
public sealed record Scored(Genome Genome, double[] Unit, double Cost, double BrightnessOff, double OddShare);

/// <summary>
/// How evenly a patch plays over the keyboard. Levels that follow it can make one end far louder than the other, which no
/// note's own bands show, being against its loudest. It's the patch's own evenness, not the reference's loudness, since
/// recordings are often levelled and a struck one is quieter the sooner it dies.
/// </summary>
public static class Evenness
{
	/// <summary>Within this many dB of its mean, a note is as loud as the rest.</summary>
	public const double Free = 3;

	/// <summary>The furthest note from the mean, over what's free, 6 dB being 1.</summary>
	public static double Charge(ReadOnlySpan<double> db)
	{
		double mean = 0, furthest = 0;
		foreach (var v in db)
			mean += v / db.Length;
		foreach (var v in db)
			furthest = Math.Max(furthest, Math.Abs(v - mean));
		return Math.Max(0, furthest - Free) / 6;
	}
}

/// <summary>
/// The sustained judge, on the fast path: at each of the target's notes, the steady tone's ERB band levels (masked) as
/// the RMS of their difference in dB (6 dB counting 1), and its brightness, the difference of centres in ERB (half a
/// band counting 1 alongside it). What it would leave between its harmonics, more than the reference has, is charged for (<see cref="Noise"/>). With the SNES stage, the tone is heard through it first.
/// </summary>
public sealed class Judge(Target target, bool snesStage = false)
{
	// What the envelopes leave of a level by the time the tone is read: a struck patch's modulators have fallen by then too
	private readonly double _heard = Listen.LevelLeft(target.HeardEnvelope, target.HoldSeconds), _bent = Listen.LevelLeft(target.ModulatorEnvelope, target.HoldSeconds);

	private readonly StagedNote[]? _staged = snesStage ? [.. target.Notes.Select(n => new StagedNote(n))] : null;

	public Target Target => target;

	// How long the stretch is that a steady tone is read from
	private const double Steady = 16384.0 / 48000;

	// A note whose envelopes are searched, at each moment it's judged at: every operator as loud as its envelope leaves it then
	private double Moving(TargetNote note, Shape[] shapes, double[] levels, Func<double[], Harmonics> played)
	{
		var at = target.Read!;
		var wanted = note.Moments(target.MaxHz, at);
		var power = new double[at.Length][];
		for (var m = 0; m < at.Length; m++)
		{
			if (wanted.Power[m] is null)
				continue;
			var tone = played([.. levels.Select((l, o) => l * shapes[o].Over(at[m], Moments.Window))]);
			power[m] = new double[Ear.Bands];
			for (var k = 1; k < tone.Power.Length; k++)
				if (k * note.Tone.F0 / tone.Step <= target.MaxHz)
					Moments.Add(power[m], k * note.Tone.F0 / tone.Step, tone.Power[k]);
		}
		return wanted.Off(new Moments(power));
	}

	public (double Cost, double BrightnessOff, double OddShare) Score(Genome g, double[] u)
	{
		var (levels, fb) = g.Numbers(u);
		var keys = g.KeyLevels(u);
		if (!g.Ops.Where((o, i) => o.Heard && levels[i] > 0).Any())
			return (100, 0, 0);
		double bright = 0, odd = 0;
		Span<double> loud = stackalloc double[target.Notes.Length], costs = stackalloc double[target.Notes.Length];
		for (var i = 0; i < target.Notes.Length; i++)
		{
			var note = target.Notes[i];
			var filter = g.FilterFor(note.Midi, u, note.Velocity);
			var at = g.LevelsAt(note.Midi, levels, keys);
			if (g.Dynamic)
				at = [.. at.Select((l, o) => l * Dynamics.Level(g.Follows(o, u), note.Velocity))];
			// Exactly the reference's harmonics, placed at its pitch: the period is snapped, the comparison is not
			Harmonics Played(double[] now)
			{
				var tone = FastPath.Tone(g, now, fb, note.Period * (_staged?[i].Slower ?? 1), _staged?[i].Needed ?? note.Tone.Power.Length - 1, double.MaxValue);
				return filter?.Through(tone, note.Tone.F0 / tone.Step, FastPath.Rate * (_staged?[i].Slower ?? 1)) ?? tone;
			}
			Shape[]? shapes = g.Time is null ? null : [.. g.Ops.Select((_, o) => g.EnvelopeOf(o, note.Midi, u).Shape)];
			var raw = Played(shapes is null ? [.. at.Select((l, o) => l * (g.Ops[o].Heard ? _heard : _bent))] : [.. at.Select((l, o) => l * shapes[o].Over(0.1, Steady))]);
			var tone = raw with { F0 = note.Tone.F0 / raw.Step };
			if (tone.Power.Skip(1).Sum() <= 1e-20)
				return (100, 0, 0);
			loud[i] = 10 * Math.Log10(raw.Power.Sum() * raw.F0 * raw.F0) + Dynamics.Db(note.Velocity);
			if (_staged is not null)
			{
				costs[i] += _staged[i].Overshoot(tone);
				tone = _staged[i].Through(tone);
				if (tone.Power.Skip(1).Sum() <= 1e-20)
					return (100, 0, 0);
			}
			var (wanted, centre) = _staged is null ? (note.Bands, note.Centre) : (_staged[i].Bands, _staged[i].Centre);
			var off = Ear.Centre(tone) - centre;
			costs[i] += (shapes is null ? Listen.BandsOff(Ear.BandLevels(tone), wanted) : Moving(note, shapes, at, Played)) / 6
				+ Math.Abs(off) * 2 + Noise.Charge(raw.NoiseDb, note.NoiseDb);
			bright += off;
			odd += Ear.OddShare(tone);
		}
		var n = target.Notes.Length;
		return (OverNotes.Cost(costs) + Dynamics.Charge(target, loud, g.Pivot is not null), bright / n, odd / n);
	}
}

/// <summary>
/// The palette (MAP-Elites): the best patch found in each cell of operator count × brightness against the target (in
/// quarter ERB steps, ±1.5) × odd harmonics' share (in fifths). Every scoring is offered to it, so it fills as the
/// search runs, and ends as a set of voices near the target, each different from the rest.
/// </summary>
public sealed class Palette
{
	private readonly ConcurrentDictionary<(int, bool, int, int), Scored> _cells = new();

	public void Offer(Scored s)
	{
		var key = (s.Genome.Ops.Length, s.Genome.Filter is not null, (int)Math.Round(Math.Clamp(s.BrightnessOff, -1.5, 1.5) * 4), (int)Math.Min(4, s.OddShare * 5));
		_cells.AddOrUpdate(key, s, (_, old) => s.Cost < old.Cost ? s : old);
	}

	public IReadOnlyList<Scored> Cells => [.. _cells.Values.OrderBy(s => s.Cost)];

	/// <summary>The best at each count of parts (the operators, and a filter) that beats every patch with fewer: error against complexity.</summary>
	public IReadOnlyList<Scored> Front()
	{
		var best = _cells.Values.GroupBy(s => s.Genome.Parts).Select(g => g.MinBy(s => s.Cost)!).OrderBy(s => s.Genome.Parts).ToList();
		var front = new List<Scored>();
		foreach (var s in best)
			if (front.Count == 0 || s.Cost < front[^1].Cost)
				front.Add(s);
		return front;
	}
}

/// <summary>
/// The search over structures: each round, every candidate's numbers are fitted by CMA-ES in stages (all of them
/// briefly, the best third longer, the best of those fully: successive halving), then the survivors (the best of each
/// shape first, so a new structure isn't lost to a well-tuned old one) breed the next round's candidates by mutation,
/// each starting from its parent's numbers.
/// </summary>
public sealed class Search(Judge judge, Prior? prior, int seed, bool openStructure, TextWriter log)
{
	/// <summary>What every genome scored; searches after one another may share it.</summary>
	public Palette Palette { get; init; } = new();
	public int[] Stages { get; init; } = [120, 500, 1600];
	public int Survivors { get; init; } = 16;
	public int PoolSize { get; init; } = 72;

	private long _evals;

	// The same on every run, as a string's own hash code isn't (FNV-1a)
	private static int Seed(string of) => unchecked((int)of.Aggregate(2166136261u, (h, c) => (h ^ c) * 16777619u));

	private Candidate Fit(Candidate c, int budget, int stream)
	{
		var rng = new Random(Seed($"{seed} {c.Genome.Key} {budget} {stream}"));
		double Cost(double[] u)
		{
			Interlocked.Increment(ref _evals);
			var (cost, bright, odd) = judge.Score(c.Genome, u);
			Palette.Offer(new Scored(c.Genome, u, cost, bright, odd));
			return cost;
		}
		var sigma = budget <= Stages[0] ? 0.3 : budget <= Stages[1] ? 0.15 : 0.08;
		var (best, cost) = Cmaes.Minimize(Cost, c.Unit, sigma, budget, rng);
		return cost < c.Cost ? new Candidate(c.Genome, best, cost) : c;
	}

	public Candidate Run(IEnumerable<Candidate> start, int rounds)
	{
		var rng = new Random(seed);
		var pool = start.ToList();
		var clock = System.Diagnostics.Stopwatch.StartNew();
		List<Candidate> survivors = [];
		for (var round = 0; round < rounds; round++)
		{
			var current = pool;
			for (var stage = 0; stage < Stages.Length; stage++)
			{
				var budget = Stages[stage];
				var fitted = new Candidate[current.Count];
				Parallel.For(0, current.Count, i => fitted[i] = Fit(current[i], budget, stage));
				var keep = stage == Stages.Length - 1 ? fitted.Length : Math.Max(Survivors, fitted.Length / 3);
				current = Diverse(fitted, keep);
			}
			survivors = Diverse([.. current, .. survivors], Survivors);
			var best = survivors[0];
			log.WriteLine($"round {round + 1}: best {best.Cost:0.000} {best.Genome}  ({Interlocked.Read(ref _evals)} scored, {clock.Elapsed.TotalSeconds:0}s)");
			if (round == rounds - 1)
				break;
			// Breed: children of the survivors, the better ones more often
			var next = new List<Candidate>();
			var seen = new HashSet<string>(survivors.Select(s => s.Genome.Key));
			for (var attempt = 0; next.Count < PoolSize - survivors.Count && attempt < PoolSize * 20; attempt++)
			{
				var parent = survivors[(int)(Math.Pow(rng.NextDouble(), 2) * survivors.Count)];
				var child = Mutations.Mutate(parent.Genome, rng, prior, openStructure);
				if (child is null || !seen.Add(child.Key))
					continue;
				next.Add(new Candidate(child, Mutations.Inherit(parent, child), double.PositiveInfinity));
			}
			pool = [.. survivors, .. next];
		}
		return survivors[0];
	}

	// The best of each shape first, then the best of the rest, to the count
	private static List<Candidate> Diverse(IEnumerable<Candidate> all, int count)
	{
		var unique = all.GroupBy(c => c.Genome.Key).Select(g => g.MinBy(c => c.Cost)!).OrderBy(c => c.Cost).ToList();
		var leaders = unique.GroupBy(c => c.Genome.Shape).Select(g => g.First()).Take(count / 2).ToList();
		var rest = unique.Except(leaders).Take(count - leaders.Count);
		return [.. leaders.Concat(rest).OrderBy(c => c.Cost)];
	}
}
