namespace Analysis.Fit;

/// <summary>
/// What a SNES does to a sample as it plays it: the sample's frames pass at the rate its note takes, and the chip draws
/// 32 kHz of output from them with a four-point Gaussian, which dulls the sample's top and leaves faint images of it
/// above. A patch heard through it is a patch sampled for the console and played there, so a fit can compare that with
/// what the console played, and the patch itself stays as bright as the sound the console was given.
/// </summary>
/// <remarks>
/// The kernel is shaped like the chip's table (0.64 of the centre frame and 0.18 of each neighbour at a whole frame), not
/// its 512 entries. BRR's compression noise and the echo aren't here.
/// </remarks>
public static class SnesStage
{
	/// <summary>The chip's output rate.</summary>
	public const int Rate = 32000;

	/// <summary>Weights of the four frames about a position (the oldest first), for each of 256 steps between the second and the third.</summary>
	public static double[,] Kernel { get; } = BuildKernel();

	private static double[,] BuildKernel()
	{
		var k = new double[256, 4];
		const double sigma2 = 0.4;
		for (var f = 0; f < 256; f++)
		{
			var frac = f / 256.0;
			double sum = 0;
			for (var t = 0; t < 4; t++)
			{
				var d = t - 1 - frac;
				sum += k[f, t] = Math.Exp(-d * d / (2 * sigma2));
			}
			for (var t = 0; t < 4; t++)
				k[f, t] /= sum;
		}
		return k;
	}

	/// <summary>How much of a frequency the interpolation leaves, <paramref name="cycles"/> being its cycles per frame of the sample.</summary>
	public static double Gain(double cycles)
	{
		double re = 0, im = 0;
		for (var f = 0; f < 256; f++)
			for (var t = 0; t < 4; t++)
			{
				var (sin, cos) = Math.SinCos(2 * Math.PI * cycles * (t - 1 - f / 256.0));
				re += Kernel[f, t] * cos;
				im += Kernel[f, t] * sin;
			}
		return Math.Sqrt(re * re + im * im) / 256;
	}

	/// <summary>A sample as the chip plays it: its frames (<paramref name="at"/>) passing at <paramref name="sampleRate"/>, as 32 kHz output.</summary>
	public static double[] Play(Func<long, double> at, double sampleRate, int length)
	{
		var y = new double[length];
		for (var n = 0; n < length; n++)
		{
			var pos = n * sampleRate / Rate;
			var i = (long)pos;
			var f = (int)((pos - i) * 256);
			y[n] = at(i - 1) * Kernel[f, 0] + at(i) * Kernel[f, 1] + at(i + 1) * Kernel[f, 2] + at(i + 2) * Kernel[f, 3];
		}
		return y;
	}

	/// <summary>Audio sampled at <paramref name="sampleRate"/> (what's above half of that is lost), then played by the chip.</summary>
	public static double[] Through(double[] audio, int rate, double sampleRate)
	{
		var sampled = Sample(audio, rate, sampleRate);
		return Play(i => i >= 0 && i < sampled.Length ? sampled[i] : 0, sampleRate, (int)((long)audio.Length * Rate / rate));
	}

	// Band-limited to any rate: a windowed sinc of 64 zero crossings either side
	private static double[] Sample(double[] x, int rate, double sampleRate)
	{
		var cutoff = Math.Min(1, sampleRate / rate);
		var reach = 64 / cutoff;
		var y = new double[(int)(x.Length * sampleRate / rate)];
		Parallel.For(0, y.Length, n =>
		{
			var centre = n * (rate / sampleRate);
			double sum = 0;
			for (var i = Math.Max(0, (int)Math.Ceiling(centre - reach)); i <= Math.Min(x.Length - 1, (int)(centre + reach)); i++)
			{
				var d = i - centre;
				var a = Math.PI * d * cutoff;
				sum += x[i] * (Math.Abs(a) < 1e-9 ? 1 : Math.Sin(a) / a) * (0.5 + 0.5 * Math.Cos(Math.PI * d / reach));
			}
			y[n] = sum * cutoff;
		});
		return y;
	}
}

/// <summary>
/// The stage for one note, on its harmonics: the same as <see cref="SnesStage.Through"/> on its audio, but a sum per
/// harmonic, so the search can afford it.
/// </summary>
public sealed class StagedNote(TargetNote note)
{
	private readonly double _sampleRate = note.SampleRate
		?? throw new ArgumentException("the SNES stage needs the rate the note's sample plays at");

	// Where each harmonic goes: itself, and its images about multiples of the sample's rate; by the tone's step (1 or 2)
	private readonly (int From, int To, double Power)[]?[] _paths = new (int, int, double)[]?[3];

	/// <summary>How many harmonics a clean tone needs here: what the target counts, and any above that the stage folds back into them.</summary>
	public int Needed { get; } = Math.Max(note.Tone.Power.Length - 1, (int)(note.SampleRate!.Value / 2 / note.Tone.F0));

	/// <summary>
	/// How many times lower a patch is rendered, for the stage to play it back up: 1, unless the sample's frames pass faster than
	/// Lunelle's, when a patch rendered at its note would lack the harmonics the chip folds back.
	/// </summary>
	public int Slower { get; } = Math.Max(1, (int)Math.Ceiling(note.SampleRate!.Value / FastPath.Rate));

	/// <summary>The target's bands and centre, as <see cref="Heard"/> leaves them.</summary>
	public double[] Bands => _bands ??= Ear.BandLevels(Heard(note.Tone));

	public double Centre => Ear.Centre(Heard(note.Tone));

	private double[]? _bands;

	/// <summary>
	/// A tone the stage has played, without what's at half the sample's rate exactly (a loop of an even length can hold it): a
	/// sampled tone's level there hangs on its phase, so it says nothing of the patch.
	/// </summary>
	public Harmonics Heard(Harmonics played)
	{
		var power = played.Power.ToArray();
		for (var half = _sampleRate / 2; half < 2 * _sampleRate; half += _sampleRate)
		{
			var k = Math.Abs(half - SnesStage.Rate * Math.Round(half / SnesStage.Rate)) / played.F0;
			var at = (int)Math.Round(k);
			if (Math.Abs(k - at) < 0.02 && at > 0 && at < power.Length)
				power[at] = 0;
		}
		return played with { Power = power };
	}

	/// <summary>A clean tone as the chip plays it. The result has the harmonics the target counts.</summary>
	public Harmonics Through(Harmonics clean)
	{
		var paths = _paths[clean.Step] ??= Paths(clean.F0, Needed * clean.Step, Counted(clean));
		var power = new double[Counted(clean) + 1];
		foreach (var (from, to, gain) in paths)
			if (from < clean.Power.Length)
				power[to] += clean.Power[from] * gain;
		return Heard(clean with { Power = power });
	}

	private int Counted(Harmonics tone) => (note.Tone.Power.Length - 1) * tone.Step;

	private (int, int, double)[] Paths(double f0, int harmonics, int count)
	{
		var paths = new List<(int, int, double)>();
		for (var k = 1; k <= harmonics && k * f0 < _sampleRate * 0.4999; k++)
			for (var image = -2; image <= 2; image++)
			{
				var hz = Math.Abs(k * f0 + image * _sampleRate);
				var gain = SnesStage.Gain(hz / _sampleRate);
				// Above half the chip's rate it folds back
				var heard = Math.Abs(hz - SnesStage.Rate * Math.Round(hz / SnesStage.Rate));
				var to = (int)Math.Round(heard / f0);
				if (to >= 1 && to <= count && gain > 1e-5)
					paths.Add((k, to, gain * gain));
			}
		return [.. paths];
	}

	/// <summary>
	/// What a clean tone's top costs. The stage loses everything over half the sample's rate, so nothing in the reference
	/// says what belongs there, but the patch is heard without the stage too: no band up there may be louder than the
	/// loudest of the last three the stage does pass. As a band error is, 6 dB is 1.
	/// </summary>
	public double Overshoot(Harmonics clean)
	{
		clean = clean with { Power = clean.Power[..Math.Min(clean.Power.Length, Counted(clean) + 1)] };
		var limit = (int)Ear.ErbRate(_sampleRate / 2);
		var top = Math.Min(Ear.Bands - 1, (int)Ear.ErbRate((clean.Power.Length - 1) * clean.F0));
		if (limit < 1 || limit >= top)
			return 0;
		var bands = Ear.BandLevels(clean);
		var ceiling = bands[Math.Max(0, limit - 3)..limit].Max();
		double sq = 0;
		for (var b = limit + 1; b <= top; b++)
			sq += Math.Pow(Math.Max(0, bands[b] - ceiling), 2);
		return Math.Sqrt(sq / (top - limit)) / 6;
	}
}
