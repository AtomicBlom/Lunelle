using System.Globalization;
using System.Numerics;
using System.Text.Json.Nodes;

namespace Analysis.Fit;

/// <summary>
/// A sampled voice as one Lunelle harmonic wave: no search, since a sustained sample's tone is its harmonics. The levels
/// come from the sample's loop (exactly what a sampler holds, phases too) or from the notes as they were played (the
/// sampler's interpolation included, so nearer what was heard); the front keeps the first so many harmonics, to show
/// how few the voice needs.
/// </summary>
public static class HarmonicFit
{
	public const int MaxHarmonics = 64;

	private static readonly int[] Ladder = [1, 2, 3, 4, 6, 8, 12, 16, 24, 32, 48, 64];

	/// <summary>The loop's harmonics, levels (the loudest 1) and phases (in cycles), when the loop holds a whole number of
	/// periods; with the share of the loop's power they hold (less than 1 where the periods within it differ).</summary>
	public static (double[] Levels, double[] Phases, double Share)? FromLoop(LoopWave wave)
	{
		var (loop, period) = wave;
		var length = loop.Length;
		var periods = (int)Math.Round(length / period);
		if (periods < 1 || Math.Abs(length / period - periods) > 0.05)
			return null;
		var count = Math.Min(MaxHarmonics, (length / 2 - 1) / periods);
		var mean = 0.0;
		foreach (var v in loop)
			mean += v;
		mean /= length;
		double total = 0;
		foreach (var v in loop)
			total += (v - mean) * (v - mean);
		var levels = new double[count];
		var phases = new double[count];
		double held = 0;
		for (var k = 1; k <= count; k++)
		{
			var x = Complex.Zero;
			for (var i = 0; i < length; i++)
				x += (loop[i] - mean) * Complex.FromPolarCoordinates(1, -2 * Math.PI * periods * k * i / length);
			levels[k - 1] = 2 * x.Magnitude / length;
			// a·sin(2π(kt + φ)) has its bin at angle 2πφ − π/2
			var phase = (x.Phase + Math.PI / 2) / (2 * Math.PI);
			phases[k - 1] = phase - Math.Floor(phase);
			held += levels[k - 1] * levels[k - 1] / 2 * length;
		}
		var top = levels.Max();
		if (!(top > 0))
			return null;
		return ([.. levels.Select(l => l / top)], phases, total > 0 ? held / total : 0);
	}

	/// <summary>Each harmonic's level as the notes have it: its power against the note's, in dB, averaged over the notes
	/// that reach it; the loudest 1. With the SNES stage, each is what the chip was given
	/// to leave that: raised by what its interpolation takes, and none past half the sample's rate.</summary>
	public static double[] FromNotes(Target target, bool snesStage = false)
	{
		var count = Math.Min(MaxHarmonics, target.Notes.Max(n => n.Tone.Power.Length - 1));
		var db = new double[count];
		for (var k = 1; k <= count; k++)
		{
			double Cycles(TargetNote n) => k * n.Tone.F0 / n.SampleRate!.Value;
			var at = target.Notes.Where(n => k < n.Tone.Power.Length && n.Tone.Power.Skip(1).Sum() > 0 && (!snesStage || Cycles(n) < 0.5))
				.Select(n => 10 * Math.Log10(n.Tone.Power[k] / n.Tone.Power.Skip(1).Sum() + 1e-12) - (snesStage ? 20 * Math.Log10(SnesStage.Gain(Cycles(n))) : 0)).ToList();
			if (at.Count == 0)
			{
				db[k - 1] = -120;
				continue;
			}
			db[k - 1] = at.Average();
		}
		var top = db.Max();
		return [.. db.Select(d => Math.Pow(10, (d - top) / 20))];
	}

	/// <summary>The first <paramref name="count"/> of the harmonics, levels rounded to what matters (below −80 dB is 0).</summary>
	public static JsonObject Patch(double[] levels, double[]? phases, int count, Target target, string about)
	{
		var n = Math.Min(count, levels.Length);
		while (n > 1 && levels[n - 1] < 1e-4)
			n--;
		var op = new JsonObject
		{
			["name"] = "wave",
			["kind"] = "harmonics",
			["envelope"] = target.HeardEnvelope,
			["harmonics"] = new JsonArray([.. levels.Take(n).Select(l => (JsonNode)Math.Round(l < 1e-4 ? 0 : l, 5))]),
		};
		if (Dynamics.Follow(target) is > 0 and var follow)
			op["velocity"] = follow;
		if (phases is not null)
			op["harmonicPhases"] = new JsonArray([.. phases.Take(n).Select(p => (JsonNode)Math.Round(p, 4))]);
		return target.Motion.Onto(new JsonObject
		{
			["format"] = "lunelle-patch/2",
			["about"] = about,
			["operators"] = new JsonArray(op),
			["out"] = new JsonArray(new JsonObject { ["op"] = "wave" }),
		});
	}

	/// <summary>The candidates, heard through Lunelle: the loop's wave and the notes' at full length, then the notes' cut
	/// to each step of the ladder.</summary>
	public static List<Heard> Run(Target target, TextWriter log, bool snesStage = false)
	{
		var candidates = new List<(string Label, JsonObject Patch, string Structure)>();
		var notes = FromNotes(target, snesStage);
		if (target.Loop is { } wave && FromLoop(wave) is { } loop)
		{
			log.WriteLine(string.Create(CultureInfo.InvariantCulture,
				$"loop: {wave.Samples.Length} samples, {loop.Levels.Length} harmonics hold {loop.Share:P1} of its power"));
			candidates.Add(($"loop-{loop.Levels.Length}", Patch(loop.Levels, loop.Phases, loop.Levels.Length, target, $"{target.About}: the loop's {loop.Levels.Length} harmonics, phases kept"),
				$"loop's harmonics ×{loop.Levels.Length}, phased"));
			candidates.Add(($"loop-{loop.Levels.Length}-zero", Patch(loop.Levels, null, loop.Levels.Length, target, $"{target.About}: the loop's {loop.Levels.Length} harmonics, all at phase 0"),
				$"loop's harmonics ×{loop.Levels.Length}"));
		}
		else
			log.WriteLine("loop: none of whole periods, so the notes' harmonics only");
		foreach (var count in Ladder.Where(c => c < notes.Length).Append(notes.Length))
			candidates.Add(($"notes-{count}", Patch(notes, null, count, target, $"{target.About}: the notes' first {count} harmonics"), $"notes' harmonics ×{count}"));
		return [.. candidates.AsParallel().Select(c => Listen.Hear(c.Label, Listen.Levelled(c.Patch, target), c.Structure, double.NaN, 1, target, snesStage)).OrderBy(h => h.FullCost)];
	}
}
