using System.Globalization;
using System.Text.Json.Nodes;

namespace Analysis.Fit;

/// <summary>
/// One operator's genes: a sine at a ratio of the note (one of <see cref="Genome.Ratios"/>), feeding back on itself or
/// not, heard or not. Its numbers (level, feedback) are searched; its genes are changed by mutation.
/// </summary>
public sealed record OpGene(double Ratio, bool Feedback, bool Heard);

/// <summary>
/// A patch's structure as data: sine operators in order, phase-modulation edges from earlier to later operators (so
/// every genome is a patch Lunelle will build, and no rewiring can make a loop), which are heard, and locks.
/// </summary>
/// <remarks>
/// The numbers follow the Mega Drive's conversion, so any genome of four operators with one feedback on the first is a
/// YM2612 voice: an edge's index is 8π times the modulator's level (its TL), feedback is in radians up to 4π (the chip's
/// FB 7), and a heard operator's level is its loudness.
/// </remarks>
public sealed record Genome(OpGene[] Ops, (int From, int To)[] Edges, bool StructureLocked = false, string? Name = null)
{
	public const double Index = 8 * Math.PI;
	public const double MaxFeedback = 4 * Math.PI;
	public const int MaxOps = 8;

	/// <summary>The ratios a gene may take: half and whole multiples, as the YM2612's MUL.</summary>
	public static readonly double[] Ratios = [0.5, 1, 2, 3, 4, 5, 6, 7, 8, 9, 10, 11, 12, 13, 14, 15];

	/// <summary>Whether an operator sits at half the note, so the tone repeats every two of its periods.</summary>
	public bool HasHalf => Ops.Any(o => o.Ratio % 1 != 0);

	/// <summary>
	/// The note its levels are for, where it follows the keyboard: a target of several pitches gives its middle one, and
	/// then the numbers have two more, how far the modulators' levels and the upper heard operators' change an octave. Null,
	/// one set of levels serves every note.
	/// </summary>
	public double? Pivot { get; init; }

	/// <summary>The numbers searched, all in 0–1: each operator's level, then each feedback amount, then what follows the keyboard.</summary>
	public int Dims => Numbered + (Pivot is null ? 0 : 2);

	private int Numbered => Ops.Length + Ops.Count(o => o.Feedback);

	/// <summary>Decibels an octave from 0–1: −18 to +6.</summary>
	public static double KeyLevel(double u) => Math.Round(-18 + 24 * u, 1);

	/// <summary>Where <see cref="KeyLevel"/> is 0: a level the same on every note.</summary>
	public const double KeyLevelNone = 0.75;

	/// <summary>
	/// How each operator's level follows the keyboard, in decibels an octave: one number for every modulator, and one for the
	/// heard operators over the lowest, which holds still, so the patch's loudness does too.
	/// </summary>
	public double[] KeyLevels(ReadOnlySpan<double> u)
	{
		var keys = new double[Ops.Length];
		if (Pivot is null)
			return keys;
		var lowest = Ops.Where(o => o.Heard).Min(o => o.Ratio);
		for (var i = 0; i < keys.Length; i++)
			keys[i] = !Ops[i].Heard ? KeyLevel(u[Numbered]) : Ops[i].Ratio > lowest ? KeyLevel(u[Numbered + 1]) : 0;
		return keys;
	}

	/// <summary>The levels at a note, from those at the pivot.</summary>
	public double[] LevelsAt(double midi, double[] levels, double[] keys) => Pivot is not { } pivot ? levels
		: [.. levels.Select((l, i) => keys[i] == 0 ? l : l * Math.Pow(10, keys[i] * (midi - pivot) / 12 / 20))];

	/// <summary>What follows the keyboard, in words.</summary>
	public string KeysText(ReadOnlySpan<double> u)
	{
		var keys = KeyLevels(u);
		var parts = Enumerable.Range(0, Ops.Length).Where(i => keys[i] != 0).GroupBy(i => (Ops[i].Heard, keys[i]))
			.Select(g => string.Create(CultureInfo.InvariantCulture, $"{(g.Key.Heard ? "upper" : "modulators")} {g.Key.Item2:+0.#;−0.#}"));
		return string.Join(", ", parts) is { Length: > 0 } text ? $" ({text} dB an octave)" : "";
	}

	/// <summary>Levels from 0–1: −48 dB to 0 dB, and exactly 0 at the bottom (an operator the search turned off).</summary>
	public static double Level(double u) => u < 0.02 ? 0 : Math.Pow(10, -48 * (1 - u) / 20);

	/// <summary>Feedback from 0–1, finer near 0 where small amounts already change the tone.</summary>
	public static double FeedbackAmount(double u) => MaxFeedback * u * u;

	public static double LevelToUnit(double level) => level <= 0 ? 0 : Math.Clamp(1 + 20 * Math.Log10(level) / 48, 0, 1);
	public static double FeedbackToUnit(double fb) => Math.Clamp(Math.Sqrt(fb / MaxFeedback), 0, 1);

	public (double[] Levels, double[] Feedback) Numbers(ReadOnlySpan<double> u)
	{
		var levels = new double[Ops.Length];
		var fb = new double[Ops.Length];
		var at = Ops.Length;
		for (var i = 0; i < Ops.Length; i++)
		{
			levels[i] = Level(u[i]);
			if (Ops[i].Feedback)
				fb[i] = FeedbackAmount(u[at++]);
		}
		return (levels, fb);
	}

	/// <summary>A short signature: what makes two genomes the same structure (ratios aside).</summary>
	public string Shape => $"{Ops.Length}:" + string.Join(",", Edges.OrderBy(e => e).Select(e => $"{e.From}>{e.To}"))
		+ ":h" + string.Join("", Ops.Select(o => o.Heard ? "1" : "0")) + ":f" + string.Join("", Ops.Select(o => o.Feedback ? "1" : "0"));

	public string Key => Shape + ":r" + string.Join(",", Ops.Select(o => o.Ratio.ToString(CultureInfo.InvariantCulture)));

	public override string ToString() => (Name is null ? "" : Name + " ") + string.Join(" ", Ops.Select((o, i) =>
		$"[{i}{(o.Heard ? "*" : "")} ×{o.Ratio.ToString(CultureInfo.InvariantCulture)}{(o.Feedback ? " fb" : "")}"
		+ (Edges.Any(e => e.To == i) ? " ←" + string.Join(",", Edges.Where(e => e.To == i).Select(e => e.From)) : "") + "]"));

	/// <summary>The YM2612's eight algorithms, operators in the order they're computed, feedback on the first.</summary>
	public static Genome Algorithm(int algorithm, double[] ratios)
	{
		(int, int)[] edges = algorithm switch
		{
			0 => [(0, 1), (1, 2), (2, 3)],
			1 => [(0, 2), (1, 2), (2, 3)],
			2 => [(0, 3), (1, 2), (2, 3)],
			3 => [(0, 1), (1, 3), (2, 3)],
			4 => [(0, 1), (2, 3)],
			5 => [(0, 1), (0, 2), (0, 3)],
			6 => [(0, 1)],
			_ => [],
		};
		bool[] heard = algorithm switch
		{
			<= 3 => [false, false, false, true],
			4 => [false, true, false, true],
			5 or 6 => [false, true, true, true],
			_ => [true, true, true, true],
		};
		return new Genome([.. Enumerable.Range(0, 4).Select(i => new OpGene(ratios[i], i == 0, heard[i]))], edges, true, $"alg{algorithm}");
	}

	/// <summary>A structure of no chip's: two to six operators wired and heard at random, most ratios low.</summary>
	public static Genome Random(Random rng)
	{
		while (true)
		{
			var ops = new OpGene[rng.Next(2, 7)];
			for (var i = 0; i < ops.Length; i++)
				ops[i] = new OpGene(rng.Next(2) == 0 ? 1 : Ratios[rng.Next(1, 7)], rng.Next(4) == 0, i == ops.Length - 1 || rng.Next(5) < 2);
			var edges = new List<(int, int)>();
			for (var to = 1; to < ops.Length; to++)
				for (var from = 0; from < to; from++)
					if (rng.NextDouble() < 1.2 / ops.Length)
						edges.Add((from, to));
			var g = new Genome(ops, [.. edges]);
			if (g.Valid)
				return g;
		}
	}

	/// <summary>
	/// A Lunelle patch of this genome with its numbers. Heard operators take <paramref name="heardEnvelope"/> (the
	/// target's, where it's known), modulators <paramref name="modulatorEnvelope"/>, so the tone holds as the note fades
	/// as a sample's does (or give both the same for an FM voice whose tone fades with it).
	/// </summary>
	public JsonObject ToPatch(ReadOnlySpan<double> u, string about, string heardEnvelope, string modulatorEnvelope)
	{
		var (levels, fb) = Numbers(u);
		// Lunelle counts from middle C
		var keys = KeyLevels(u);
		levels = LevelsAt(60, levels, keys);
		var ops = new JsonArray();
		var outs = new JsonArray();
		for (var i = 0; i < Ops.Length; i++)
		{
			var o = new JsonObject { ["name"] = $"op{i + 1}", ["kind"] = "sine" };
			if (Ops[i].Ratio != 1)
				o["ratio"] = Ops[i].Ratio;
			o["envelope"] = Ops[i].Heard ? heardEnvelope : modulatorEnvelope;
			o["level"] = Math.Round(Math.Max(levels[i], 1e-5), levels[i] < 0.01 ? 7 : 5);
			if (fb[i] > 0)
				o["feedback"] = Math.Round(fb[i], 4);
			if (keys[i] != 0)
				o["keyLevel"] = keys[i];
			var mods = Edges.Where(e => e.To == i).Select(e => (JsonNode)new JsonObject { ["op"] = $"op{e.From + 1}", ["index"] = Math.Round(Index, 4) }).ToArray();
			if (mods.Length > 0)
				o["modulatedBy"] = new JsonArray(mods);
			ops.Add((JsonNode)o);
			if (Ops[i].Heard)
				outs.Add((JsonNode)new JsonObject { ["op"] = $"op{i + 1}" });
		}
		return new JsonObject
		{
			["format"] = "lunelle-patch/2",
			["about"] = about,
			["operators"] = ops,
			["out"] = outs,
		};
	}

	/// <summary>Whether every operator is heard or modulates one that matters, and something is heard.</summary>
	public bool Valid
	{
		get
		{
			if (Ops.Length == 0 || Ops.Length > MaxOps || !Ops.Any(o => o.Heard))
				return false;
			if (Edges.Any(e => e.From >= e.To || e.To >= Ops.Length) || Edges.Distinct().Count() != Edges.Length)
				return false;
			var live = new bool[Ops.Length];
			for (var i = Ops.Length - 1; i >= 0; i--)
				live[i] = Ops[i].Heard || Edges.Any(e => e.From == i && live[e.To]);
			return live.All(l => l);
		}
	}
}

/// <summary>A genome and its best numbers so far, so a child can start where its parent got to.</summary>
public sealed record Candidate(Genome Genome, double[] Unit, double Cost);

/// <summary>Changes to a genome's structure and genes, each giving a valid genome or null.</summary>
public static class Mutations
{
	public static Genome? Mutate(Genome g, Random rng, Prior? prior, bool structure)
	{
		for (var attempt = 0; attempt < 20; attempt++)
		{
			var kind = structure && !g.StructureLocked ? rng.Next(9) : 0;
			var child = kind switch
			{
				0 or 1 => Ratio(g, rng, prior),
				2 => AddOp(g, rng, prior),
				3 => RemoveOp(g, rng),
				4 => AddEdge(g, rng),
				5 => RemoveEdge(g, rng),
				6 => MoveEdge(g, rng),
				7 => g with { Ops = Flip(g.Ops, rng.Next(g.Ops.Length), o => o with { Feedback = !o.Feedback }) },
				_ => g with { Ops = Flip(g.Ops, rng.Next(g.Ops.Length), o => o with { Heard = !o.Heard }) },
			};
			if (child is not null && child.Valid && child.Key != g.Key)
				return child with { Name = g.Name is null ? null : g.Name.TrimEnd('+') + "+" };
		}
		return null;
	}

	private static OpGene[] Flip(OpGene[] ops, int i, Func<OpGene, OpGene> change)
	{
		var o = (OpGene[])ops.Clone();
		o[i] = change(o[i]);
		return o;
	}

	private static Genome Ratio(Genome g, Random rng, Prior? prior)
	{
		var i = rng.Next(g.Ops.Length);
		var r = prior?.SampleRatio(rng, g.Ops[i].Heard) ?? Genome.Ratios[rng.Next(Genome.Ratios.Length)];
		// Half the time a step to a neighbour, which keeps most of what the tone was
		if (prior is null && rng.Next(2) == 0)
		{
			var at = Array.IndexOf(Genome.Ratios, g.Ops[i].Ratio);
			r = Genome.Ratios[Math.Clamp(at + (rng.Next(2) == 0 ? -1 : 1), 0, Genome.Ratios.Length - 1)];
		}
		return g with { Ops = Flip(g.Ops, i, o => o with { Ratio = r }) };
	}

	private static Genome? AddOp(Genome g, Random rng, Prior? prior)
	{
		if (g.Ops.Length >= Genome.MaxOps)
			return null;
		// One time in three a new heard operator, alone
		if (rng.Next(3) == 0)
			return g with { Ops = [.. g.Ops, new OpGene(prior?.SampleRatio(rng, true) ?? Genome.Ratios[rng.Next(Genome.Ratios.Length)], false, true)] };
		// Or a new modulator, put before an operator it modulates, the edges after it renumbered
		var target = rng.Next(g.Ops.Length);
		var at = rng.Next(target + 1);
		var ratio = prior?.SampleRatio(rng, false) ?? Genome.Ratios[rng.Next(Genome.Ratios.Length)];
		var ops = g.Ops.ToList();
		ops.Insert(at, new OpGene(ratio, rng.Next(4) == 0, false));
		int Shift(int i) => i >= at ? i + 1 : i;
		var edges = g.Edges.Select(e => (Shift(e.From), Shift(e.To))).Append((at, Shift(target))).ToArray();
		return g with { Ops = [.. ops], Edges = edges };
	}

	private static Genome? RemoveOp(Genome g, Random rng)
	{
		if (g.Ops.Length <= 1)
			return null;
		var at = rng.Next(g.Ops.Length);
		int Shift(int i) => i > at ? i - 1 : i;
		var edges = g.Edges.Where(e => e.From != at && e.To != at).Select(e => (Shift(e.From), Shift(e.To))).ToArray();
		return g with { Ops = [.. g.Ops.Where((_, i) => i != at)], Edges = edges };
	}

	private static Genome? AddEdge(Genome g, Random rng)
	{
		if (g.Ops.Length < 2)
			return null;
		var to = 1 + rng.Next(g.Ops.Length - 1);
		var from = rng.Next(to);
		return g with { Edges = [.. g.Edges, (from, to)] };
	}

	private static Genome? RemoveEdge(Genome g, Random rng)
	{
		if (g.Edges.Length == 0)
			return null;
		var drop = rng.Next(g.Edges.Length);
		return g with { Edges = [.. g.Edges.Where((_, i) => i != drop)] };
	}

	private static Genome? MoveEdge(Genome g, Random rng)
	{
		if (g.Edges.Length == 0 || g.Ops.Length < 2)
			return null;
		var i = rng.Next(g.Edges.Length);
		var to = 1 + rng.Next(g.Ops.Length - 1);
		var edges = (ValueTuple<int, int>[])g.Edges.Clone();
		edges[i] = (rng.Next(to), to);
		return g with { Edges = edges };
	}

	/// <summary>Where a new operator's level starts: −34 dB, an index of half a radian.</summary>
	public const double NewLevel = 0.3;

	/// <summary>A child's starting numbers: its parent's for every operator it kept, and new ones quiet.</summary>
	public static double[] Inherit(Candidate parent, Genome child)
	{
		var u = new double[child.Dims];
		var (pl, pf) = (parent.Unit.AsSpan(0, parent.Genome.Ops.Length).ToArray(), new Dictionary<int, double>());
		var at = parent.Genome.Ops.Length;
		for (var i = 0; i < parent.Genome.Ops.Length; i++)
			if (parent.Genome.Ops[i].Feedback)
				pf[i] = parent.Unit[at++];
		// Operators line up by position when the count is the same. One was put in or taken out otherwise, and the ones kept are
		// the parent's own objects: each takes its own numbers along. A new one starts quiet, so the child starts as its parent
		var same = parent.Genome.Ops.Length == child.Ops.Length;
		var fAt = child.Ops.Length;
		for (var i = 0; i < child.Ops.Length; i++)
		{
			var from = same ? i : Array.FindIndex(parent.Genome.Ops, o => ReferenceEquals(o, child.Ops[i]));
			u[i] = from < 0 ? NewLevel : pl[from];
			if (child.Ops[i].Feedback)
				u[fAt++] = pf.TryGetValue(from, out var f) ? f : 0.3;
		}
		if (child.Pivot is not null)
			for (var i = 0; i < 2; i++)
				u[fAt + i] = parent.Genome.Pivot is null ? Genome.KeyLevelNone : parent.Unit[at + i];
		return u;
	}
}
