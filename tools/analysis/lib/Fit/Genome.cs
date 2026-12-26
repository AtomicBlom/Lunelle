using System.Globalization;
using System.Text.Json.Nodes;
using BinaryVibrance.Lunelle.Chip;

namespace Analysis.Fit;

/// <summary>What an operator makes. Only a sine can be modulated or feed back, as in Lunelle; any of them can modulate.</summary>
public enum OpKind { Sine, Saw, Pulse }

/// <summary>
/// One operator's genes: a wave at a ratio of the note (one of <see cref="Genome.Ratios"/>), feeding back on itself or
/// not, heard or not. Its numbers (level, and a sine's feedback or a pulse's width) are searched; its genes are changed by
/// mutation.
/// </summary>
public sealed record OpGene(double Ratio, bool Feedback, bool Heard, OpKind Kind = OpKind.Sine)
{
	/// <summary>Whether it has a second number: feedback, or a pulse's width.</summary>
	public bool HasOwn => Feedback || Kind == OpKind.Pulse;
}

/// <summary>A patch's filter at one note.</summary>
public readonly record struct FilterNow(FilterKind Kind, double Hz, double Q)
{
	/// <summary>The power it passes at a frequency: Lunelle's own filter (<c>Svf</c>), whose response at a rate is exactly this.</summary>
	public double Power(double hz, int rate)
	{
		if (hz >= rate / 2.0)
			return 0;
		var s = Math.Tan(Math.PI * hz / rate) / Math.Tan(Math.PI * Math.Clamp(Hz, 20, 0.45 * rate) / rate);
		var k = 1 / Math.Max(Q, 0.3);
		var under = (1 - s * s) * (1 - s * s) + k * k * s * s;
		return Kind switch { FilterKind.LowPass => 1, FilterKind.BandPass => k * k * s * s, _ => s * s * s * s } / under;
	}

	/// <summary>A tone through it. Noise is taken as white, so a low-pass takes away more of it than of the tone.</summary>
	public Harmonics Through(Harmonics tone, double f0, int rate)
	{
		var power = new double[tone.Power.Length];
		double before = 0, after = 0, noise = 0;
		for (var k = 1; k < power.Length; k++)
		{
			power[k] = tone.Power[k] * Power(k * f0, rate);
			before += tone.Power[k];
			after += power[k];
		}
		const int steps = 24;
		for (var i = 0; i < steps; i++)
			noise += Power((i + 0.5) * rate / 2 / steps, rate) / steps;
		return tone with { Power = power, NoiseDb = tone.NoiseDb + 10 * Math.Log10((noise + 1e-12) * (before + 1e-30) / (after + 1e-30)) };
	}
}

/// <summary>
/// A patch's structure as data: operators in order, phase-modulation edges from earlier to later operators (so
/// every genome is a patch Lunelle will build, and no rewiring can make a loop), which are heard, a filter, and locks.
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

	/// <summary>The filter over everything heard, or none.</summary>
	public FilterKind? Filter { get; init; }

	/// <summary>
	/// The numbers searched, all in 0–1: each operator's level, then each feedback amount or pulse width, then what follows
	/// the keyboard, then the filter's cutoff, resonance and (where there's a keyboard to follow) tracking, then the envelopes', then how far each
	/// operator and the filter follow the velocity.
	/// </summary>
	public int Dims => VelocityAt + (Dynamic ? Ops.Length + (Filter is null ? 0 : 1) : 0);

	/// <summary>Whether how it follows the velocity is searched, for a target with notes soft and loud.</summary>
	public bool Dynamic { get; init; }

	/// <summary>Where those numbers start: last of all.</summary>
	public int VelocityAt => TimeAt + (Time?.Dims(Ops.Length, Pivot is not null) ?? 0);

	/// <summary>Where they start from: following it a little.</summary>
	public const double VelocityStart = 0.25;

	/// <summary>What of the envelopes is searched too, or null for the target's own on every operator.</summary>
	public Timing? Time { get; init; }

	/// <summary>Where the envelopes' numbers start.</summary>
	public int TimeAt => FilterAt + FilterDims;

	private int FilterDims => Filter is null ? 0 : Pivot is null ? 2 : 3;

	/// <summary>How many things there are to turn: the operators, and the filter.</summary>
	public int Parts => Ops.Length + (Filter is null ? 0 : 1);

	private int Numbered => Ops.Length + Ops.Count(o => o.HasOwn);

	/// <summary>Where the filter's numbers start.</summary>
	public int FilterAt => Numbered + (Pivot is null ? 0 : 2);

	/// <summary>A filter as good as open: at the top of its range, flat, following the note halfway.</summary>
	public static readonly double[] FilterOpen = [1, QToUnit(0.7), 0.5];

	private static double QToUnit(double q) => Math.Log2(q / 0.5) / 4;

	/// <summary>Numbers to start a search from, with nothing known: levels well up, a pulse near square, the filter at 2 kHz.</summary>
	public double[] Middle()
	{
		var u = Enumerable.Repeat(0.6, Dims).ToArray();
		var at = Ops.Length;
		foreach (var o in Ops)
			if (o.HasOwn)
				u[at++] = o.Kind == OpKind.Pulse ? 0.9 : 0.6;
		if (Pivot is not null)
			u[at] = u[at + 1] = KeyLevelNone;
		if (Filter is not null)
			(FilterOpen.AsSpan(1, FilterDims - 1)).CopyTo(u.AsSpan(FilterAt + 1));
		StartTimes(u);
		u.AsSpan(VelocityAt).Fill(VelocityStart);
		return u;
	}

	private void StartTimes(double[] u)
	{
		if (Time is not { } time)
			return;
		if (time.Struck)
			for (var i = 0; i < Ops.Length; i++)
				u[TimeAt + i] = time.StartOf(Ops[i].Heard);
		else
			(u[TimeAt], u[TimeAt + 1]) = (time.StartOf(true), time.StartOf(false));
		if (time.Struck && Pivot is not null)
			u[VelocityAt - 1] = u[VelocityAt - 2] = Timing.KeyDecayStart;
	}

	/// <summary>Numbers for this genome from those of the same one with less searched: what they lack starts where <see cref="Middle"/> has it.</summary>
	public double[] Extend(double[] unit)
	{
		var u = Middle();
		unit.CopyTo(u, 0);
		return u;
	}

	/// <summary>Each operator's envelope at a note, where the envelopes are searched, and the keyDecay it has.</summary>
	public (Shape Shape, double KeyDecay) EnvelopeOf(int op, double midi, ReadOnlySpan<double> u)
	{
		var time = Time!;
		var own = Ops[op].Heard ? time.Heard : time.Bent;
		if (!time.Struck)
			return (own with { Attack = Timing.Attack(u[TimeAt + (Ops[op].Heard ? 0 : 1)]) }, 0);
		var key = Pivot is null ? 0 : Timing.KeyDecay(u[TimeAt + Ops.Length + (Ops[op].Heard ? 0 : 1)]);
		return (own with { Sustain = 0, Decay = Timing.Decay(u[TimeAt + op]) * Math.Pow(1 - key, (midi - (Pivot ?? midi)) / 12) }, key);
	}

	/// <summary>The filter's cutoff at the pivot (100 Hz to 16 kHz), its Q (0.5 to 8), and how far the cutoff follows the note.</summary>
	private (double Hz, double Q, double Track) FilterNumbers(ReadOnlySpan<double> u) =>
		(100 * Math.Pow(160, u[FilterAt]), 0.5 * Math.Pow(2, 4 * u[FilterAt + 1]), Pivot is null ? 0 : u[FilterAt + 2]);

	/// <summary>How far an operator follows the velocity, 0 to 1, or the filter: the number after the operators'.</summary>
	public double Follows(int op, ReadOnlySpan<double> u) => Dynamic ? Math.Round(u[VelocityAt + op], 3) : 0;

	/// <summary>The filter at a note and a velocity, if it has one.</summary>
	public FilterNow? FilterFor(double midi, ReadOnlySpan<double> u, double velocity = 1)
	{
		if (Filter is not { } kind)
			return null;
		var (hz, q, track) = FilterNumbers(u);
		return new(kind, hz * Math.Pow(2, track * (midi - (Pivot ?? midi)) / 12 + 4 * Follows(Ops.Length, u) * (velocity - 1)), q);
	}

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

	/// <summary>A pulse's width from 0–1: a tenth to a square. Past a half it's the same wave upside down.</summary>
	public static double Width(double u) => 0.1 + 0.4 * u;

	/// <summary>Each operator's level, and its own second number: a sine's feedback, a pulse's width.</summary>
	public (double[] Levels, double[] Feedback) Numbers(ReadOnlySpan<double> u)
	{
		var levels = new double[Ops.Length];
		var fb = new double[Ops.Length];
		var at = Ops.Length;
		for (var i = 0; i < Ops.Length; i++)
		{
			levels[i] = Level(u[i]);
			if (Ops[i].HasOwn)
				fb[i] = Ops[i].Kind == OpKind.Pulse ? Width(u[at++]) : FeedbackAmount(u[at++]);
		}
		return (levels, fb);
	}

	/// <summary>A short signature: what makes two genomes the same structure (ratios aside).</summary>
	public string Shape => $"{Ops.Length}:" + string.Join(",", Edges.OrderBy(e => e).Select(e => $"{e.From}>{e.To}"))
		+ ":h" + string.Join("", Ops.Select(o => o.Heard ? "1" : "0")) + ":f" + string.Join("", Ops.Select(o => o.Feedback ? "1" : "0"))
		+ (Ops.Any(o => o.Kind != OpKind.Sine) ? ":k" + string.Join("", Ops.Select(o => (int)o.Kind)) : "") + (Filter is { } f ? $":{f}" : "");

	public string Key => Shape + ":r" + string.Join(",", Ops.Select(o => o.Ratio.ToString(CultureInfo.InvariantCulture)));

	public override string ToString() => (Name is null ? "" : Name + " ") + string.Join(" ", Ops.Select((o, i) =>
		$"[{i}{(o.Heard ? "*" : "")}{(o.Kind == OpKind.Sine ? "" : o.Kind == OpKind.Saw ? " saw" : " pulse")} ×{o.Ratio.ToString(CultureInfo.InvariantCulture)}{(o.Feedback ? " fb" : "")}"
		+ (Edges.Any(e => e.To == i) ? " ←" + string.Join(",", Edges.Where(e => e.To == i).Select(e => e.From)) : "") + "]"))
		+ Filter switch { FilterKind.LowPass => " through a low-pass", FilterKind.BandPass => " through a band-pass", FilterKind.HighPass => " through a high-pass", _ => "" };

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

	/// <summary>A structure of no chip's: one to five operators of any kind, wired and heard at random, most ratios low, half of them filtered.</summary>
	public static Genome Random(Random rng)
	{
		while (true)
		{
			var ops = new OpGene[rng.Next(1, 6)];
			for (var i = 0; i < ops.Length; i++)
				ops[i] = new OpGene(rng.Next(2) == 0 ? 1 : Ratios[rng.Next(1, 7)], rng.Next(4) == 0, i == ops.Length - 1 || rng.Next(5) < 2);
			var edges = new List<(int, int)>();
			for (var to = 1; to < ops.Length; to++)
				for (var from = 0; from < to; from++)
					if (rng.NextDouble() < 1.2 / ops.Length)
						edges.Add((from, to));
			// One in three that nothing modulates is a wave
			for (var i = 0; i < ops.Length; i++)
				if (rng.Next(3) == 0 && !edges.Any(e => e.Item2 == i))
					ops[i] = ops[i] with { Feedback = false, Kind = rng.Next(2) == 0 ? OpKind.Saw : OpKind.Pulse };
			var g = new Genome(ops, [.. edges]) { Filter = rng.Next(2) == 0 ? FilterKind.LowPass : null };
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
			var o = new JsonObject { ["name"] = $"op{i + 1}", ["kind"] = Ops[i].Kind.ToString().ToLowerInvariant() };
			if (Ops[i].Ratio != 1)
				o["ratio"] = Ops[i].Ratio;
			o["envelope"] = Ops[i].Heard ? heardEnvelope : modulatorEnvelope;
			if (Time is not null)
			{
				var (shape, keyDecay) = EnvelopeOf(i, 60, u);
				o["envelope"] = shape.ToString();
				if (keyDecay > 0)
					o["keyDecay"] = keyDecay;
			}
			o["level"] = Math.Round(Math.Max(levels[i], 1e-5), levels[i] < 0.01 ? 7 : 5);
			if (Ops[i].Kind == OpKind.Pulse)
				o["pulseWidth"] = Math.Round(fb[i], 3);
			else if (fb[i] > 0)
				o["feedback"] = Math.Round(fb[i], 4);
			if (keys[i] != 0)
				o["keyLevel"] = keys[i];
			if (Follows(i, u) is > 0 and var follows)
				o["velocity"] = follows;
			var mods = Edges.Where(e => e.To == i).Select(e => (JsonNode)new JsonObject { ["op"] = $"op{e.From + 1}", ["index"] = Math.Round(Index, 4) }).ToArray();
			if (mods.Length > 0)
				o["modulatedBy"] = new JsonArray(mods);
			ops.Add((JsonNode)o);
			if (Ops[i].Heard)
				outs.Add((JsonNode)new JsonObject { ["op"] = $"op{i + 1}" });
		}
		var patch = new JsonObject
		{
			["format"] = "lunelle-patch/2",
			["about"] = about,
			["operators"] = ops,
			["out"] = outs,
		};
		if (FilterFor(60, u) is { } filter)
		{
			patch["filter"] = new JsonObject
			{
				["kind"] = char.ToLowerInvariant(filter.Kind.ToString()[0]) + filter.Kind.ToString()[1..],
				["cutoff"] = Math.Round(filter.Hz, 1),
				["q"] = Math.Round(filter.Q, 3),
			};
			if (FilterNumbers(u).Track is > 0 and var track)
				patch["filter"]!["keyTrack"] = Math.Round(track, 3);
			if (Follows(Ops.Length, u) is > 0 and var follows)
				patch["filter"]!["velocity"] = follows;
		}
		return patch;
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
			if (Ops.Where((o, i) => o.Kind != OpKind.Sine && (o.Feedback || Edges.Any(e => e.To == i))).Any())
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
			var kind = structure && !g.StructureLocked ? rng.Next(12) : 0;
			var child = kind switch
			{
				0 or 1 => Ratio(g, rng, prior),
				2 => AddOp(g, rng, prior),
				3 => RemoveOp(g, rng),
				4 => AddEdge(g, rng),
				5 => RemoveEdge(g, rng),
				6 => MoveEdge(g, rng),
				7 => g with { Ops = Flip(g.Ops, rng.Next(g.Ops.Length), o => o with { Feedback = !o.Feedback }) },
				8 => g with { Ops = Flip(g.Ops, rng.Next(g.Ops.Length), o => o with { Heard = !o.Heard }) },
				9 or 10 => g with { Ops = Flip(g.Ops, rng.Next(g.Ops.Length), o => Turned(o, (OpKind)(((int)o.Kind + rng.Next(1, 3)) % 3))) },
				// Mostly a low-pass, on or off
				_ => g with { Filter = g.Filter is null ? rng.Next(4) switch { 0 => FilterKind.HighPass, 1 => FilterKind.BandPass, _ => FilterKind.LowPass } : null },
			};
			if (child is not null && child.Valid && child.Key != g.Key)
				return child with { Name = g.Name is null ? null : g.Name.TrimEnd('+') + "+" };
		}
		return null;
	}

	private static OpGene Turned(OpGene o, OpKind kind) => o with { Kind = kind, Feedback = o.Feedback && kind == OpKind.Sine };

	private static OpKind Kind(Random rng, int oneIn) => rng.Next(oneIn) == 0 ? rng.Next(2) == 0 ? OpKind.Saw : OpKind.Pulse : OpKind.Sine;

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
			return g with { Ops = [.. g.Ops, new OpGene(prior?.SampleRatio(rng, true) ?? Genome.Ratios[rng.Next(Genome.Ratios.Length)], false, true, Kind(rng, 3))] };
		// Or a new modulator, put before an operator it modulates, the edges after it renumbered
		var target = rng.Next(g.Ops.Length);
		var at = rng.Next(target + 1);
		var ratio = prior?.SampleRatio(rng, false) ?? Genome.Ratios[rng.Next(Genome.Ratios.Length)];
		var ops = g.Ops.ToList();
		ops.Insert(at, Turned(new OpGene(ratio, rng.Next(4) == 0, false), Kind(rng, 5)));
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
			if (parent.Genome.Ops[i].HasOwn)
				pf[i] = parent.Unit[at++];
		// Operators line up by position when the count is the same. One was put in or taken out otherwise, and the ones kept are
		// the parent's own objects: each takes its own numbers along. A new one starts quiet, so the child starts as its parent
		var same = parent.Genome.Ops.Length == child.Ops.Length;
		var fAt = child.Ops.Length;
		for (var i = 0; i < child.Ops.Length; i++)
		{
			var from = same ? i : Array.FindIndex(parent.Genome.Ops, o => ReferenceEquals(o, child.Ops[i]));
			u[i] = from < 0 ? NewLevel : pl[from];
			if (child.Ops[i].HasOwn)
				u[fAt++] = pf.TryGetValue(from, out var f) && parent.Genome.Ops[from].Kind == child.Ops[i].Kind ? f : child.Ops[i].Kind == OpKind.Pulse ? 0.9 : 0.3;
		}
		if (child.Pivot is not null)
			for (var i = 0; i < 2; i++)
				u[fAt + i] = parent.Genome.Pivot is null ? Genome.KeyLevelNone : parent.Unit[at + i];
		// A filter put in starts open, so the child starts as its parent
		for (var i = child.FilterAt; i < child.TimeAt; i++)
			u[i] = parent.Genome.Filter == child.Filter ? parent.Unit[parent.Genome.FilterAt + i - child.FilterAt] : Genome.FilterOpen[i - child.FilterAt];
		if (child.Filter is FilterKind.HighPass && parent.Genome.Filter is null)
			u[child.FilterAt] = 0;
		if (child.Time is { } time)
		{
			var (mine, theirs) = (child.TimeAt, parent.Genome.TimeAt);
			var kept = time.Struck ? child.Ops.Length : 0;
			for (var i = 0; i < kept; i++)
			{
				var from = same ? i : Array.FindIndex(parent.Genome.Ops, o => ReferenceEquals(o, child.Ops[i]));
				u[mine + i] = from < 0 ? time.StartOf(child.Ops[i].Heard) : parent.Unit[theirs + from];
			}
			for (var i = kept; mine + i < child.VelocityAt; i++)
				u[mine + i] = parent.Unit[parent.Genome.VelocityAt - (child.VelocityAt - mine - i)];
		}
		if (child.Dynamic)
		{
			for (var i = 0; i < child.Ops.Length; i++)
			{
				var from = same ? i : Array.FindIndex(parent.Genome.Ops, o => ReferenceEquals(o, child.Ops[i]));
				u[child.VelocityAt + i] = from < 0 ? Genome.VelocityStart : parent.Unit[parent.Genome.VelocityAt + from];
			}
			if (child.Filter is not null)
				u[^1] = parent.Genome.Filter is null ? 0 : parent.Unit[^1];
		}
		return u;
	}
}
