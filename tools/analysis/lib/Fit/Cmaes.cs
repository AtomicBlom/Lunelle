namespace Analysis.Fit;

/// <summary>
/// CMA-ES (Hansen's (μ/μw, λ) with rank-one and rank-μ updates, as in his purecma): it learns which numbers move
/// together, an FM index and its operator's level trading against each other, where differential evolution samples them
/// apart. Searches the unit cube: a sample outside it is scored at its nearest point inside, with a penalty for the
/// distance, so the search is led back in.
/// </summary>
public static class Cmaes
{
	public static (double[] Best, double Cost) Minimize(Func<double[], double> f, double[] start, double sigma, int budget, Random rng)
	{
		var n = start.Length;
		if (n == 0)
		{
			var c0 = f([]);
			return ([], c0);
		}
		var lambda = 4 + (int)(3 * Math.Log(n));
		var mu = lambda / 2;
		var weights = Enumerable.Range(0, mu).Select(i => Math.Log(mu + 0.5) - Math.Log(i + 1)).ToArray();
		var wsum = weights.Sum();
		for (var i = 0; i < mu; i++)
			weights[i] /= wsum;
		var mueff = 1 / weights.Sum(w => w * w);
		var cc = (4 + mueff / n) / (n + 4 + 2 * mueff / n);
		var cs = (mueff + 2) / (n + mueff + 5);
		var c1 = 2 / ((n + 1.3) * (n + 1.3) + mueff);
		var cmu = Math.Min(1 - c1, 2 * (mueff - 2 + 1 / mueff) / ((n + 2) * (n + 2) + mueff));
		var damps = 1 + 2 * Math.Max(0, Math.Sqrt((mueff - 1) / (n + 1)) - 1) + cs;
		var chiN = Math.Sqrt(n) * (1 - 1.0 / (4 * n) + 1.0 / (21 * n * n));

		var mean = (double[])start.Clone();
		var pc = new double[n];
		var ps = new double[n];
		var C = Identity(n);
		var B = Identity(n);
		var D = Enumerable.Repeat(1.0, n).ToArray();
		var invsqrtC = Identity(n);
		var eigenAt = 0;

		var best = Clamp(mean);
		var bestCost = f(best);
		var evals = 1;
		var gen = 0;
		while (evals + lambda <= budget)
		{
			gen++;
			var xs = new double[lambda][];
			var costs = new double[lambda];
			for (var k = 0; k < lambda; k++)
			{
				var z = Enumerable.Range(0, n).Select(_ => Gaussian(rng)).ToArray();
				var y = new double[n];
				for (var i = 0; i < n; i++)
				{
					double s = 0;
					for (var j = 0; j < n; j++)
						s += B[i, j] * D[j] * z[j];
					y[i] = s;
				}
				var x = new double[n];
				for (var i = 0; i < n; i++)
					x[i] = mean[i] + sigma * y[i];
				xs[k] = x;
				var inside = Clamp(x);
				double outside = 0;
				for (var i = 0; i < n; i++)
					outside += (x[i] - inside[i]) * (x[i] - inside[i]);
				var c = f(inside);
				costs[k] = c + 10 * outside;
				if (c < bestCost)
				{
					bestCost = c;
					best = inside;
				}
			}
			evals += lambda;
			var order = Enumerable.Range(0, lambda).OrderBy(k => costs[k]).ToArray();
			var old = mean;
			mean = new double[n];
			for (var k = 0; k < mu; k++)
				for (var i = 0; i < n; i++)
					mean[i] += weights[k] * xs[order[k]][i];

			var step = new double[n];
			for (var i = 0; i < n; i++)
				step[i] = (mean[i] - old[i]) / sigma;
			var cstep = new double[n];
			for (var i = 0; i < n; i++)
			{
				double s = 0;
				for (var j = 0; j < n; j++)
					s += invsqrtC[i, j] * step[j];
				cstep[i] = s;
			}
			for (var i = 0; i < n; i++)
				ps[i] = (1 - cs) * ps[i] + Math.Sqrt(cs * (2 - cs) * mueff) * cstep[i];
			var psNorm = Math.Sqrt(ps.Sum(v => v * v));
			var hsig = psNorm / Math.Sqrt(1 - Math.Pow(1 - cs, 2 * gen)) / chiN < 1.4 + 2.0 / (n + 1) ? 1.0 : 0.0;
			for (var i = 0; i < n; i++)
				pc[i] = (1 - cc) * pc[i] + hsig * Math.Sqrt(cc * (2 - cc) * mueff) * step[i];

			var c1a = c1 * (1 - (1 - hsig * hsig) * cc * (2 - cc));
			for (var i = 0; i < n; i++)
				for (var j = 0; j <= i; j++)
				{
					double rankMu = 0;
					for (var k = 0; k < mu; k++)
					{
						var xk = xs[order[k]];
						rankMu += weights[k] * (xk[i] - old[i]) / sigma * (xk[j] - old[j]) / sigma;
					}
					var v = (1 - c1a - cmu) * C[i, j] + c1 * pc[i] * pc[j] + cmu * rankMu;
					C[i, j] = C[j, i] = v;
				}
			sigma *= Math.Exp(Math.Min(1, (cs / damps) * (psNorm / chiN - 1)));
			sigma = Math.Clamp(sigma, 1e-6, 0.8);

			if (evals - eigenAt > lambda / (c1 + cmu) / n / 10)
			{
				eigenAt = evals;
				(D, B) = Eigen(C);
				for (var i = 0; i < n; i++)
					D[i] = Math.Sqrt(Math.Max(D[i], 1e-20));
				for (var i = 0; i < n; i++)
					for (var j = 0; j < n; j++)
					{
						double s = 0;
						for (var k = 0; k < n; k++)
							s += B[i, k] / D[k] * B[j, k];
						invsqrtC[i, j] = s;
					}
			}
			if (sigma * D.Max() < 1e-5)
				break;
		}
		return (best, bestCost);
	}

	private static double[] Clamp(double[] x) => x.Select(v => Math.Clamp(v, 0, 1)).ToArray();

	private static double[,] Identity(int n)
	{
		var m = new double[n, n];
		for (var i = 0; i < n; i++)
			m[i, i] = 1;
		return m;
	}

	private static double Gaussian(Random rng)
	{
		var u1 = 1 - rng.NextDouble();
		var u2 = rng.NextDouble();
		return Math.Sqrt(-2 * Math.Log(u1)) * Math.Cos(2 * Math.PI * u2);
	}

	// Jacobi's method for a symmetric matrix: its eigenvalues and eigenvectors (columns)
	private static (double[] Values, double[,] Vectors) Eigen(double[,] a)
	{
		var n = a.GetLength(0);
		var m = (double[,])a.Clone();
		var v = Identity(n);
		for (var sweep = 0; sweep < 50; sweep++)
		{
			double off = 0;
			for (var i = 0; i < n; i++)
				for (var j = i + 1; j < n; j++)
					off += m[i, j] * m[i, j];
			if (off < 1e-22)
				break;
			for (var p = 0; p < n; p++)
				for (var q = p + 1; q < n; q++)
				{
					if (Math.Abs(m[p, q]) < 1e-300)
						continue;
					var theta = (m[q, q] - m[p, p]) / (2 * m[p, q]);
					var t = Math.Sign(theta) / (Math.Abs(theta) + Math.Sqrt(theta * theta + 1));
					if (theta == 0)
						t = 1;
					var c = 1 / Math.Sqrt(t * t + 1);
					var s = t * c;
					for (var k = 0; k < n; k++)
					{
						var mkp = m[k, p];
						var mkq = m[k, q];
						m[k, p] = c * mkp - s * mkq;
						m[k, q] = s * mkp + c * mkq;
					}
					for (var k = 0; k < n; k++)
					{
						var mpk = m[p, k];
						var mqk = m[q, k];
						m[p, k] = c * mpk - s * mqk;
						m[q, k] = s * mpk + c * mqk;
					}
					for (var k = 0; k < n; k++)
					{
						var vkp = v[k, p];
						var vkq = v[k, q];
						v[k, p] = c * vkp - s * vkq;
						v[k, q] = s * vkp + c * vkq;
					}
				}
		}
		return (Enumerable.Range(0, n).Select(i => m[i, i]).ToArray(), v);
	}
}
