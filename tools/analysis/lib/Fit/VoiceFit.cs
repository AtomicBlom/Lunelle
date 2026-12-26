using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Analysis.Fit;

/// <summary>How a voice is fitted: how long the search runs, whether it may leave the YM2612's structures, what it starts
/// from, and what the choice between the results charges.</summary>
public sealed record VoiceFitOptions
{
	public int Rounds { get; init; } = 12;
	public int Seed { get; init; } = 1;

	/// <summary>How many times to search, each from a start of its own: one search can settle on a middling structure.</summary>
	public int Searches { get; init; } = 3;
	public bool Open { get; init; }

	/// <summary>Patches are judged as a SNES would play them (<see cref="Fit.SnesStage"/>), for a reference that one did. Off, they're judged as they are.</summary>
	public bool SnesStage { get; init; }
	public Prior? Prior { get; init; }

	/// <summary>The harmonic wave alone, with no search.</summary>
	public bool HarmonicOnly { get; init; }

	/// <summary>Added to an operator patch's cost for each operator, and for a filter, so of two that sound alike the simpler wins.</summary>
	public double OperatorCharge { get; init; } = 0.02;

	/// <summary>
	/// Added to a harmonic wave's cost. Its numbers mean nothing to whoever opens the patch, where an operator's can be
	/// turned by ear, so it's the fallback: at 0.75 the operator patches have to be about 4.5 dB a band further from the
	/// target before it's chosen.
	/// </summary>
	public double HarmonicPenalty { get; init; } = 0.75;
}

/// <summary>What a fit found: every finalist, heard through Lunelle, and the one it chose.</summary>
public sealed record VoiceFitResult(IReadOnlyList<Heard> Finalists, Heard Chosen, string Summary);

/// <summary>
/// Fits a voice both ways at once, by a search over operators and as one harmonic wave, judges both by the same render
/// through Lunelle, and chooses between them: an operator patch, unless none comes near.
/// </summary>
public static class VoiceFit
{
	public static double Weighed(Heard h, VoiceFitOptions options) =>
		h.FullCost + (h.Harmonic ? options.HarmonicPenalty : options.OperatorCharge * h.Parts);

	/// <summary>
	/// The operator patch with the least weighed cost, unless the best harmonic wave is nearer the target than it by more
	/// than the penalty. What operators charge ranks them among themselves only: it never counts for the wave.
	/// </summary>
	public static Heard Choose(IReadOnlyList<Heard> finalists, VoiceFitOptions options)
	{
		var operators = finalists.Where(h => !h.Harmonic).MinBy(h => Weighed(h, options));
		var wave = finalists.Where(h => h.Harmonic).MinBy(h => h.FullCost);
		if (operators is null || wave is null)
			return operators ?? wave ?? throw new ArgumentException("nothing to choose from");
		return wave.FullCost + options.HarmonicPenalty < operators.FullCost ? wave : operators;
	}

	public static VoiceFitResult Run(Target target, VoiceFitOptions options, TextWriter log)
	{
		if (options.SnesStage && target.Notes.Any(n => n.SampleRate is null))
			throw new ArgumentException($"the SNES stage needs the rate {target.Name}'s sample plays at, and there is no loop to tell it by: give it (--sample-rate)");
		var clock = System.Diagnostics.Stopwatch.StartNew();
		// The wave takes seconds and one thread's worth of work; the search has the rest of the machine meanwhile
		var waves = Task.Run(() => HarmonicFit.Run(target, TextWriter.Null, options.SnesStage));
		var operators = options.HarmonicOnly ? [] : Operators(target, options, log);
		// What rings, for what's struck: not a YM2612's, nor yet heard through the SNES stage
		if (target.Struck && options is { Open: true, SnesStage: false, HarmonicOnly: false })
			operators = [.. operators, .. ModesFit.Run(target, options.Seed)];
		// Noise, for the nearest of them: a YM2612's voices have none, and the SNES stage's bands don't tell it from the tone
		if (options is { Open: true, SnesStage: false, HarmonicOnly: false })
			operators = [.. operators, .. operators.OrderBy(h => Weighed(h, options)).Take(6).ToList().SelectMany(h => NoiseFit.Add(h, target, options.Seed))];
		var finalists = operators.Concat(waves.GetAwaiter().GetResult().Take(options.HarmonicOnly ? int.MaxValue : 3))
			.OrderBy(h => Weighed(h, options)).ToList();
		var chosen = Choose(finalists, options);
		var how = options.HarmonicOnly ? "one harmonic wave"
			: string.Create(CultureInfo.InvariantCulture, $"{(options.Open ? "structure open" : "the YM2612's structures")}, {options.Searches} searches of {options.Rounds} rounds, seed {options.Seed}{(options.Prior is null ? "" : ", with a prior")}");
		if (options.SnesStage)
			how += ", heard through the SNES stage";
		return new(finalists, chosen, string.Create(CultureInfo.InvariantCulture,
			$"Chosen: {chosen.Label}{(chosen.Harmonic && !options.HarmonicOnly ? " (the fallback: no operator patch came near)" : "")}. {char.ToUpperInvariant(how[0])}{how[1..]}, {clock.Elapsed.TotalSeconds:0} s."));
	}

	/// <summary>Writes the listening page, every finalist's patch, and the chosen one as <c>chosen.patch.json</c>.</summary>
	public static void Write(string outDir, Target target, VoiceFitResult result, VoiceFitOptions options)
	{
		Listen.Page(outDir, target, result.Finalists, result.Summary, result.Chosen, h => Weighed(h, options));
		File.WriteAllText(Path.Combine(outDir, "chosen.patch.json"), result.Chosen.Patch.ToJsonString(new JsonSerializerOptions { WriteIndented = true }));
	}

	private static List<Heard> Operators(Target target, VoiceFitOptions options, TextWriter log)
	{
		var palette = new Palette();
		var judge = new Judge(target, options.SnesStage);
		var best = double.PositiveInfinity;
		for (var k = 0; k < Math.Max(1, options.Searches); k++)
			best = Math.Min(best, SearchOnce(target, options, judge, palette, options.Seed + 1000 * k, log).Cost);

		// The finalists: the front (error against operator count), then the palette's best cells not already in it
		var front = palette.Front();
		var finalists = front.Select(s => (Label: $"front-{s.Genome.Ops.Length}op{(s.Genome.Filter is null ? "" : "-filter")}", Scored: s)).ToList();
		// Cells differ already (operators, brightness, hollowness): the best ten within about 4 dB of the best
		var others = palette.Cells.Where(s => !front.Contains(s) && s.Cost < best + 0.6).Take(10);
		finalists.AddRange(others.Select((s, i) => ($"palette-{i + 1}", s)));
		return [.. finalists.AsParallel().Select(f => Listen.Hear(f.Label, f.Scored, target, options.SnesStage))];
	}

	private static Candidate SearchOnce(Target target, VoiceFitOptions options, Judge judge, Palette palette, int seed, TextWriter log)
	{
		var (prior, open) = (options.Prior, options.Open);
		// The start: the YM2612's algorithms with ratios drawn from the prior (or 1s and small multiples), and the prior's voices
		// A target of more than one pitch: the patch may follow the keyboard, its levels searched at the middle note
		double? pivot = target.Notes.Select(n => Math.Round(n.Midi)).Distinct().Count() > 1 ? target.Notes[target.Notes.Length / 2].Midi : null;
		Candidate Start(Genome g, double[]? unit = null)
		{
			// The SNES stage has no moments to judge an envelope by
			g = g with { Pivot = pivot, Dynamic = target.Dynamic, Time = options.SnesStage ? null : target.Timing };
			return new(g, unit is null ? g.Middle() : g.Extend(unit), double.PositiveInfinity);
		}
		var rng = new Random(seed);
		var start = new List<Candidate>();
		// With the structure open, half start wired at random, so what's found needn't be near a chip's voice
		for (var k = 0; open && k < 24; k++)
			start.Add(Start(Genome.Random(rng)));
		for (var alg = 0; alg < 8; alg++)
			for (var k = 0; k < (open ? 3 : 6); k++)
			{
				var g = Genome.Algorithm(alg, [.. Enumerable.Range(0, 4).Select(i =>
					prior?.SampleRatio(rng, Genome.Algorithm(alg, [1, 1, 1, 1]).Ops[i].Heard) ?? (k == 0 ? 1 : Genome.Ratios[rng.Next(1, 6)]))]);
				if (open)
					g = g with { StructureLocked = false };
				start.Add(Start(g));
			}
		if (prior is not null)
			foreach (var (name, genome, unit) in prior.Voices)
				if (open || genome.Ops.Length == 4)
					start.Add(Start(genome with { StructureLocked = !open, Name = name }, unit));
		start = [.. start.GroupBy(c => c.Genome.Key).Select(g => g.First())];
		log.WriteLine($"{start.Count} genomes to start from, {(open ? "structure open" : "the YM2612's structures")}{(prior is null ? "" : ", with the prior")}");

		return new Search(judge, prior, seed, open, log) { Palette = palette }.Run(start, options.Rounds);
	}
}
