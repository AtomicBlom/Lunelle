namespace Analysis.Fit;

/// <summary>Finds a sound's fundamental (YIN: the cumulative mean normalised difference).</summary>
public static class Pitch
{
	/// <summary>The period in samples of <paramref name="x"/>, or null where it has none: up to 4096 samples of it are used.</summary>
	public static double? Period(ReadOnlySpan<double> x, int maxLag = 1600)
	{
		x = x[..Math.Min(x.Length, 4096)];
		if (x.Length < 512)
			return null;
		maxLag = Math.Min(maxLag, x.Length / 2);
		var window = x.Length - maxLag;
		var cmnd = new double[maxLag];
		cmnd[0] = 1;
		double running = 0;
		for (var lag = 1; lag < maxLag; lag++)
		{
			double sum = 0;
			for (var i = 0; i < window; i++)
				sum += (x[i] - x[i + lag]) * (x[i] - x[i + lag]);
			running += sum;
			cmnd[lag] = running == 0 ? 1 : sum * lag / running;
		}
		for (var lag = 8; lag < maxLag - 1; lag++)
		{
			if (cmnd[lag] >= 0.12)
				continue;
			while (lag + 1 < maxLag && cmnd[lag + 1] < cmnd[lag])
				lag++;
			if (lag + 1 >= maxLag)
				return null;
			double a = cmnd[lag - 1], b = cmnd[lag], c = cmnd[lag + 1];
			return lag + (a - 2 * b + c == 0 ? 0 : 0.5 * (a - c) / (a - 2 * b + c));
		}
		return null;
	}

	/// <summary>A loop's period: found over the loop repeated, and made to go into it a whole number of times where it nearly does.</summary>
	public static double? LoopPeriod(ReadOnlySpan<double> loop)
	{
		if (loop.Length < 2)
			return null;
		var x = new double[4096];
		for (var i = 0; i < x.Length; i++)
			x[i] = loop[i % loop.Length];
		if (Period(x) is not { } period)
			return null;
		var periods = Math.Round(loop.Length / period);
		return periods >= 1 && Math.Abs(loop.Length / periods - period) / period < 0.03 ? loop.Length / periods : period;
	}

	public static double Midi(double hz) => 69 + 12 * Math.Log2(hz / 440);

	public static double Hz(double midi) => 440 * Math.Pow(2, (midi - 69) / 12);
}
