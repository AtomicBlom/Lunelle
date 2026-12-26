using System.Globalization;
using System.Numerics;
using System.Text;

namespace Analysis;

/// <summary>Two renders of the same music lined up and compared: level and likeness over time, level by octave band.</summary>
public static class RenderCompare
{
	private static double Db(double power) => 10 * Math.Log10(power + 1e-12);

	public static string Compare(double[] a, double[] b, int rate)
	{
		var sb = new StringBuilder();
		// Coarse: 10 ms levels, cross-correlated over ±3 s
		var hop = rate / 100;
		double[] Env(double[] x) => Enumerable.Range(0, x.Length / hop).Select(i => { double s = 0; for (var k = 0; k < hop; k++) s += x[i * hop + k] * x[i * hop + k]; return Math.Sqrt(s / hop); }).ToArray();
		var ea = Env(a);
		var eb = Env(b);
		var span = Math.Min(Math.Min(ea.Length, eb.Length) - 300, 3000);
		int best = 0;
		var bestScore = double.MinValue;
		for (var lag = -300; lag <= 300; lag++)
		{
			double s = 0;
			for (var i = 300; i < span; i++)
				s += ea[i] * eb[i + lag];
			if (s > bestScore)
			{
				bestScore = s;
				best = lag;
			}
		}
		// Fine: the waveforms, within a hop of the coarse lag
		var coarse = best * hop;
		var fineBest = coarse;
		bestScore = double.MinValue;
		var from = rate * 5;
		var len = rate * 10;
		for (var lag = coarse - hop; lag <= coarse + hop; lag++)
		{
			if (from + lag < 0 || from + lag + len > b.Length || from + len > a.Length)
				continue;
			double s = 0;
			for (var i = 0; i < len; i++)
				s += a[from + i] * b[from + lag + i];
			if (s > bestScore)
			{
				bestScore = s;
				fineBest = lag;
			}
		}
		var lagSamples = fineBest;
		sb.AppendLine(CultureInfo.InvariantCulture, $"reference lags ours by {lagSamples} samples ({1000.0 * lagSamples / rate:0.0} ms)");
		sb.Append("coarse lag by 10 s (ms):");
		for (var w = 1; (w + 1) * 1000 + 300 < Math.Min(ea.Length, eb.Length); w++)
		{
			int wb = 0;
			var ws = double.MinValue;
			for (var lag = -300; lag <= 300; lag++)
			{
				double s = 0;
				for (var i = w * 1000; i < (w + 1) * 1000; i++)
					s += ea[i] * eb[i + lag];
				if (s > ws)
				{
					ws = s;
					wb = lag;
				}
			}
			sb.Append(CultureInfo.InvariantCulture, $" {wb * 10}");
		}
		sb.AppendLine();
		// The lag in each 10 s, by waveform within 20 ms of the coarse lag: a drift says the tempo differs
		sb.Append("lag by 10 s (ms):");
		for (var w = 0; (w + 1) * rate * 10 + rate <= Math.Min(a.Length, b.Length); w++)
		{
			var wFrom = w * rate * 10 + rate / 2;
			var wLen = rate * 8;
			var wBest = 0;
			var wScore = double.MinValue;
			var reach = rate / 50;
			for (var lag = lagSamples - reach; lag <= lagSamples + reach; lag++)
			{
				if (wFrom + lag < 0 || wFrom + lag + wLen > b.Length)
					continue;
				double s = 0;
				for (var i = 0; i < wLen; i += 2)
					s += a[wFrom + i] * b[wFrom + lag + i];
				if (s > wScore)
				{
					wScore = s;
					wBest = lag;
				}
			}
			sb.Append(CultureInfo.InvariantCulture, $" {1000.0 * wBest / rate:0.0}");
		}
		sb.AppendLine();

		var seconds = Math.Min(a.Length, b.Length - Math.Max(0, lagSamples)) / rate;
		sb.AppendLine("  sec   ours dB   ref dB   diff   corr");
		double totalA = 0, totalB = 0, totalAB = 0;
		for (var s = 0; s < seconds; s++)
		{
			double pa = 0, pb = 0, pab = 0;
			for (var i = s * rate; i < (s + 1) * rate; i++)
			{
				var j = i + lagSamples;
				if (j < 0 || j >= b.Length)
					continue;
				pa += a[i] * a[i];
				pb += b[j] * b[j];
				pab += a[i] * b[j];
			}
			totalA += pa;
			totalB += pb;
			totalAB += pab;
			if (s % 5 == 0)
				sb.AppendLine(CultureInfo.InvariantCulture, $"{s,5} {Db(pa / rate),9:0.0} {Db(pb / rate),8:0.0} {Db(pa / rate) - Db(pb / rate),6:+0.0;-0.0} {pab / Math.Sqrt(pa * pb + 1e-12),6:0.000}");
		}
		sb.AppendLine(CultureInfo.InvariantCulture, $"whole: diff {Db(totalA) - Db(totalB):+0.00;-0.00} dB, correlation {totalAB / Math.Sqrt(totalA * totalB):0.0000}");

		// Octave bands from averaged 8192-point spectra
		var bandsA = Bands(a, 0, seconds * rate, rate);
		var bandsB = Bands(b, Math.Max(0, lagSamples), seconds * rate, rate);
		sb.AppendLine("band (Hz)        ours dB   ref dB   diff");
		for (var k = 0; k < bandsA.Length; k++)
		{
			var lo = 31.25 * (1 << k);
			sb.AppendLine(CultureInfo.InvariantCulture, $"{lo,6:0}-{2 * lo,-7:0} {Db(bandsA[k]),9:0.0} {Db(bandsB[k]),8:0.0} {Db(bandsA[k]) - Db(bandsB[k]),6:+0.0;-0.0}");
		}
		return sb.ToString();
	}

	private static double[] Bands(double[] x, int from, int length, int rate)
	{
		const int n = 8192;
		var bands = new double[9];
		var window = Enumerable.Range(0, n).Select(i => 0.5 - 0.5 * Math.Cos(2 * Math.PI * i / n)).ToArray();
		var buffer = new Complex[n];
		for (var at = from; at + n <= Math.Min(x.Length, from + length); at += n)
		{
			for (var i = 0; i < n; i++)
				buffer[i] = x[at + i] * window[i];
			Fft(buffer);
			for (var i = 1; i < n / 2; i++)
			{
				var hz = (double)i * rate / n;
				var k = (int)Math.Floor(Math.Log2(hz / 31.25));
				if (k >= 0 && k < bands.Length)
					bands[k] += buffer[i].Magnitude * buffer[i].Magnitude;
			}
		}
		return bands;
	}

	/// <summary>An in-place radix-2 FFT.</summary>
	public static void Fft(Complex[] x)
	{
		var n = x.Length;
		for (int i = 1, j = 0; i < n; i++)
		{
			var bit = n >> 1;
			for (; (j & bit) != 0; bit >>= 1)
				j ^= bit;
			j ^= bit;
			if (i < j)
				(x[i], x[j]) = (x[j], x[i]);
		}
		for (var size = 2; size <= n; size <<= 1)
		{
			var step = Complex.FromPolarCoordinates(1, -2 * Math.PI / size);
			for (var start = 0; start < n; start += size)
			{
				var w = Complex.One;
				for (var k = 0; k < size / 2; k++)
				{
					var even = x[start + k];
					var odd = x[start + k + size / 2] * w;
					x[start + k] = even + odd;
					x[start + k + size / 2] = even - odd;
					w *= step;
				}
			}
		}
	}
}
