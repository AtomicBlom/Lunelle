using System.Collections.Concurrent;
using System.Numerics;

namespace Analysis;

/// <summary>
/// The signal processing the drum scorer needs, written to match scipy's: the Python scorer this replaces used
/// scipy.signal, and the two should score the same hit the same. Each says which scipy call it stands in for.
/// </summary>
public static class Dsp
{
	/// <summary>The rate everything is compared at.</summary>
	public const int Fs = 48000;

	// --- FFT -------------------------------------------------------------------------------------------------------

	private static readonly ConcurrentDictionary<int, (double[] Cos, double[] Sin)> Twiddles = new();

	/// <summary>In place, radix 2, forward (e^-i); n a power of two.</summary>
	public static void Fft(double[] re, double[] im)
	{
		var n = re.Length;
		for (int i = 1, j = 0; i < n; i++)
		{
			var bit = n >> 1;
			for (; (j & bit) != 0; bit >>= 1)
				j ^= bit;
			j ^= bit;
			if (i < j)
			{
				(re[i], re[j]) = (re[j], re[i]);
				(im[i], im[j]) = (im[j], im[i]);
			}
		}
		var (cos, sin) = Twiddles.GetOrAdd(n, m =>
		{
			var c = new double[m / 2];
			var s = new double[m / 2];
			for (var k = 0; k < m / 2; k++)
			{
				c[k] = Math.Cos(2 * Math.PI * k / m);
				s[k] = -Math.Sin(2 * Math.PI * k / m);
			}
			return (c, s);
		});
		for (var len = 2; len <= n; len <<= 1)
		{
			var half = len / 2;
			var step = n / len;
			for (var i = 0; i < n; i += len)
				for (var k = 0; k < half; k++)
				{
					double wr = cos[k * step], wi = sin[k * step];
					int a = i + k, b = a + half;
					var tr = re[b] * wr - im[b] * wi;
					var ti = re[b] * wi + im[b] * wr;
					re[b] = re[a] - tr;
					im[b] = im[a] - ti;
					re[a] += tr;
					im[a] += ti;
				}
		}
	}

	/// <summary>np.abs(np.fft.rfft(x, n)) ** 2: the power of each bin from 0 to n/2, x zero-padded to n.</summary>
	public static double[] RfftPower(ReadOnlySpan<double> x, int n)
	{
		var re = new double[n];
		var im = new double[n];
		x[..Math.Min(x.Length, n)].CopyTo(re);
		Fft(re, im);
		var p = new double[n / 2 + 1];
		for (var k = 0; k < p.Length; k++)
			p[k] = re[k] * re[k] + im[k] * im[k];
		return p;
	}

	/// <summary>
	/// scipy.signal.stft(x, Fs, nperseg=n, noverlap=n-step, boundary=None) as |Z|²: [bin][frame], the periodic Hann
	/// window, scaled by its sum ("spectrum"), x zero-padded at the end to a whole number of steps.
	/// </summary>
	public static double[][] StftPower(double[] x, int n, int step)
	{
		var win = new double[n];
		var sum = 0.0;
		for (var i = 0; i < n; i++)
			sum += win[i] = 0.5 - 0.5 * Math.Cos(2 * Math.PI * i / n);
		var extra = x.Length >= n ? (step - (x.Length - n) % step) % step : (n - x.Length) % step;
		var padded = x.Length + extra;
		var frames = (padded - n) / step + 1;
		var bins = n / 2 + 1;
		var power = new double[bins][];
		for (var k = 0; k < bins; k++)
			power[k] = new double[frames];
		var re = new double[n];
		var im = new double[n];
		var scale = 1 / (sum * sum);
		for (var f = 0; f < frames; f++)
		{
			for (var i = 0; i < n; i++)
			{
				var at = f * step + i;
				re[i] = at < x.Length ? x[at] * win[i] : 0;
				im[i] = 0;
			}
			Fft(re, im);
			for (var k = 0; k < bins; k++)
				power[k][f] = (re[k] * re[k] + im[k] * im[k]) * scale;
		}
		return power;
	}

	// --- IIR: Butterworth low-pass, as second-order sections -------------------------------------------------------

	/// <summary>One second-order section: b0 b1 b2 over 1 a1 a2.</summary>
	public readonly record struct Section(double B0, double B1, double B2, double A1, double A2);

	/// <summary>scipy.signal.butter(order, cutoff, fs=Fs, output='sos'): an even order, a low-pass.</summary>
	public static Section[] ButterLowPass(int order, double cutoff, double fs = Fs)
	{
		if (order % 2 != 0)
			throw new ArgumentException("Only even orders", nameof(order));
		// The analog prototype's poles, moved to the prewarped cutoff, through the bilinear transform (fs = 2 normalised)
		var warped = 4 * Math.Tan(Math.PI * (2 * cutoff / fs) / 2);
		var poles = new Complex[order];
		var gain = Complex.One;
		for (var i = 0; i < order; i++)
		{
			var m = -order + 1 + 2 * i;
			var p = -Complex.Exp(Complex.ImaginaryOne * Math.PI * m / (2 * order)) * warped;
			poles[i] = (4 + p) / (4 - p);
			gain /= 4 - p;
		}
		var k = Math.Pow(warped, order) * gain.Real;
		// Conjugate pairs (upper half), each with two zeros at -1. As scipy's zpk2sos: the pole furthest from the unit
		// circle first and the nearest last, the gain on the first section
		var pairs = poles.Where(p => p.Imaginary > 0).OrderByDescending(p => 1 - p.Magnitude).ToArray();
		var sections = new Section[pairs.Length];
		for (var i = 0; i < pairs.Length; i++)
		{
			var g = i == 0 ? k : 1;
			var p = pairs[i];
			sections[i] = new Section(g, 2 * g, g, -2 * p.Real, p.Magnitude * p.Magnitude);
		}
		return sections;
	}

	/// <summary>scipy.signal.sosfilt, direct form II transposed, each section's state starting at zi.</summary>
	public static double[] SosFilt(Section[] sos, ReadOnlySpan<double> x, double[,]? zi = null)
	{
		var y = x.ToArray();
		for (var s = 0; s < sos.Length; s++)
		{
			var (b0, b1, b2, a1, a2) = (sos[s].B0, sos[s].B1, sos[s].B2, sos[s].A1, sos[s].A2);
			double z0 = zi?[s, 0] ?? 0, z1 = zi?[s, 1] ?? 0;
			for (var i = 0; i < y.Length; i++)
			{
				var v = y[i];
				var o = b0 * v + z0;
				z0 = b1 * v - a1 * o + z1;
				z1 = b2 * v - a2 * o;
				y[i] = o;
			}
		}
		return y;
	}

	// scipy.signal.sosfilt_zi: each section's steady state for a step of 1 in, scaled by the sections before it
	private static double[,] SosFiltZi(Section[] sos)
	{
		var zi = new double[sos.Length, 2];
		var scale = 1.0;
		for (var s = 0; s < sos.Length; s++)
		{
			var (b0, b1, b2, a1, a2) = (sos[s].B0, sos[s].B1, sos[s].B2, sos[s].A1, sos[s].A2);
			// lfilter_zi: (I - companion(a)ᵀ) zi = b[1:] - a[1:] b0, with I - Aᵀ = [[1 + a1, -1], [a2, 1]]
			double r0 = b1 - a1 * b0, r1 = b2 - a2 * b0;
			var det = (1 + a1) + a2;
			var z0 = (r0 + r1) / det;
			var z1 = r1 - a2 * z0;
			zi[s, 0] = scale * z0;
			zi[s, 1] = scale * z1;
			scale *= (b0 + b1 + b2) / (1 + a1 + a2);
		}
		return zi;
	}

	/// <summary>scipy.signal.sosfiltfilt: forward and back (zero phase), odd-extended at both ends as scipy does.</summary>
	public static double[] SosFiltFilt(Section[] sos, ReadOnlySpan<double> x)
	{
		var edge = Math.Min(3 * (2 * sos.Length + 1), x.Length - 1);
		var ext = new double[x.Length + 2 * edge];
		for (var i = 0; i < edge; i++)
		{
			ext[i] = 2 * x[0] - x[edge - i];
			ext[edge + x.Length + i] = 2 * x[^1] - x[x.Length - 2 - i];
		}
		x.CopyTo(ext.AsSpan(edge));
		var zi = SosFiltZi(sos);
		var y = SosFilt(sos, ext, Scaled(zi, ext[0]));
		Array.Reverse(y);
		y = SosFilt(sos, y, Scaled(zi, y[0]));
		Array.Reverse(y);
		return y[edge..^edge];
	}

	private static double[,] Scaled(double[,] zi, double by)
	{
		var o = (double[,])zi.Clone();
		for (var s = 0; s < o.GetLength(0); s++)
		{
			o[s, 0] *= by;
			o[s, 1] *= by;
		}
		return o;
	}

	// --- Resampling --------------------------------------------------------------------------------------------------

	/// <summary>Python's Fraction(value).limit_denominator(max): the closest fraction with a denominator at most max.</summary>
	public static (long Num, long Den) LimitDenominator(double value, long max)
	{
		// The double exactly, as a ratio of integers
		var bits = BitConverter.DoubleToInt64Bits(value);
		var exp = (int)((bits >> 52) & 0x7FF);
		var mant = bits & 0xFFFFFFFFFFFFFL;
		if (exp == 0)
			exp++;
		else
			mant |= 1L << 52;
		exp -= 1075;
		BigInteger n = mant, d = BigInteger.One;
		if (exp > 0)
			n <<= exp;
		else
			d <<= -exp;
		var g = BigInteger.GreatestCommonDivisor(n, d);
		n /= g;
		d /= g;
		if (d <= max)
			return ((long)n, (long)d);
		var (selfN, selfD) = (n, d);
		BigInteger p0 = 0, q0 = 1, p1 = 1, q1 = 0;
		while (true)
		{
			var a = n / d;
			var q2 = q0 + a * q1;
			if (q2 > max)
				break;
			(p0, q0, p1, q1) = (p1, q1, p0 + a * p1, q2);
			(n, d) = (d, n - a * d);
		}
		var k = (max - q0) / q1;
		var (b1n, b1d) = (p0 + k * p1, q0 + k * q1);
		var (b2n, b2d) = (p1, q1);
		// |b2 - self| <= |b1 - self|, compared exactly
		var e2 = BigInteger.Abs(b2n * selfD - selfN * b2d) * b1d;
		var e1 = BigInteger.Abs(b1n * selfD - selfN * b1d) * b2d;
		return e2 <= e1 ? ((long)b2n, (long)b2d) : ((long)b1n, (long)b1d);
	}

	private static readonly ConcurrentDictionary<(long, long, double), double[]> PolyFilters = new();

	/// <summary>
	/// The Python scorer's resample: Fraction(dst / src).limit_denominator(4000) as up/down, then
	/// scipy.signal.resample_poly(x, up, down, window=('kaiser', 10.0)).
	/// </summary>
	public static double[] Resample(double[] x, double src, double dst)
	{
		if (Math.Abs(src - dst) < 1e-6)
			return x;
		var (up, down) = LimitDenominator(dst / src, 4000);
		return ResamplePoly(x, up, down);
	}

	/// <summary>scipy.signal.resample_poly(x, up, down, window=('kaiser', beta)); scipy's own default is beta 5.</summary>
	public static double[] ResamplePoly(double[] x, long up, long down, double beta = 10.0)
	{
		var g = (long)BigInteger.GreatestCommonDivisor(up, down);
		up /= g;
		down /= g;
		if (up == 1 && down == 1)
			return x;
		var maxRate = Math.Max(up, down);
		var halfLen = 10 * maxRate;
		var h = PolyFilters.GetOrAdd((up, maxRate, beta), _ => Firwin(2 * halfLen + 1, 1.0 / maxRate, beta, up));
		var nIn = (long)x.Length;
		var nOut = (nIn * up + down - 1) / down;
		var nPrePad = down - halfLen % down;
		var nPreRemove = (halfLen + nPrePad) / down;
		var y = new double[nOut];
		var hLen = h.Length + nPrePad;
		for (long k = 0; k < nOut; k++)
		{
			// y = upfirdn(zeros(nPrePad) ++ h, x, up, down)[nPreRemove + k]: the sum over x[i] h'[pos - i·up]
			var pos = (k + nPreRemove) * down;
			var iMax = Math.Min(nIn - 1, pos / up);
			var lo = pos - hLen + 1;
			var iMin = Math.Max(0, lo <= 0 ? 0 : (lo + up - 1) / up);
			var acc = 0.0;
			for (var i = iMin; i <= iMax; i++)
			{
				var j = pos - i * up - nPrePad;
				if (j >= 0)
					acc += x[i] * h[j];
			}
			y[k] = acc;
		}
		return y;
	}

	// scipy.signal.firwin(taps, cutoff, window=('kaiser', beta)) (cutoff over Nyquist), times gain
	private static double[] Firwin(long taps, double cutoff, double beta, double gain)
	{
		var h = new double[taps];
		var alpha = (taps - 1) / 2.0;
		var i0Beta = BesselI0(beta);
		var sum = 0.0;
		for (long i = 0; i < taps; i++)
		{
			var m = i - alpha;
			var a = cutoff * m;
			var sinc = a == 0 ? 1 : Math.Sin(Math.PI * a) / (Math.PI * a);
			var r = (i - alpha) / alpha;
			var w = BesselI0(beta * Math.Sqrt(Math.Max(0, 1 - r * r))) / i0Beta;
			sum += h[i] = cutoff * sinc * w;
		}
		for (long i = 0; i < taps; i++)
			h[i] = h[i] / sum * gain;
		return h;
	}

	private static double BesselI0(double x)
	{
		// The power series: Σ ((x/2)^k / k!)², to double precision
		var sum = 1.0;
		var term = 1.0;
		var q = x * x / 4;
		for (var k = 1; k < 500; k++)
		{
			term *= q / ((double)k * k);
			sum += term;
			if (term < sum * 1e-17)
				break;
		}
		return sum;
	}

	/// <summary>Values at <paramref name="rate"/> each held until the next, onto <see cref="Fs"/> (a DAC playing them).</summary>
	public static double[] Hold(double[] x, double rate)
	{
		var n = (int)(x.Length / rate * Fs);
		var y = new double[n];
		for (var i = 0; i < n; i++)
			y[i] = x[Math.Min((int)((double)i / Fs * rate), x.Length - 1)];
		return y;
	}
}
