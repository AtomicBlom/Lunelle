using System.Text.Json.Nodes;

namespace Analysis.Fit;

/// <summary>
/// How a held note wavers: a vibrato's rate and its depth either side of the pitch, and a tremolo's rate and how far the
/// level falls. It's measured from the recordings, not searched, and every patch of the fit gets it. 0 is none.
/// </summary>
public sealed record Motion(double VibratoHz, double VibratoCents, double TremoloHz, double TremoloDb)
{
	public static Motion None { get; } = new(0, 0, 0, 0);

	public bool Still => VibratoCents == 0 && TremoloDb == 0;

	private const double Slowest = 3.5, Fastest = 8.5;

	/// <summary>
	/// What most of the notes share: a waver counts where one steady rate explains it (a player's drift doesn't have one),
	/// and a patch gets it where at least half of the notes have one near the same rate, at their middle depth.
	/// </summary>
	public static Motion Of(IReadOnlyList<TargetNote> notes)
	{
		var each = notes.Select(Measure).ToList();
		var (vibratoHz, cents) = Shared([.. each.Select(e => e.Pitch)]);
		var (tremoloHz, db) = Shared([.. each.Select(e => e.Level)]);
		return new(vibratoHz, cents, tremoloHz, db);
	}

	private static (double Hz, double Depth) Shared((double Hz, double Depth)[] each)
	{
		var having = each.Where(e => e.Depth > 0).OrderBy(e => e.Hz).ToList();
		if (having.Count == 0)
			return (0, 0);
		var middle = having[having.Count / 2].Hz;
		having = [.. having.Where(e => Math.Abs(e.Hz - middle) <= 1.25).OrderBy(e => e.Depth)];
		return having.Count * 2 < each.Length ? (0, 0) : (Math.Round(having.Average(e => e.Hz), 1), having[having.Count / 2].Depth);
	}

	/// <summary>One note's waver in pitch (cents either side) and in level (dB from top to bottom), 0 deep where it has no steady one.</summary>
	public static ((double Hz, double Depth) Pitch, (double Hz, double Depth) Level) Measure(TargetNote note)
	{
		const int perSecond = 100;
		var (x, rate) = (note.Audio, note.Rate);
		// Its loudest harmonic of the first six is followed: its phase from step to step is its pitch
		var k = Enumerable.Range(1, Math.Min(6, note.Tone.Power.Length - 1)).MaxBy(h => note.Tone.Power[h]);
		var hz = k * note.Tone.F0;
		var window = Math.Max(rate / 25, (int)(4 * rate / note.Tone.F0));
		var from = (int)(0.12 * rate);
		var end = Math.Min(x.Length, (int)(0.95 * rate)) - window - from;
		var n = end * perSecond / rate;
		// Less than two and a half turns of the slowest says nothing of a rate; nor does a window that spans a turn
		if (n < 2.5 * perSecond / Slowest || window > rate / Fastest)
			return default;
		var cents = new double[n];
		var db = new double[n];
		var last = Follow(from, out _);
		for (var i = 0; i < n; i++)
		{
			var at = from + (int)((long)(i + 1) * rate / perSecond);
			var phase = Follow(at, out var level);
			var turned = phase - last - 2 * Math.PI * Math.Round((phase - last) / (2 * Math.PI));
			last = phase;
			cents[i] = 1200 * Math.Log2(Math.Max(0.5, 1 + turned / (2 * Math.PI) * perSecond / hz));
			db[i] = level;
		}
		var (pitchHz, pitch, pitchShare) = Waver(cents, perSecond);
		var (levelHz, loud, levelShare) = Waver(db, perSecond);
		return (pitch >= 2.5 && pitchShare >= 0.4 ? (pitchHz, pitch) : default, loud >= 0.4 && levelShare >= 0.4 ? (levelHz, 2 * loud) : default);

		// The harmonic's phase about its own pitch, and the whole sound's level, over a window
		double Follow(int at, out double level)
		{
			double re = 0, im = 0, power = 0;
			for (var i = 0; i < window; i++)
			{
				var w = 0.5 - 0.5 * Math.Cos(2 * Math.PI * i / window);
				var (sin, cos) = Math.SinCos(2 * Math.PI * hz * (at + i) / rate);
				re += w * x[at + i] * cos;
				im -= w * x[at + i] * sin;
				power += w * x[at + i] * x[at + i];
			}
			level = 10 * Math.Log10(power / window + 1e-12);
			return Math.Atan2(im, re);
		}
	}

	// The steady rate that explains the most of a wandering line, once its own drift is off it: its depth, and the share it explains
	private static (double Hz, double Depth, double Share) Waver(double[] y, int perSecond)
	{
		var n = y.Length;
		(double, double, double) best = default;
		for (var hz = Slowest; hz <= Fastest; hz += 0.1)
		{
			// Least squares on 1, t, t², cos, sin
			var rows = new double[5, 6];
			for (var i = 0; i < n; i++)
			{
				var t = 2.0 * i / (n - 1) - 1;
				var (sin, cos) = Math.SinCos(2 * Math.PI * hz * i / perSecond);
				ReadOnlySpan<double> of = [1, t, t * t, cos, sin, y[i]];
				for (var r = 0; r < 5; r++)
					for (var c = 0; c < 6; c++)
						rows[r, c] += of[r] * of[c];
			}
			for (var p = 0; p < 5; p++)
				for (var r = 0; r < 5; r++)
				{
					if (r == p || rows[p, p] == 0)
						continue;
					var f = rows[r, p] / rows[p, p];
					for (var c = p; c < 6; c++)
						rows[r, c] -= f * rows[p, c];
				}
			double A(int r) => rows[r, 5] / rows[r, r];
			double left = 0, wave = 0;
			for (var i = 0; i < n; i++)
			{
				var t = 2.0 * i / (n - 1) - 1;
				var (sin, cos) = Math.SinCos(2 * Math.PI * hz * i / perSecond);
				var turn = A(3) * cos + A(4) * sin;
				var rest = y[i] - A(0) - A(1) * t - A(2) * t * t - turn;
				left += rest * rest;
				wave += turn * turn;
			}
			var share = wave / (wave + left + 1e-12);
			if (share > best.Item3)
				best = (hz, Math.Sqrt(A(3) * A(3) + A(4) * A(4)), share);
		}
		return best;
	}

	/// <summary>A patch with this motion. Lunelle's tremolo takes the level down from full by its depth.</summary>
	public JsonObject Onto(JsonObject patch)
	{
		if (VibratoCents > 0)
			patch["vibrato"] = new JsonObject { ["rate"] = VibratoHz, ["depth"] = Math.Round(VibratoCents / 100, 3) };
		if (TremoloDb > 0)
			patch["tremolo"] = new JsonObject { ["rate"] = TremoloHz, ["depth"] = Math.Round(1 - Math.Pow(10, -TremoloDb / 20), 3) };
		return patch;
	}

	public override string ToString() => string.Join(", ", new[]
	{
		VibratoCents > 0 ? string.Create(System.Globalization.CultureInfo.InvariantCulture, $"vibrato {VibratoHz:0.0} Hz by {VibratoCents:0} cents") : "",
		TremoloDb > 0 ? string.Create(System.Globalization.CultureInfo.InvariantCulture, $"tremolo {TremoloHz:0.0} Hz by {TremoloDb:0.0} dB") : "",
	}.Where(s => s.Length > 0));
}

/// <summary>A cost over several notes: their root mean square, so a patch isn't let off one bad note for the easy ones (the
/// highest, with few harmonics to get wrong).</summary>
public static class OverNotes
{
	public static double Cost(ReadOnlySpan<double> each)
	{
		double sq = 0;
		foreach (var c in each)
			sq += c * c;
		return Math.Sqrt(sq / each.Length);
	}
}
