using System.Text.Json.Nodes;
using static Analysis.Dsp;

namespace Analysis;

/// <summary>
/// A console drum sample to score against: its bytes and the rate the game plays them at (refs.json), upsampled
/// band-limited (<see cref="Clean"/>) and held as the DAC plays them (<see cref="Console"/>).
/// </summary>
public sealed class Reference
{
	public Reference(string refsDir, string piece)
	{
		var meta = JsonNode.Parse(File.ReadAllText(Path.Combine(refsDir, "refs.json")))?[piece]
			?? throw new ArgumentException($"{piece} isn't in {refsDir}/refs.json");
		Piece = piece;
		Rate = meta["rate"]!.GetValue<double>();
		var bytes = File.ReadAllBytes(Path.Combine(refsDir, piece + ".u8"));
		Raw = bytes.Select(b => (b - 128) / 128.0).ToArray();
		Clean = Resample(Raw, Rate, Fs);
		Console = Hold(Raw, Rate);
	}

	/// <summary>Any recording of a hit, at its own rate: <paramref name="piece"/> says what it is ("kick", "tom", "snare").</summary>
	public Reference(string piece, double[] samples, double rate)
	{
		Piece = piece;
		Rate = rate;
		Raw = samples;
		Clean = Resample(Raw, Rate, Fs);
		Console = Hold(Raw, Rate);
	}

	public string Piece { get; }
	public double Rate { get; }
	public double[] Raw { get; }
	public double[] Clean { get; }
	public double[] Console { get; }

	/// <summary>A kick or a tom: a drum with a pitch to follow.</summary>
	public bool Pitched => Piece.Contains("kick") || Piece.Contains("tom");

	/// <summary>The seconds to render a candidate for: the reference and a little more.</summary>
	public double Seconds => Raw.Length / Rate + 0.1;
}

/// <summary>
/// How close a synthesised drum hit is to the console's, clean and after the console's degrade. Both are judged over
/// the reference's length only: the console's samples end hard, so the candidate is cut where the reference ends.
/// The candidate is aligned to the reference's onset and matched in level.
/// <list type="bullet">
/// <item>spectral: multi-resolution log spectra (2.7, 11 and 43 ms windows, mel bands), mean dB apart</item>
/// <item>bands: 16 bands' envelopes every 2 ms, mean dB apart where the reference sounds; attack: their first 20 ms</item>
/// <item>wave: the body's waveform below 1 kHz over 50 ms, the error's energy over the reference's (0 same, ~2 unrelated)</item>
/// <item>early: our level against the reference's over the first 2, 5, 10 and 20 ms (dB)</item>
/// <item>pitch: the low partial over time (kicks and toms), mean semitones apart</item>
/// </list>
/// </summary>
public static class DrumScore
{
	/// <summary>As the console plays a sample: band-limited to its rate, 8-bit, each value held.</summary>
	public static double[] Degrade(double[] x, double rate)
	{
		var y = Resample(x, Fs, rate);
		for (var i = 0; i < y.Length; i++)
			y[i] = Math.Clamp(Math.Round(y[i] * 128), -128, 127) / 128;
		return Hold(y, rate);
	}

	/// <summary>Where a hit starts: the first sample over a tenth of its peak.</summary>
	public static int Onset(ReadOnlySpan<double> x)
	{
		var peak = 0.0;
		foreach (var v in x)
			peak = Math.Max(peak, Math.Abs(v));
		for (var i = 0; i < x.Length; i++)
			if (Math.Abs(x[i]) > 0.1 * peak)
				return i;
		return 0;
	}

	/// <summary>The candidate from its onset, nudged to the reference's by cross-correlation within 3 ms, cut to its length.</summary>
	public static double[] Align(double[] reference, double[] cand)
	{
		int r0 = Onset(reference), c0 = Onset(cand);
		var w = (int)(0.03 * Fs);
		var a = reference.AsSpan(r0, Math.Min(w, reference.Length - r0));
		double best = -1;
		var lag = 0;
		var reach = (int)(0.003 * Fs);
		for (var d = -reach; d <= reach; d++)
		{
			var s = c0 + d;
			if (s < 0 || s + w > cand.Length)
				continue;
			var b = cand.AsSpan(s, a.Length);
			double dot = 0, na = 0, nb = 0;
			for (var i = 0; i < a.Length; i++)
			{
				dot += a[i] * b[i];
				na += a[i] * a[i];
				nb += b[i] * b[i];
			}
			var c = dot / (Math.Sqrt(na) * Math.Sqrt(nb) + 1e-12);
			if (c > best)
			{
				best = c;
				lag = d;
			}
		}
		var start = c0 + lag - r0;
		var output = new double[reference.Length];
		var from = Math.Max(0, start);
		var to = Math.Max(0, -start);
		var count = Math.Min(Math.Max(0, cand.Length - from), reference.Length - to);
		if (count > 0)
			cand.AsSpan(from, count).CopyTo(output.AsSpan(to));
		return output;
	}

	/// <summary>Triangular mel filters, [band][bin], from lo to hi Hz over an n-point FFT's bins.</summary>
	public static double[][] MelBank(int nFft, int bands, double lo, double hi)
	{
		static double Mel(double f) => 2595 * Math.Log10(1 + f / 700);
		static double Inv(double m) => 700 * (Math.Pow(10, m / 2595) - 1);
		var edges = new double[bands + 2];
		for (var i = 0; i < edges.Length; i++)
			edges[i] = Inv(Mel(lo) + (Mel(hi) - Mel(lo)) * i / (bands + 1));
		var bins = nFft / 2 + 1;
		var bank = new double[bands][];
		for (var b = 0; b < bands; b++)
		{
			bank[b] = new double[bins];
			double a = edges[b], c = edges[b + 1], e = edges[b + 2];
			var sum = 0.0;
			for (var k = 0; k < bins; k++)
			{
				var f = (double)k * Fs / nFft;
				sum += bank[b][k] = Math.Max(0, Math.Min((f - a) / (c - a), (e - f) / (e - c)));
			}
			if (sum == 0)
			{
				var nearest = 0;
				for (var k = 1; k < bins; k++)
					if (Math.Abs((double)k * Fs / nFft - c) < Math.Abs((double)nearest * Fs / nFft - c))
						nearest = k;
				bank[b][nearest] = 1;
			}
		}
		return bank;
	}

	// [band][frame] = bank @ power
	private static double[][] Apply(double[][] bank, double[][] power)
	{
		var frames = power[0].Length;
		var o = new double[bank.Length][];
		for (var b = 0; b < bank.Length; b++)
		{
			o[b] = new double[frames];
			for (var k = 0; k < bank[b].Length; k++)
			{
				var wgt = bank[b][k];
				if (wgt == 0)
					continue;
				var row = power[k];
				for (var f = 0; f < frames; f++)
					o[b][f] += wgt * row[f];
			}
		}
		return o;
	}

	private static double Db(double x, double floor) => 10 * Math.Log10(Math.Max(x, floor));

	private static double Max(double[][] m) => m.Max(r => r.Max());

	private static double[][] DbOf(double[][] m, double floor) => m.Select(r => r.Select(v => Db(v, floor)).ToArray()).ToArray();

	/// <summary>Multi-resolution log mel spectra, mean dB apart where the reference sounds; and each window's.</summary>
	public static (double Mean, double[] Each) Spectral(double[] reference, double[] cand, double hi)
	{
		var each = new List<double>();
		foreach (var n in new[] { 128, 512, 2048 })
		{
			var bank = MelBank(n, n > 128 ? 48 : 24, 40, hi);
			var r = Apply(bank, StftPower(reference, n, n - n * 3 / 4));
			var c = Apply(bank, StftPower(cand, n, n - n * 3 / 4));
			var top = Max(r);
			var floor = top * 1e-6;
			var gate = Db(top, 1e-30) - 50;
			double sum = 0;
			var count = 0;
			for (var b = 0; b < r.Length; b++)
				for (var f = 0; f < r[b].Length; f++)
				{
					var rd = Db(r[b][f], floor);
					if (rd > gate)
					{
						sum += Math.Abs(rd - Db(c[b][f], floor));
						count++;
					}
				}
			each.Add(sum / count);
		}
		return (each.Average(), each.ToArray());
	}

	/// <summary>16 bands (mel-spaced, 40 Hz to hi), their power every 2 ms, from a 5.3 ms window.</summary>
	public static double[][] BandEnv(double[] x, double hi) => Apply(MelBank(256, 16, 40, hi), StftPower(x, 256, Fs * 2 / 1000));

	/// <summary>The bands' envelopes mean dB apart where the reference sounds, and over the first 20 ms; with the pictures.</summary>
	public static (double Bands, double Attack, double[][] Rd, double[][] Cd) Bands(double[] reference, double[] cand, double hi)
	{
		var r = BandEnv(reference, hi);
		var c = BandEnv(cand, hi);
		var top = Max(r);
		var floor = top * 1e-5;
		var rd = DbOf(r, floor);
		var cd = DbOf(c, floor);
		double sum = 0, early = 0;
		int count = 0, earlyCount = 0;
		// Where the reference sounds: over the floor itself (in power, not dB). The floor is the gate, so silence, held
		// at the floor, sat exactly on a dB gate and was in or out by the last bit of a log
		for (var b = 0; b < rd.Length; b++)
			for (var f = 0; f < rd[b].Length; f++)
				if (r[b][f] > floor)
				{
					var e = Math.Abs(cd[b][f] - rd[b][f]);
					sum += e;
					count++;
					if (f < 10)
					{
						early += e;
						earlyCount++;
					}
				}
		return (sum / count, earlyCount > 0 ? early / earlyCount : double.NaN, rd, cd);
	}

	/// <summary>
	/// The low partial's frequency every ms, cycle by cycle: the hit low-passed (zero phase) above its fundamental, each
	/// upward zero crossing timed between samples, a cycle's frequency the inverse of its period. NaN where the low
	/// partial is under 1% of its peak or no cycle spans the ms.
	/// </summary>
	public static double[] PitchTrack(double[] x, double? cutoff = null)
	{
		if (cutoff is null)
		{
			// Above the strongest low partial at the start, so the first cycles, the fastest, pass
			var n = Math.Min(x.Length, (int)(0.03 * Fs));
			var win = new double[n];
			for (var i = 0; i < n; i++)
				win[i] = x[i] * (0.5 - 0.5 * Math.Cos(2 * Math.PI * i / (n - 1)));
			const int size = 1 << 15;
			var m = RfftPower(win, size);
			int bestK = -1;
			for (var k = 0; k < m.Length; k++)
			{
				var f = (double)k * Fs / size;
				if (f > 40 && f < 600 && (bestK < 0 || m[k] > m[bestK]))
					bestK = k;
			}
			cutoff = Math.Min(1.8 * bestK * Fs / size, 900);
		}
		var y = SosFiltFilt(ButterLowPass(4, cutoff.Value), x);
		var cross = new List<double>();
		for (var i = 0; i + 1 < y.Length; i++)
			if (y[i] < 0 && y[i + 1] >= 0)
				cross.Add(i + y[i] / (y[i] - y[i + 1]));
		var track = new double[(int)(x.Length / (double)Fs * 1000)];
		Array.Fill(track, double.NaN);
		if (cross.Count < 2)
			return track;
		var peak = y.Max(Math.Abs);
		var mids = new double[cross.Count - 1];
		var freqs = new double[cross.Count - 1];
		for (var i = 0; i < mids.Length; i++)
		{
			double a = cross[i], b = cross[i + 1];
			mids[i] = (a + b) / 2;
			freqs[i] = Fs / (b - a);
			var loud = 0.0;
			for (var j = (int)a; j <= Math.Min((int)b, y.Length - 1); j++)
				loud = Math.Max(loud, Math.Abs(y[j]));
			if (loud < 0.01 * peak)
				freqs[i] = double.NaN;
		}
		for (var ms = 0; ms < track.Length; ms++)
		{
			var t = ms * (double)Fs / 1000;
			if (t < mids[0] || t > mids[^1])
				continue;
			track[ms] = Interp(t, mids, freqs);
		}
		return track;
	}

	// np.interp within the range
	private static double Interp(double t, double[] xs, double[] ys)
	{
		var j = Array.BinarySearch(xs, t);
		if (j >= 0)
			return ys[j];
		j = ~j - 1;
		if (j >= xs.Length - 1)
			return ys[^1];
		var slope = (ys[j + 1] - ys[j]) / (xs[j + 1] - xs[j]);
		return slope * (t - xs[j]) + ys[j];
	}

	/// <summary>
	/// How far the body's waveform is from the reference's over its first ms: both low-passed (zero phase) below
	/// cutoff, so the tone is left and most noise isn't, and the error's energy over the reference's. 0 is the same
	/// wave, about 2 an unrelated one of the same level, 1 silence. It sees a cycle's shape and when it falls.
	/// </summary>
	public static double BodyWave(double[] reference, double[] cand, double cutoff = 1000, double ms = 50)
	{
		var lp = ButterLowPass(4, cutoff);
		var r = SosFiltFilt(lp, reference);
		var c = SosFiltFilt(lp, cand);
		var s0 = Onset(reference);
		var s1 = Math.Min(r.Length, s0 + (int)(ms * Fs / 1000));
		double err = 0, energy = 0;
		for (var i = s0; i < s1; i++)
		{
			err += (c[i] - r[i]) * (c[i] - r[i]);
			energy += r[i] * r[i];
		}
		return err / Math.Max(energy, 1e-20);
	}

	/// <summary>The stretches after the onset that <see cref="EarlyLevel"/> measures, in ms.</summary>
	public static readonly (int From, int To)[] Early = [(0, 2), (2, 5), (5, 10), (10, 20)];

	/// <summary>Our level against the reference's (dB, RMS) in each of <see cref="Early"/>: a hit that slams in where it should swell.</summary>
	public static double[] EarlyLevel(double[] reference, double[] cand)
	{
		var r0 = Onset(reference);
		double Rms(double[] x, int a, int b)
		{
			int from = r0 + a * Fs / 1000, to = Math.Min(x.Length, r0 + b * Fs / 1000);
			var sum = 0.0;
			for (var i = from; i < to; i++)
				sum += x[i] * x[i];
			return Math.Sqrt(sum / Math.Max(1, to - from) + 1e-12);
		}
		return Early.Select(e => 20 * Math.Log10(Rms(cand, e.From, e.To) / Rms(reference, e.From, e.To))).ToArray();
	}

	/// <summary>Mean semitones apart where both tracks have a pitch; null if they never do together.</summary>
	public static double? PitchOff(double[] refTrack, double[] candTrack)
	{
		double sum = 0;
		var count = 0;
		for (var i = 0; i < Math.Min(refTrack.Length, candTrack.Length); i++)
			if (!double.IsNaN(refTrack[i]) && !double.IsNaN(candTrack[i]))
			{
				sum += Math.Abs(12 * Math.Log2(candTrack[i] / refTrack[i]));
				count++;
			}
		return count > 0 ? sum / count : null;
	}

	/// <summary>One comparison's scores, and what its picture draws.</summary>
	public sealed record Result(double Spectral, double[] SpectralEach, double Bands, double Attack, double Wave, double[] EarlyDb,
		double? Pitch, double[]? PitchRef, double[]? PitchCand, double[][] Rd, double[][] Cd);

	/// <summary>The candidate (aligned, level-matched, cut) against the reference, below hi Hz.</summary>
	public static Result Score(double[] reference, double[] cand, double rate, bool pitched, double[]? refPitch = null)
	{
		var hi = Math.Min(rate / 2, Fs / 2.0) * 0.95;
		var (sp, each) = Spectral(reference, cand, hi);
		var (bd, at, rd, cd) = Bands(reference, cand, hi);
		double? pitch = null;
		double[]? pr = null, pc = null;
		if (pitched)
		{
			pr = refPitch ?? PitchTrack(reference);
			pc = PitchTrack(cand);
			pitch = PitchOff(pr, pc);
		}
		return new Result(sp, each, bd, at, BodyWave(reference, cand), EarlyLevel(reference, cand), pitch, pr, pc, rd, cd);
	}

	/// <summary>A candidate scored both ways, with what the page plays and draws.</summary>
	public sealed record Report(string Piece, string Candidate, double LevelOffDb, Result Clean, Result Console,
		double[] CleanRef, double[] CleanCand, double[] ConsoleCand);

	/// <summary>
	/// The candidate against the reference: aligned and level-matched to the clean reference, then degraded whole (so its
	/// ring past the cut is cut by the hold, as the console's would be) and aligned to the console reference.
	/// </summary>
	public static Report Compare(Reference reference, double[] cand, string name, double[]? refPitch = null)
	{
		var clean = Align(reference.Clean, cand);
		var gain = Math.Sqrt(MeanSquare(reference.Clean) / Math.Max(MeanSquare(clean), 1e-20));
		for (var i = 0; i < clean.Length; i++)
			clean[i] *= gain;
		var console = Align(reference.Console, Degrade(cand.Select(v => v * gain).ToArray(), reference.Rate));
		return new Report(reference.Piece, name, -20 * Math.Log10(gain),
			Score(reference.Clean, clean, reference.Rate, reference.Pitched, refPitch),
			Score(reference.Console, console, Fs, reference.Pitched),
			reference.Clean, clean, console);
	}

	public static double MeanSquare(double[] x) => x.Length == 0 ? 0 : x.Sum(v => v * v) / x.Length;

	// --- The report, as the Python scorer wrote it, and the picture's data for the page ------------------------------------

	public static JsonObject ToJson(Report r)
	{
		JsonObject Part(Result s)
		{
			var o = new JsonObject
			{
				["spectral"] = Math.Round(s.Spectral, 2),
				["spectral_by_window"] = Numbers(s.SpectralEach, 2),
				["bands"] = Math.Round(s.Bands, 2),
				["attack"] = Math.Round(s.Attack, 2),
				["wave"] = Math.Round(s.Wave, 3),
				["early_db"] = new JsonObject(Early.Select((e, i) =>
					KeyValuePair.Create<string, JsonNode?>($"{e.From}-{e.To}ms", Math.Round(s.EarlyDb[i], 1)))),
			};
			if (s.PitchRef is not null && s.PitchCand is not null)
			{
				o["pitch"] = s.Pitch is { } p ? Math.Round(p, 2) : null;
				o["pitch_ref"] = At(s.PitchRef);
				o["pitch_cand"] = At(s.PitchCand);
			}
			return o;
		}
		static JsonObject At(double[] track) => new(new[] { 2, 5, 10, 20, 40, 80 }
			.Where(t => t < track.Length && !double.IsNaN(track[t]))
			.Select(t => KeyValuePair.Create<string, JsonNode?>($"{t}ms", Math.Round(track[t], 1))));
		return new JsonObject
		{
			["piece"] = r.Piece,
			["candidate"] = r.Candidate,
			["level_off_db"] = Math.Round(r.LevelOffDb, 1),
			["clean"] = Part(r.Clean),
			["console"] = Part(r.Console),
			["picture"] = Picture(r),
		};
	}

	// What the page draws: the bands (dB, both ways), the pitch tracks, the first 50 ms clean
	private static JsonObject Picture(Report r)
	{
		var n = Math.Min(r.CleanRef.Length, 50 * Fs / 1000);
		return new JsonObject
		{
			["clean"] = new JsonObject { ["ref"] = Matrix(r.Clean.Rd), ["cand"] = Matrix(r.Clean.Cd) },
			["console"] = new JsonObject { ["ref"] = Matrix(r.Console.Rd), ["cand"] = Matrix(r.Console.Cd) },
			["pitch"] = r.Clean.PitchRef is null ? null : new JsonObject { ["ref"] = Numbers(r.Clean.PitchRef, 1), ["cand"] = Numbers(r.Clean.PitchCand!, 1) },
			// Every other sample, 24 kHz: enough to draw
			["wave"] = new JsonObject
			{
				["ref"] = Numbers(r.CleanRef.Take(n).Where((_, i) => i % 2 == 0).ToArray(), 3),
				["cand"] = Numbers(r.CleanCand.Take(n).Where((_, i) => i % 2 == 0).ToArray(), 3),
			},
		};
	}

	private static JsonArray Matrix(double[][] m) => new(m.Select(row => (JsonNode?)Numbers(row, 1)).ToArray());

	/// <summary>Rounded, NaN as null.</summary>
	public static JsonArray Numbers(double[] xs, int digits) =>
		new(xs.Select(v => double.IsNaN(v) || double.IsInfinity(v) ? null : (JsonNode?)Math.Round(v, digits)).ToArray());
}
