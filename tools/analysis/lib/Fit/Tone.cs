using System.Numerics;
using BinaryVibrance.Sirrow.Dsp;

namespace Analysis.Fit;

/// <summary>A steady tone as its harmonics: the power of each multiple of the fundamental, the first at index 1.</summary>
/// <remarks>A tone with an operator at half the note (×0.5) repeats every two of the note's periods: then <see cref="Step"/> is 2,
/// and the power is at half-harmonic steps, the note's harmonic k at index 2k, its subharmonics between.</remarks>
public sealed record Harmonics(double F0, double[] Power, int Step = 1)
{
	/// <summary>What the fast path expects between the harmonics, in dB against the tone (<see cref="Noise"/>): it computes one
	/// period, which has nothing between them.</summary>
	public double NoiseDb { get; init; } = double.NegativeInfinity;

	/// <summary>The harmonics a played note's steady part holds, measured from audio: each harmonic's power summed
	/// within half a harmonic of it, over a Hann window of whole periods' length or more.</summary>
	public static Harmonics FromAudio(ReadOnlySpan<double> x, int rate, double f0, int from, int maxHarmonic, double maxHz)
	{
		const int n = 16384;
		var buf = new Complex[n];
		var len = Math.Min(n, x.Length - from);
		for (var i = 0; i < len; i++)
			buf[i] = x[from + i] * (0.5 - 0.5 * Math.Cos(2 * Math.PI * i / len));
		RenderCompare.Fft(buf);
		var count = Math.Min(maxHarmonic, (int)(Math.Min(maxHz, rate / 2.0) / f0));
		var power = new double[count + 1];
		var binHz = (double)rate / n;
		for (var k = 1; k <= count; k++)
		{
			var lo = (int)Math.Ceiling((k - 0.5) * f0 / binHz);
			var hi = (int)Math.Floor((k + 0.5) * f0 / binHz);
			double p = 0;
			for (var b = Math.Max(1, lo); b <= Math.Min(n / 2 - 1, hi); b++)
				p += buf[b].Magnitude * buf[b].Magnitude;
			power[k] = p;
		}
		return new Harmonics(f0, power);
	}
}

/// <summary>
/// The one-period fast path: a genome's steady tone computed as Lunelle computes it (each sine's phase moved by
/// index × its modulators' outputs, feedback half the sum of its last two outputs, at Lunelle's rate) with every
/// envelope held, for a fundamental whose period is a whole number of samples, so one period's FFT is every harmonic.
/// A few periods first let feedback settle.
/// </summary>
public static class FastPath
{
	public const int Rate = 48000;

	/// <summary>The fundamental nearest <paramref name="hz"/> whose period is a whole number of samples at <see cref="Rate"/>.</summary>
	public static (double Hz, int Period) Snap(double hz)
	{
		var period = Math.Max(8, (int)Math.Round(Rate / hz));
		return ((double)Rate / period, period);
	}

	[ThreadStatic] private static double[]? _out;

	public static Harmonics Tone(Genome g, double[] levels, double[] feedback, int notePeriod, int maxHarmonic, double maxHz)
	{
		var ops = g.Ops.Length;
		const int warm = 3;
		var step = g.HasHalf ? 2 : 1;
		var period = notePeriod * step;
		var total = period * (warm + 1);
		if (_out is null || _out.Length < ops * total)
			_out = new double[Math.Max(ops * total, 4096)];
		var o = _out;
		var f0 = (double)Rate / period;
		maxHarmonic *= step;
		var heard = new double[period];
		var unsettled = new double[period];
		// The share of each operator's output that is noise: where its phase moves more than half a turn a sample, what comes
		// out is an alias, and a modulator hands its share on by how deep it bends
		var noise = new double[ops];
		double noisePower = 0, tonePower = 0;
		var mods = new List<int>[ops];
		for (var i = 0; i < ops; i++)
			mods[i] = [];
		foreach (var (from, to) in g.Edges)
			mods[to].Add(from);
		// Only feedback has to settle: an operator with none, under none that has, is the same in every period, so one is
		// made and the rest are it again
		var settles = new bool[ops];
		for (var i = 0; i < ops; i++)
		{
			settles[i] = g.Ops[i].Kind == OpKind.Sine && feedback[i] != 0;
			foreach (var from in mods[i])
				settles[i] |= settles[from];
		}
		for (var i = 0; i < ops; i++)
		{
			var made = settles[i] ? total : period;
			var dt = g.Ops[i].Ratio / notePeriod;
			var fb = feedback[i] * 0.5;
			var level = levels[i];
			double y1 = 0, y2 = 0, before = 0, past = 0;
			var baseAt = i * total;
			var mi = mods[i];
			if (g.Ops[i].Kind != OpKind.Sine)
			{
				// Lunelle's own band-limited waves
				for (var s = 0; s < made; s++)
				{
					var turn = dt * s - Math.Floor(dt * s);
					o[baseAt + s] = level * (g.Ops[i].Kind == OpKind.Saw ? PolyBlep.Saw((float)turn, (float)dt) : PolyBlep.Square((float)turn, (float)dt, (float)feedback[i]));
				}
			}
			else if (fb == 0)
			{
				// With no feedback no sample waits for the one before it, so they're made several at a time
				if (_phase is null || _phase.Length < made + 1)
					_phase = new double[Math.Max(made + 1, 1024)];
				var phase = _phase.AsSpan(0, made + 1);
				phase[0] = 0;
				for (var s = 0; s < made; s++)
					phase[s + 1] = 2 * Math.PI * (dt * s);
				foreach (var from in mi)
					AddScaled(phase[1..], o.AsSpan(from * total, made), Genome.Index);
				if (made > period)
					phase[0] = 0;
				past = Sines(phase, o.AsSpan(baseAt, made), level, made - period);
			}
			else for (var s = 0; s < made; s++)
			{
				double m = 0;
				for (var j = 0; j < mi.Count; j++)
					m += o[mi[j] * total + s];
				var phase = 2 * Math.PI * (dt * s) + Genome.Index * m + fb * (y1 + y2);
				if (s >= made - period)
					past += Math.Clamp((Math.Abs(phase - before) - 0.8 * Math.PI) / (0.4 * Math.PI), 0, 1);
				before = phase;
				var y = Math.Sin(phase) * level;
				y2 = y1;
				y1 = y;
				o[baseAt + s] = y;
			}
			for (var p = made; p < total; p += period)
				Array.Copy(o, baseAt, o, baseAt + p, period);
			noise[i] = past / period;
			for (var j = 0; j < mi.Count; j++)
				noise[i] += Genome.Index * Genome.Index * levels[mi[j]] * levels[mi[j]] / 2 * noise[mi[j]];
			noise[i] = Math.Min(1, noise[i]);
			if (g.Ops[i].Heard)
			{
				noisePower += noise[i] * level * level / 2;
				for (var s = 0; s < period; s++)
				{
					var at = baseAt + warm * period + s;
					heard[s] += o[at];
					unsettled[s] += o[at] - o[at - period];
				}
			}
		}
		// Feedback deep enough never repeats: the last period differs from the one before it
		for (var s = 0; s < period; s++)
		{
			tonePower += heard[s] * heard[s] / period;
			noisePower += unsettled[s] * unsettled[s] / 2 / period;
		}
		// The DFT of one period, only at the harmonics wanted: harmonic k is bin k, read from a cosine table of the period
		var count = Math.Min(maxHarmonic, Math.Min(period / 2 - 1, (int)(maxHz / f0)));
		var power = new double[Math.Max(count, 0) + 1];
		var (cos, sin) = Waves(period, count);
		for (var k = 1; k <= count; k++)
		{
			var re = Dot(heard, cos.AsSpan((k - 1) * period, period));
			var im = Dot(heard, sin.AsSpan((k - 1) * period, period));
			power[k] = re * re + im * im;
		}
		return new Harmonics(f0, power, step) { NoiseDb = 10 * Math.Log10((noisePower + 1e-30) / (Math.Max(tonePower - noisePower, 0.01 * tonePower) + 1e-30)) };
	}

	[ThreadStatic] private static double[]? _phase;

	// The sines of a run of phases (the first of them the one before the run), and how much of the run from a sample on
	// moves more than half a turn at a step, as Tone counts it
	private static double Sines(ReadOnlySpan<double> phase, Span<double> y, double level, int counted)
	{
		var n = y.Length;
		var wide = Vector<double>.Count;
		var s = 0;
		for (; s <= n - wide; s += wide)
			(Vector.Sin(new Vector<double>(phase[(s + 1)..])) * level).CopyTo(y[s..]);
		for (; s < n; s++)
			y[s] = Math.Sin(phase[s + 1]) * level;
		double past = 0;
		s = counted;
		var sum = Vector<double>.Zero;
		for (; s <= n - wide; s += wide)
		{
			var step = Vector.Abs(new Vector<double>(phase[(s + 1)..]) - new Vector<double>(phase[s..]));
			sum += Vector.Min(Vector.Max((step - new Vector<double>(0.8 * Math.PI)) / (0.4 * Math.PI), Vector<double>.Zero), Vector<double>.One);
		}
		past += Vector.Sum(sum);
		for (; s < n; s++)
			past += Math.Clamp((Math.Abs(phase[s + 1] - phase[s]) - 0.8 * Math.PI) / (0.4 * Math.PI), 0, 1);
		return past;
	}

	private static void AddScaled(Span<double> to, ReadOnlySpan<double> x, double by)
	{
		var s = 0;
		for (; s <= x.Length - Vector<double>.Count; s += Vector<double>.Count)
			(new Vector<double>(to[s..]) + new Vector<double>(x[s..]) * by).CopyTo(to[s..]);
		for (; s < x.Length; s++)
			to[s] += x[s] * by;
	}

	private static double Dot(ReadOnlySpan<double> a, ReadOnlySpan<double> b)
	{
		var sum = Vector<double>.Zero;
		var s = 0;
		for (; s <= a.Length - Vector<double>.Count; s += Vector<double>.Count)
			sum += new Vector<double>(a[s..]) * new Vector<double>(b[s..]);
		var all = Vector.Sum(sum);
		for (; s < a.Length; s++)
			all += a[s] * b[s];
		return all;
	}

	private static readonly System.Collections.Concurrent.ConcurrentDictionary<(int Period, int Count), (double[] Cos, double[] Sin)> Tables = new();

	// Every harmonic's cosine and sine over a period, one after another
	private static (double[] Cos, double[] Sin) Waves(int period, int count) => Tables.GetOrAdd((period, count), static key =>
	{
		var (cos, sin) = (new double[key.Period * Math.Max(0, key.Count)], new double[key.Period * Math.Max(0, key.Count)]);
		for (var k = 1; k <= key.Count; k++)
			for (var i = 0; i < key.Period; i++)
				(sin[(k - 1) * key.Period + i], cos[(k - 1) * key.Period + i]) = Math.SinCos(2 * Math.PI * ((long)k * i % key.Period) / key.Period);
		return (cos, sin);
	});
}

/// <summary>The ear's scales: ERB bands, levels in dB with masking, and the tone's centre.</summary>
public static class Ear
{
	/// <summary>The ERB-rate (Glasberg and Moore): how many ear-wide bands lie below a frequency.</summary>
	public static double ErbRate(double hz) => 21.4 * Math.Log10(1 + 0.00437 * hz);

	public const int Bands = 42;

	/// <summary>
	/// Power in each one-ERB band, in dB relative to the loudest, with what the ear can't hear raised to what it can:
	/// a band more than 25 dB under a neighbour, or 50 dB under the loudest, is heard at that floor, so errors there
	/// don't count.
	/// </summary>
	public static double[] BandLevels(Harmonics h)
	{
		var bands = new double[Bands];
		for (var k = 1; k < h.Power.Length; k++)
		{
			var b = (int)ErbRate(k * h.F0);
			if (b < Bands)
				bands[b] += h.Power[k];
		}
		var max = bands.Max();
		var db = bands.Select(p => 10 * Math.Log10(p / Math.Max(max, 1e-30) + 1e-12)).ToArray();
		var floored = new double[Bands];
		for (var b = 0; b < Bands; b++)
		{
			var neighbour = Math.Max(b > 0 ? db[b - 1] : -200, b < Bands - 1 ? db[b + 1] : -200);
			floored[b] = Math.Max(db[b], Math.Max(neighbour - 25, -50));
		}
		return floored;
	}

	/// <summary>The tone's centre on the ERB scale, its power weighting each harmonic: its brightness.</summary>
	public static double Centre(Harmonics h)
	{
		double sum = 0, weighted = 0;
		for (var k = 1; k < h.Power.Length; k++)
		{
			sum += h.Power[k];
			weighted += h.Power[k] * ErbRate(k * h.F0);
		}
		return sum > 0 ? weighted / sum : 0;
	}

	/// <summary>The share of the power in odd harmonics: hollow (clarinet, square) near 1, even-rich below 0.5.</summary>
	public static double OddShare(Harmonics h)
	{
		double odd = 0, all = 0;
		for (var k = h.Step; k < h.Power.Length; k += h.Step)
		{
			all += h.Power[k];
			if (k / h.Step % 2 == 1)
				odd += h.Power[k];
		}
		return all > 0 ? odd / all : 0;
	}
}
