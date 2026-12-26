using System.Numerics;

namespace Analysis.Fit;

/// <summary>
/// The noise in a held note, band by band: breath, bow and air, read from the middle of the gaps between its harmonics. It's
/// the middling bin there and not the sum, so a vibrato's skirts, a drone string or an odd partial aren't taken for noise.
/// </summary>
public sealed class Breath
{
	/// <summary>Quieter than this in a band, against the whole note, it isn't heard.</summary>
	public const double Floor = -55;

	/// <summary>What a note's noise being off costs against its tone being off by as much.</summary>
	public const double Weight = 0.5;

	/// <summary>Each band's noise in dB against the whole note, NaN where the harmonics leave no gap to read it in.</summary>
	public double[] Db { get; }

	/// <summary>Each band's whole level, tone and noise, in dB against the note.</summary>
	public double[] Whole { get; }

	/// <summary>The note's whole power, and what the window it was read through adds up to: to add a known noise to it.</summary>
	public double Total { get; }
	public double Window { get; }
	public double BinHz { get; }

	private Breath(double[] db, double[] whole, double total, double window, double binHz) =>
		(Db, Whole, Total, Window, BinHz) = (db, whole, total, window, binHz);

	public static Breath Of(ReadOnlySpan<double> x, int rate, double f0, int from, double maxHz)
	{
		const int n = 16384;
		var len = Math.Clamp(x.Length - from, 1, n);
		var buf = new Complex[n];
		double window = 0;
		for (var i = 0; i < len && from + i < x.Length; i++)
		{
			var w = 0.5 - 0.5 * Math.Cos(2 * Math.PI * i / len);
			window += w * w;
			buf[i] = x[from + i] * w;
		}
		RenderCompare.Fft(buf);
		var binHz = (double)rate / n;
		var gaps = new List<double>[Ear.Bands];
		var bins = new int[Ear.Bands];
		var all = new double[Ear.Bands];
		for (var b = 0; b < Ear.Bands; b++)
			gaps[b] = [];
		double total = 0;
		for (var i = Math.Max(1, (int)(30 / binHz)); i < n / 2 && i * binHz <= Math.Min(maxHz, rate / 2.0); i++)
		{
			var b = (int)Ear.ErbRate(i * binHz);
			if (b >= Ear.Bands)
				break;
			var p = buf[i].Magnitude * buf[i].Magnitude;
			total += p;
			all[b] += p;
			bins[b]++;
			var k = i * binHz / f0;
			if (k > 0.6 && Math.Abs(k - Math.Round(k)) > 0.3)
				gaps[b].Add(p);
		}
		var db = new double[Ear.Bands];
		for (var b = 0; b < Ear.Bands; b++)
		{
			// The middle of what noise gives a bin is ln 2 of its mean
			gaps[b].Sort();
			db[b] = gaps[b].Count < 6 ? double.NaN : 10 * Math.Log10(gaps[b][gaps[b].Count / 2] / Math.Log(2) * bins[b] / Math.Max(total, 1e-30) + 1e-12);
		}
		return new(db, [.. all.Select(p => 10 * Math.Log10(p / Math.Max(total, 1e-30) + 1e-12))], total, window, binHz);
	}

	/// <summary>
	/// How far a patch's noise is from these recordings', the RMS in dB over the bands where either would be heard: a noise
	/// 25 dB under what else is in its band is hidden by it.
	/// </summary>
	public double Off(ReadOnlySpan<double> patchDb)
	{
		double sq = 0;
		var counted = 0;
		for (var b = 0; b < Ear.Bands; b++)
		{
			if (double.IsNaN(Db[b]) || double.IsNaN(patchDb[b]))
				continue;
			var floor = Math.Max(Floor, Whole[b] - 25);
			var (a, p) = (Math.Max(Db[b], floor), Math.Max(patchDb[b], floor));
			if (a <= floor && p <= floor)
				continue;
			sq += (a - p) * (a - p);
			counted++;
		}
		return counted > 0 ? Math.Sqrt(sq / counted) : 0;
	}
}
