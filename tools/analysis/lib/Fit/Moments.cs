using System.Numerics;

namespace Analysis.Fit;

/// <summary>
/// A struck note's tone as it dies: its ERB bands at a few moments, each partial where it really is and not at the harmonic
/// nearest it. The steady judge reads one stretch, which an overtone gone in a tenth of a second is hardly in, and to it a
/// bar's ×2.76 is a string's ×3.
/// </summary>
public sealed class Moments
{
	/// <summary>When each is read from, in seconds after the start: a struck note as it dies, or a held one as it comes in.</summary>
	public static readonly double[] Dying = [0, 0.08, 0.25, 0.6], Coming = [0, 0.04, 0.1, 0.2, 0.45];

	/// <summary>How long each is.</summary>
	public const double Window = 0.08;

	private const int Size = 8192;

	private readonly double[]?[] _db;

	/// <summary>Each moment's power in the bands, null where there was nothing to read.</summary>
	public double[]?[] Power { get; }

	/// <summary>How far apart the bins it was read from are, in hertz.</summary>
	public static double BinHz(int rate) => (double)rate / Size;

	/// <summary>The moments a recording is long enough to have.</summary>
	public static Moments Of(double[] audio, int rate, double maxHz, double[]? at = null)
	{
		const int n = Size;
		at ??= Dying;
		var power = new double[at.Length][];
		var len = Math.Min(n, (int)(Window * rate));
		for (var m = 0; m < at.Length; m++)
		{
			var from = (int)(at[m] * rate);
			if (from + len > audio.Length)
				continue;
			var buf = new Complex[n];
			for (var i = 0; i < len; i++)
				buf[i] = audio[from + i] * Shape((i + 0.5) / len);
			RenderCompare.Fft(buf);
			power[m] = new double[Ear.Bands];
			for (var b = 1; b < n / 2 && b * (double)rate / n <= maxHz; b++)
				Add(power[m], b * (double)rate / n, buf[b].Magnitude * buf[b].Magnitude);
		}
		return new(power);
	}

	/// <summary>From each moment's power in the bands, null where there's nothing to compare.</summary>
	public Moments(double[]?[] power)
	{
		Power = power;
		_db = new double[power.Length][];
		var top = power.Max(p => p?.Max() ?? 0);
		for (var m = 0; m < power.Length; m++)
		{
			if (power[m] is not { } p)
				continue;
			var db = p.Select(v => 10 * Math.Log10(v / Math.Max(top, 1e-30) + 1e-12)).ToArray();
			// What the ear can't hear beside its neighbour, or 50 dB under the note's loudest, is at what it can
			_db[m] = [.. db.Select((v, b) => Math.Max(v, Math.Max(Math.Max(b > 0 ? db[b - 1] : -200, b < db.Length - 1 ? db[b + 1] : -200) - 25, -50)))];
		}
	}

	/// <summary>The window over a moment, 0 to 1 along it.</summary>
	public static double Shape(double at) => 0.5 - 0.5 * Math.Cos(2 * Math.PI * at);

	/// <summary>Adds power at a frequency, shared between the two bands it's nearest, so a few cents never move it all across an edge.</summary>
	public static void Add(double[] bands, double hz, double power)
	{
		var at = Math.Max(0, Ear.ErbRate(hz) - 0.5);
		var b = (int)at;
		if (b >= bands.Length)
			return;
		bands[b] += power * (1 - (at - b));
		if (b + 1 < bands.Length)
			bands[b + 1] += power * (at - b);
	}

	/// <summary>How far another's bands are from these, the RMS in dB over every band either has something in.</summary>
	public double Off(Moments other)
	{
		double sq = 0;
		var counted = 0;
		for (var m = 0; m < _db.Length; m++)
		{
			if (_db[m] is not { } a || other._db[m] is not { } b)
				continue;
			for (var i = 0; i < a.Length; i++)
			{
				if (a[i] <= -50 && b[i] <= -50)
					continue;
				sq += (a[i] - b[i]) * (a[i] - b[i]);
				counted++;
			}
		}
		return counted > 0 ? Math.Sqrt(sq / counted) : 0;
	}
}
