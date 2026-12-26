namespace Analysis;

/// <summary>Sums, means, deviations and medians as numpy computes them (its pairwise sum), so they agree to the bit.</summary>
public static class Stats
{
	/// <summary>numpy's add.reduce: pairwise, eight accumulators at a time, from zero.</summary>
	public static double Sum(ReadOnlySpan<double> a)
	{
		var n = a.Length;
		if (n < 8)
		{
			var res = 0.0;
			foreach (var v in a)
				res += v;
			return res;
		}
		if (n <= 128)
		{
			Span<double> r = stackalloc double[8];
			a[..8].CopyTo(r);
			var i = 8;
			for (; i < n - n % 8; i += 8)
				for (var j = 0; j < 8; j++)
					r[j] += a[i + j];
			var res = ((r[0] + r[1]) + (r[2] + r[3])) + ((r[4] + r[5]) + (r[6] + r[7]));
			for (; i < n; i++)
				res += a[i];
			return res;
		}
		var n2 = n / 2;
		n2 -= n2 % 8;
		return Sum(a[..n2]) + Sum(a[n2..]);
	}

	public static double Mean(ReadOnlySpan<double> a) => Sum(a) / a.Length;

	/// <summary>numpy's std: the population deviation.</summary>
	public static double Std(ReadOnlySpan<double> a)
	{
		var mean = Mean(a);
		var d = new double[a.Length];
		for (var i = 0; i < a.Length; i++)
		{
			var x = a[i] - mean;
			d[i] = x * x;
		}
		return Math.Sqrt(Sum(d) / a.Length);
	}

	/// <summary>numpy's median: the middle value, or the mean of the middle two.</summary>
	public static double Median(IEnumerable<double> values)
	{
		var s = values.Order().ToArray();
		var n = s.Length;
		return n % 2 == 1 ? s[n / 2] : (s[n / 2 - 1] + s[n / 2]) / 2;
	}
}
