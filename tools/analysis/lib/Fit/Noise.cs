using System.Numerics;

namespace Analysis.Fit;

/// <summary>
/// What sounds between a note's harmonics: breath and bow in a recording, and in a patch the hiss of an index so deep it
/// passes half the rate, or of a feedback that never settles. It isn't part of the tone, so it's measured apart from it.
/// </summary>
public static class Noise
{
	/// <summary>Quieter than this against the tone, it isn't counted.</summary>
	public const double Floor = -35;

	/// <summary>
	/// The power off the harmonics of <paramref name="f0"/> (and under the first) against the power on them, in dB. Each
	/// harmonic is allowed the width a vibrato of a few cents gives it. <paramref name="tune"/> finds the pitch first,
	/// for a recording that's a little off its note.
	/// </summary>
	public static double Between(ReadOnlySpan<double> x, int rate, double f0, int from, double maxHz = 15000, bool tune = false)
	{
		const int n = 16384;
		var len = Math.Min(n, x.Length - from);
		if (len < rate / 20)
			return Floor;
		var buf = new Complex[n];
		for (var i = 0; i < len; i++)
			buf[i] = x[from + i] * (0.5 - 0.5 * Math.Cos(2 * Math.PI * i / len));
		RenderCompare.Fft(buf);
		var power = new double[n / 2];
		for (var b = 0; b < power.Length; b++)
			power[b] = buf[b].Magnitude * buf[b].Magnitude;
		var binHz = (double)rate / n;
		// The window's own width either side of a line
		var line = 3.5 * rate / len;
		if (tune)
			f0 = Tuned(power, binHz, f0);
		double on = 0, off = 0;
		var top = Math.Min(power.Length - 1, (int)(Math.Min(maxHz, rate / 2.0) / binHz));
		for (var b = Math.Max(1, (int)(20 / binHz)); b <= top; b++)
		{
			var hz = b * binHz;
			var k = Math.Max(1, Math.Round(hz / f0));
			var width = Math.Clamp(0.01 * hz, line, Math.Max(line, 0.25 * f0));
			if (Math.Abs(hz - k * f0) <= width)
				on += power[b];
			else
				off += power[b];
		}
		return 10 * Math.Log10((off + 1e-30) / (on + 1e-30));
	}

	// The pitch within a third of a semitone that has the most power on its first harmonics
	private static double Tuned(double[] power, double binHz, double f0)
	{
		double best = f0, most = -1;
		for (var cents = -34; cents <= 34; cents += 2)
		{
			var hz = f0 * Math.Pow(2, cents / 1200.0);
			double sum = 0;
			for (var k = 1; k <= 12; k++)
			{
				var at = (int)Math.Round(k * hz / binHz);
				if (at + 1 < power.Length)
					sum += power[at - 1] + 2 * power[at] + power[at + 1];
			}
			if (sum > most)
				(best, most) = (hz, sum);
		}
		return best;
	}

	/// <summary>What a patch's noise costs: how far it's over the reference's (and over what counts at all), 6 dB being 1.</summary>
	public static double Charge(double patchDb, double referenceDb) => Math.Max(0, patchDb - Math.Max(referenceDb, Floor)) / 6;
}
