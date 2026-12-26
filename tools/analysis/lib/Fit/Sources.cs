using System.Globalization;

namespace Analysis.Fit;

/// <summary>A sample as a sampler holds it: the pitch it sounds at unity, the loop it holds on (−1: none), and the keys it's for.</summary>
public sealed record SampleZone(string Name, double[] Samples, int Rate, double RootMidi, int LoopStart, int LoopEnd, int LowKey = 0, int HighKey = 127)
{
	public bool Looped => LoopStart >= 0 && LoopEnd > LoopStart && LoopEnd <= Samples.Length;
}

/// <summary>What a reference holds: a voice to fit as a tone, or one hit to fit as a drum.</summary>
public sealed record Source(Target? Pitched, Reference? Struck);

/// <summary>Reads what a fit can aim at, from <c>file.wav</c>, <c>file.sf2#instrument</c>, a target file (<c>.json</c>), or a
/// drum in a folder of references (<c>refsDir/piece</c>, the folder holding refs.json).</summary>
public static class Sources
{
	private const int Rate = 48000;
	private const double Hold = 0.6;
	private const double MaxHz = 15000;

	/// <param name="kind">"pitched", "drum", or "auto" to judge it by its name, its loop, and whether it has a steady pitch.</param>
	/// <param name="notes">The MIDI notes to fit a sample at, or null for its own range.</param>
	/// <param name="snesStage">Play a sample as a SNES does, so a fit through its stage hears both alike. A recording or a target file is taken as already heard from one.</param>
	/// <param name="sampleRate">The rate the sample behind a recording was played at, in hertz.</param>
	public static Source Open(string reference, string kind = "auto", double[]? notes = null, bool snesStage = false, double? sampleRate = null)
	{
		if (kind is not ("auto" or "pitched" or "drum"))
			throw new ArgumentException($"--kind is auto, pitched or drum, not {kind}");
		if (reference.EndsWith(".json", StringComparison.OrdinalIgnoreCase))
			return kind == "drum" ? throw new ArgumentException("a target file is a pitched voice") : new Source(Target.Load(reference), null);
		if (!File.Exists(reference) && Path.GetDirectoryName(reference) is { } refsDir && File.Exists(Path.Combine(refsDir, "refs.json")))
			return kind == "pitched" ? throw new ArgumentException("a drum reference has no notes to fit") : new Source(null, new Reference(refsDir, Path.GetFileName(reference)));

		var hash = reference.IndexOf(".sf2#", StringComparison.OrdinalIgnoreCase);
		if (hash >= 0)
		{
			var (file, wanted) = (reference[..(hash + 4)], reference[(hash + 5)..]);
			var (zones, envelope) = Sf2.Instrument(File.ReadAllBytes(file), wanted);
			var first = zones[0];
			var pitched = kind == "pitched" || kind == "auto" && !NamesADrum(wanted) && zones.Any(z => z.Looped);
			return pitched ? new Source(FromZones(wanted, zones, envelope, notes, snesStage), null) : new Source(null, new Reference(wanted, first.Samples, first.Rate));
		}

		var name = Path.GetFileNameWithoutExtension(reference);
		var data = File.ReadAllBytes(reference);
		var (samples, rate) = Wav.Decode(data, reference);
		if (kind != "drum" && !(kind == "auto" && NamesADrum(name)))
		{
			if (Wav.Loop(data) is { } loop && Pitch.LoopPeriod(samples.AsSpan(loop.Start..loop.End)) is { } period)
			{
				var root = Pitch.Midi(rate / period);
				return new Source(FromZones(name, [new SampleZone(name, samples, rate, root, loop.Start, loop.End)], "adsr 0.002 0 1 0.02", notes, snesStage), null);
			}
			if (FromRecording(name, samples, rate, kind == "auto", sampleRate) is { } recorded)
				return new Source(recorded, null);
			if (kind == "pitched")
				throw new InvalidDataException($"{reference} has no steady pitch: fit it as a drum");
		}
		return new Source(null, new Reference(name, samples, rate));
	}

	private static bool NamesADrum(string name) =>
		new[] { "kick", "snare", "tom", "hat", "timpani", "cymbal", "crash", "clap", "drum" }.Any(w => name.Contains(w, StringComparison.OrdinalIgnoreCase));

	/// <summary>
	/// A sampled voice: each note played as a sampler does, its zone's sample at the speed that note takes, looped, under the
	/// envelope. Without <paramref name="notes"/>, up to four spread over the zones, or a lone zone's root and the octaves by it.
	/// </summary>
	public static Target FromZones(string name, IReadOnlyList<SampleZone> zones, string envelope, double[]? notes = null, bool snesStage = false)
	{
		zones = [.. zones.OrderBy(z => z.LowKey)];
		if (notes is null)
		{
			double At(SampleZone z, double midi) => Math.Clamp(midi, z.LowKey, Math.Max(z.LowKey, z.HighKey));
			notes = zones.Count == 1
				? [At(zones[0], zones[0].RootMidi - 12), At(zones[0], zones[0].RootMidi), At(zones[0], zones[0].RootMidi + 12)]
				: [.. new[] { 0, 1, 2, 3 }.Select(i => zones[(int)Math.Round(i * (zones.Count - 1) / 3.0)]).Select(z => At(z, z.RootMidi))];
		}
		var shape = SampleEnvelope.Parse(envelope);
		var list = new List<TargetNote>();
		foreach (var midi in notes.Distinct().Order())
		{
			var zone = zones.FirstOrDefault(z => midi >= z.LowKey && midi < z.HighKey + 1) ?? zones.MinBy(z => Math.Abs(z.RootMidi - midi))!;
			var sampleRate = Math.Pow(2, (midi - zone.RootMidi) / 12) * zone.Rate;
			var rate = snesStage ? SnesStage.Rate : Rate;
			if (TargetNote.From(Play(zone, sampleRate, shape, Hold, 1.0, snesStage), rate, midi, MaxHz, sampleRate) is { } note)
				list.Add(note);
		}
		if (list.Count == 0)
			throw new InvalidDataException($"{name} sounds silent at every note");
		var looped = zones.FirstOrDefault(z => z.Looped);
		var loop = looped?.Samples[looped.LoopStart..looped.LoopEnd];
		return new Target
		{
			Name = name,
			Notes = [.. list],
			MaxHz = MaxHz,
			HeardEnvelope = envelope,
			ModulatorEnvelope = Target.ModulatorsOf(envelope),
			HoldSeconds = Hold,
			About = $"Fitted to {name}",
			Loop = loop is not null && Pitch.LoopPeriod(loop) is { } period ? new LoopWave(loop, period) : null,
		};
	}

	/// <summary>A zone with its frames passing at a rate, by cubic interpolation, or as a SNES plays it (at its own rate).</summary>
	private static double[] Play(SampleZone zone, double sampleRate, SampleEnvelope envelope, double hold, double seconds, bool snesStage)
	{
		var step = sampleRate / Rate;
		var x = zone.Samples;
		double At(long i)
		{
			if (zone.Looped && i >= zone.LoopEnd)
				i = zone.LoopStart + (i - zone.LoopStart) % (zone.LoopEnd - zone.LoopStart);
			return i >= 0 && i < x.Length ? x[i] : 0;
		}
		if (snesStage)
			return [.. SnesStage.Play(At, sampleRate, (int)(seconds * SnesStage.Rate)).Select((v, n) => v * envelope.At(n / (double)SnesStage.Rate, hold))];
		var y = new double[(int)(seconds * Rate)];
		for (var n = 0; n < y.Length; n++)
		{
			var pos = n * step;
			var i = (long)pos;
			var f = pos - i;
			double a = At(i - 1), b = At(i), c = At(i + 1), d = At(i + 2);
			var v = b + 0.5 * f * (c - a + f * (2 * a - 5 * b + 4 * c - d + f * (3 * (b - c) + d - a)));
			y[n] = v * envelope.At(n / (double)Rate, hold);
		}
		return y;
	}

	/// <summary>A recording of one note: at the pitch it holds, its envelope drawn from its level. Null where it has no steady
	/// pitch, or (<paramref name="dropDrums"/>) where it dies away as quickly as a drum does.</summary>
	public static Target? FromRecording(string name, double[] samples, int rate, bool dropDrums = false, double? sampleRate = null)
	{
		var x = Dsp.Resample(samples, rate, Rate);
		var top = x.Length == 0 ? 0 : x.Max(Math.Abs);
		var onset = Array.FindIndex(x, v => Math.Abs(v) > top * 0.01);
		if (top <= 0 || onset < 0 || x.Length - onset < Rate / 4)
			return null;
		x = x[onset..];
		if (Pitch.Period(x.AsSpan(Rate / 10)) is not { } period)
			return null;
		var hop = Rate / 100;
		var db = Enumerable.Range(0, Math.Min(100, x.Length / hop))
			.Select(f => 10 * Math.Log10(x.AsSpan(f * hop, hop).ToArray().Average(v => v * v) + 1e-12)).ToArray();
		var peak = Array.IndexOf(db, db.Max());
		var loud = db.Max();
		if (dropDrums && db.Skip(peak).Take(30).Any(v => v < loud - 30))
			return null;
		// The note is held until it's 40 dB down for good, or the recording ends
		var held = Array.FindLastIndex(db, v => v > loud - 40) + 1;
		var hold = Math.Min(1.0, held / 100.0);
		var envelope = EnvelopeOf(db.AsSpan(0, held), peak);
		var note = TargetNote.From(x[..Math.Min(x.Length, Rate)], Rate, Pitch.Midi(Rate / period), MaxHz, sampleRate);
		return note is null ? null : new Target
		{
			Name = name,
			Notes = [note],
			MaxHz = MaxHz,
			HeardEnvelope = envelope,
			ModulatorEnvelope = Target.ModulatorsOf(envelope),
			HoldSeconds = hold,
			About = $"Fitted to {name}",
		};
	}

	// A level in 10 ms frames as an ADSR: the rise to its peak, then two lines in dB, a decay and a slower fall
	private static string EnvelopeOf(ReadOnlySpan<double> db, int peak)
	{
		static string F(double v) => v.ToString("0.####", CultureInfo.InvariantCulture);
		var y = db[peak..].ToArray();
		var attack = Math.Max(0.002, peak / 100.0);
		if (y.Length < 5)
			return $"adsr {F(attack)} 0 1 0.02";
		var best = (Error: double.MaxValue, Knee: 0, Sustain: 0.0, Slope: 0.0);
		for (var knee = 0; knee < y.Length - 3; knee++)
		{
			// The fall is the least-squares line from the knee on; the decay runs straight from the peak to where it starts
			var n = y.Length - knee;
			double mx = (n - 1) / 2.0, my = 0, sxy = 0, sxx = 0;
			for (var i = 0; i < n; i++)
				my += (y[knee + i] - y[0]) / n;
			for (var i = 0; i < n; i++)
			{
				sxy += (i - mx) * (y[knee + i] - y[0] - my);
				sxx += (i - mx) * (i - mx);
			}
			var slope = Math.Min(0, sxy / sxx);
			var sustain = knee == 0 ? 0 : Math.Min(0, my - slope * mx);
			double error = 0;
			for (var i = 0; i < y.Length; i++)
			{
				var line = i < knee ? sustain * i / knee : sustain + slope * (i - knee);
				error += (y[i] - y[0] - line) * (y[i] - y[0] - line);
			}
			if (error < best.Error)
				best = (error, knee, sustain, slope);
		}
		var fall = best.Slope * 100 < -3 ? $" fall {F(60 / (-best.Slope * 100))}" : "";
		return $"adsr {F(attack)} {F(best.Knee / 100.0)} {F(Math.Pow(10, best.Sustain / 20))} 0.02{fall} steady";
	}
}

/// <summary>An "adsr a d s r [fall f] [steady]" envelope as a level over time, for playing a sample under it.</summary>
public readonly record struct SampleEnvelope(double Attack, double Decay, double Sustain, double Release, double Fall)
{
	public static SampleEnvelope Parse(string text)
	{
		var w = text.Split(' ');
		double N(int i) => double.Parse(w[i], CultureInfo.InvariantCulture);
		if (w.Length < 5 || w[0] != "adsr")
			throw new FormatException($"\"{text}\" isn't an adsr envelope");
		return new(N(1), N(2), N(3), N(4), w.Length > 6 && w[5] == "fall" ? N(6) : 0);
	}

	public double At(double t, double hold)
	{
		var held = Math.Min(t, hold);
		var level = held < Attack ? held / Attack
			: held < Attack + Decay ? Math.Pow(Math.Max(Sustain, 1e-3), (held - Attack) / Decay)
			: Sustain * (Fall > 0 ? Math.Pow(10, -3 * (held - Attack - Decay) / Fall) : 1);
		return t <= hold ? level : level * Math.Exp(-5 * (t - hold) / Math.Max(Release, 1e-3));
	}
}
