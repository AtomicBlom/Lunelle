using System.Globalization;
using System.Net;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using BinaryVibrance.Lunelle.Chip;
using BinaryVibrance.Sirrow;

namespace Analysis.Fit;

/// <summary>A finalist played through Lunelle itself at the target's notes, and judged again from that: its structure in
/// words, the fast path's cost (NaN where it had none), and its brightness against the target's from Lunelle.</summary>
public sealed record Heard(string Label, string Structure, double FastCost, JsonObject Patch, double[][] Audio, double FullCost, double EnvelopeErrorDb, double BrightnessOff, double[] Bands)
{
	/// <summary>The most any note has between its harmonics, in dB against them, and how far that's over the reference's.</summary>
	public (double Db, double Over) Noise { get; init; }

	/// <summary>The furthest a note's loudness is from where the reference has it among the others, in dB. Not in the cost:
	/// recordings are often levelled.</summary>
	public double LoudnessOffDb { get; init; }

	/// <summary>Each note's own cost.</summary>
	public double[] Costs { get; init; } = [];

	/// <summary>2 where it repeats every two of the note's periods.</summary>
	public int Step { get; init; } = 1;

	/// <summary>The rate of <see cref="Audio"/>.</summary>
	public int Rate { get; init; } = Listen.Rate;

	/// <summary>The patch as it is, where <see cref="Audio"/> is it through a stage.</summary>
	public double[][]? Clean { get; init; }

	public int Operators => Patch["operators"]!.AsArray().Count;

	/// <summary>How many things there are to turn: the operators, each mode of the ones that ring, and the filter.</summary>
	public int Parts => Patch["operators"]!.AsArray().Sum(o => Math.Max(1, (o!["modes"] as JsonArray)?.Count ?? 1)) + (Patch["filter"] is null ? 0 : 1);

	/// <summary>One harmonic wave, not operators.</summary>
	public bool Harmonic => Patch["operators"]!.AsArray().Any(o => (string?)o!["kind"] == "harmonics");
}

/// <summary>Renders finalists through Lunelle, checks the fast path's verdict against the real thing, and writes the listening page.</summary>
public static class Listen
{
	public const int Rate = 48000;

	public static double[] Render(JsonObject patch, double midi, double hold, double seconds, double velocity = 1)
	{
		using var session = new OfflineSession(Rate);
		var chip = new SynthChip(new ChipOptions { Voices = 4 });
		session.Engine.Play(chip);
		var instrument = chip.AddInstrument(PatchFile.Load(patch.ToJsonString()));
		session.RenderSeconds(0.01);
		session.Clear();
		chip.Play(instrument, (float)midi, (float)velocity, seconds: (float)hold);
		session.RenderSeconds(seconds);
		return [.. session.Left().Select(v => (double)v)];
	}

	/// <summary>Where the loudest note of a fitted patch peaks.</summary>
	public const double Peak = 0.5;

	/// <summary>
	/// The patch with the gain that has its loudest note peak at <see cref="Peak"/>. The search hears a tone's shape and
	/// not its level, so without this one patch comes out a whisper and the next past full scale, where the mixer clips it.
	/// </summary>
	public static JsonObject Levelled(JsonObject patch, Target target)
	{
		// Every pitch as hard as it goes, whatever the target's notes are played at, and far down, so nothing clips while it's measured
		const double down = -40;
		patch["gain"] = down;
		var peak = target.Notes.Select(n => n.Midi).Distinct().Max(m => Render(patch, m, target.HoldSeconds, 1).Max(Math.Abs));
		if (peak > 0)
			patch["gain"] = Math.Round(down + 20 * Math.Log10(Peak / peak), 1);
		else
			patch.Remove("gain");
		return patch;
	}

	/// <summary>The share of an operator's level its envelope leaves over the stretch a note's tone is read from, as Lunelle plays it.</summary>
	public static double LevelLeft(string envelope, double hold)
	{
		double Power(string under)
		{
			var x = Render(new JsonObject
			{
				["format"] = "lunelle-patch/2",
				["operators"] = new JsonArray(new JsonObject { ["name"] = "tone", ["kind"] = "sine", ["envelope"] = under, ["level"] = 1 }),
				["out"] = new JsonArray(new JsonObject { ["op"] = "tone" }),
			}, 69, hold, 0.5);
			return Harmonics.FromAudio(x, Rate, 440, Rate / 10, 1, 1000).Power[1];
		}
		return Math.Sqrt(Power(envelope) / Power("gate"));
	}

	/// <summary>The level in dB over frames of 10 ms or two periods, whichever is longer (a low note's level ripples
	/// within its period), relative to its peak, floored at −60.</summary>
	public static double[] Envelope(double[] x, int rate, double seconds, double f0)
	{
		var hop = Math.Max(rate / 100, (int)Math.Ceiling(2 * rate / f0));
		var frames = Math.Min(x.Length / hop, (int)(seconds * rate / hop));
		var db = new double[frames];
		for (var f = 0; f < frames; f++)
		{
			double p = 0;
			for (var i = 0; i < hop; i++)
				p += x[f * hop + i] * x[f * hop + i];
			db[f] = 10 * Math.Log10(p / hop + 1e-20);
		}
		var max = db.Max();
		return [.. db.Select(v => Math.Max(v - max, -60))];
	}

	public static Heard Hear(string label, Scored s, Target target, bool snesStage = false) =>
		Hear(label, Levelled(target.Motion.Onto(s.Genome.ToPatch(s.Unit, $"{target.About}: {s.Genome}{s.Genome.KeysText(s.Unit)}", target.HeardEnvelope, target.ModulatorEnvelope)), target),
			s.Genome + s.Genome.KeysText(s.Unit), s.Cost, s.Genome.HasHalf ? 2 : 1, target, snesStage);

	/// <summary>A played note's steady tone, at the harmonics the reference's note has.</summary>
	public static Harmonics ToneOf(double[] x, int rate, TargetNote note, int step) =>
		Harmonics.FromAudio(x, rate, Pitch.Hz(note.Midi) / step, rate / 10, (note.Tone.Power.Length - 1) * step, double.MaxValue) with { F0 = note.Tone.F0 / step, Step = step };

	/// <summary>How far one tone's bands are from another's, the RMS in dB over those either is heard in.</summary>
	public static double BandsOff(double[] bands, double[] wanted)
	{
		double sq = 0;
		var counted = 0;
		for (var b = 0; b < Ear.Bands; b++)
		{
			if (bands[b] <= -50 && wanted[b] <= -50)
				continue;
			sq += (bands[b] - wanted[b]) * (bands[b] - wanted[b]);
			counted++;
		}
		return counted > 0 ? Math.Sqrt(sq / counted) : 0;
	}

	/// <summary>Any patch, judged as a genome's is: <paramref name="step"/> 2 where it repeats every two of the note's periods.
	/// With <paramref name="snesStage"/>, it's judged as a SNES would play it.</summary>
	public static Heard Hear(string label, JsonObject patch, string structure, double fastCost, int step, Target target, bool snesStage = false)
	{
		var audio = new double[target.Notes.Length][];
		var clean = snesStage ? new double[target.Notes.Length][] : null;
		var rate = snesStage ? SnesStage.Rate : Rate;
		double env = 0, bright = 0;
		var costs = new double[target.Notes.Length];
		(double Db, double Over) noise = (Fit.Noise.Floor, 0);
		var loud = new double[target.Notes.Length];
		var own = new double[target.Notes.Length];
		double[] middleBands = [];
		for (var n = 0; n < target.Notes.Length; n++)
		{
			var note = target.Notes[n];
			audio[n] = Render(patch, note.Midi, target.HoldSeconds, 1.0, note.Velocity);
			var f0 = 440 * Math.Pow(2, (note.Midi - 69) / 12);
			StagedNote? staged = null;
			if (clean is not null)
			{
				clean[n] = audio[n];
				staged = new StagedNote(note);
				costs[n] += staged.Overshoot(ToneOf(clean[n], Rate, note, step));
				var slower = staged.Slower;
				var given = slower == 1 ? clean[n]
					: Render(Slowed(patch, slower), note.Midi - 12 * Math.Log2(slower), target.HoldSeconds * slower, slower, note.Velocity);
				audio[n] = SnesStage.Through(given, Rate * slower, note.SampleRate!.Value);
			}
			var tone = ToneOf(audio[n], rate, note, step);
			tone = staged?.Heard(tone) ?? tone;
			var (wanted, centre) = staged is null ? (note.Bands, note.Centre) : (staged.Bands, staged.Centre);
			var bands = Ear.BandLevels(tone);
			if (n == target.Notes.Length / 2)
				middleBands = bands;
			var off = Ear.Centre(tone) - centre;
			// A struck note is judged as it dies, and one whose attack is there as it comes in, not by one stretch. The SNES stage has its own bands, so there it isn't
			var bandsOff = target.Read is { } at && !snesStage ? note.Moments(target.MaxHz, at).Off(Moments.Of(audio[n], rate, target.MaxHz, at)) : BandsOff(bands, wanted);
			costs[n] += bandsOff / 6 + 2 * Math.Abs(off);
			bright += off;
			var db = Fit.Noise.Between(audio[n], rate, f0 / step, rate / 10);
			// A held note's noise is wanted as much as it's unwanted. A struck one's is in its moments: a tone that falls fast,
			// or a bar's own overtone, is off the harmonics without being noise. On the SNES stage only too much is charged for
			var over = target.Struck && !snesStage ? 0 : Fit.Noise.Charge(db, note.NoiseDb);
			costs[n] += target.Struck && !snesStage ? 0 : snesStage ? over
				: Breath.Weight * note.Breath(target.MaxHz).Off(Breath.Of(audio[n], rate, f0 / step, rate / 10, target.MaxHz).Db) / 6;
			noise = (Math.Max(noise.Db, db), Math.Max(noise.Over, 6 * over));
			own[n] = Level(audio[n], rate);
			loud[n] = own[n] - Level(note.Audio, note.Rate);
			var a = Envelope(audio[n], rate, 1.0, note.Tone.F0);
			var r = Envelope(note.Audio, note.Rate, 1.0, note.Tone.F0);
			double e = 0;
			var m = 0;
			for (var f = 0; f < Math.Min(a.Length, r.Length); f++)
				if (a[f] > -60 || r[f] > -60)
				{
					e += (a[f] - r[f]) * (a[f] - r[f]);
					m++;
				}
			env += m > 0 ? Math.Sqrt(e / m) : 0;
		}
		var n0 = target.Notes.Length;
		return new Heard(label, structure, fastCost, patch, audio, OverNotes.Cost(costs) + Dynamics.Charge(target, own, patch["operators"]!.AsArray().Any(o => o!["keyLevel"] is not null)), env / n0, bright / n0, middleBands) { Step = step, Rate = rate, Clean = clean, Noise = noise, Costs = costs, LoudnessOffDb = loud.Max(l => Math.Abs(l - loud.Average())) };
	}

	// A note's level over the stretch its tone is read from, about its middle: a narrow pulse's isn't 0
	internal static double Level(double[] x, int rate)
	{
		var held = x.Skip(rate / 10).Take(rate * 2 / 5).DefaultIfEmpty().ToArray();
		var middle = held.Average();
		return 10 * Math.Log10(held.Average(v => (v - middle) * (v - middle)) + 1e-12);
	}

	// A patch to be played so many times lower and slower, then sped back up: its envelopes longer, and its levels as they are at the note it's for
	private static JsonObject Slowed(JsonObject patch, int times)
	{
		var slow = patch.DeepClone().AsObject();
		foreach (var op in slow["operators"]!.AsArray())
		{
			if ((double?)op!["keyLevel"] is { } key)
				op["level"] = ((double?)op["level"] ?? 1) * Math.Pow(10, key * Math.Log2(times) / 20);
			if ((string?)op!["envelope"] is { } envelope && envelope.Split(' ') is ["adsr", ..] words)
			{
				for (var i = 1; i < words.Length; i++)
					if (i is 1 or 2 or 4 || words[i - 1] is "fall" or "delay")
						words[i] = (double.Parse(words[i], CultureInfo.InvariantCulture) * times).ToString("0.######", CultureInfo.InvariantCulture);
				op["envelope"] = string.Join(' ', words);
			}
		}
		if (slow["filter"] is JsonObject filter)
			filter["cutoff"] = (double)filter["cutoff"]! * Math.Pow(times, ((double?)filter["keyTrack"] ?? 0) - 1);
		foreach (var waver in new[] { "vibrato", "tremolo" })
			if (slow[waver] is JsonObject w)
				w["rate"] = (double)w["rate"]! / times;
		return slow;
	}

	private static void WriteWav(string path, double[] x, int rate)
	{
		var peak = Math.Max(1e-9, x.Max(Math.Abs));
		var scale = Math.Min(1.0, 0.9 / peak);
		Wav.WriteSample(path, [.. x.Select(v => (short)Math.Clamp(Math.Round(v * scale * 32767), -32768, 32767))], -1, null, rate);
	}

	private static string Name(double midi)
	{
		string[] names = ["C", "C#", "D", "D#", "E", "F", "F#", "G", "G#", "A", "A#", "B"];
		var n = (int)Math.Round(midi);
		return $"{names[((n % 12) + 12) % 12]}{n / 12 - 1}";
	}

	private static string Bars(double[] reference, double[] candidate)
	{
		const int w = 420, h = 90;
		string Line(double[] b, string colour) => $"<polyline fill='none' stroke='{colour}' stroke-width='2' points='"
			+ string.Join(" ", b.Select((v, i) => $"{i * w / (double)(Ear.Bands - 1):0.0},{-v / 50 * h:0.0}")) + "'/>";
		return $"<svg width='{w}' height='{h + 4}' viewBox='0 -2 {w} {h + 4}'>{Line(reference, "#999")}{Line(candidate, "#2a7")}</svg>";
	}

	public static void Page(string outDir, Target target, IReadOnlyList<Heard> heard, string summary, Heard? chosen = null, Func<Heard, double>? weighed = null)
	{
		var wav = Path.Combine(outDir, "wav");
		var patches = Path.Combine(outDir, "patches");
		Directory.CreateDirectory(wav);
		Directory.CreateDirectory(patches);
		var indented = new JsonSerializerOptions { WriteIndented = true };
		for (var n = 0; n < target.Notes.Length; n++)
			WriteWav(Path.Combine(wav, $"reference-{n}.wav"), target.Notes[n].Audio, target.Notes[n].Rate);
		foreach (var h in heard)
		{
			File.WriteAllText(Path.Combine(patches, $"{h.Label}.patch.json"), h.Patch.ToJsonString(indented));
			for (var n = 0; n < h.Audio.Length; n++)
				{
					WriteWav(Path.Combine(wav, $"{h.Label}-{n}.wav"), h.Audio[n], h.Rate);
					if (h.Clean is { } clean)
						WriteWav(Path.Combine(wav, $"{h.Label}-{n}-clean.wav"), clean[n], Rate);
				}
		}
		var sb = new StringBuilder();
		sb.Append("<!DOCTYPE html><meta charset='utf-8'><title>Fit: ").Append(WebUtility.HtmlEncode(target.Name)).Append("</title>");
		sb.Append("<style>body{font:14px system-ui;margin:24px;background:#fafafa}table{border-collapse:collapse}td,th{padding:6px 8px;border-bottom:1px solid #ddd;vertical-align:middle;text-align:left}audio{width:150px;height:28px}code{font-size:12px}.n{text-align:right}.chosen{background:#e6f5ec}</style>");
		sb.Append("<h1>").Append(WebUtility.HtmlEncode(target.Name)).Append("</h1><p>").Append(WebUtility.HtmlEncode(summary)).Append("</p>");
		sb.Append("<p>Envelope: <code>").Append(target.HeardEnvelope).Append("</code>").Append(target.Motion.Still ? "" : $", {target.Motion}").Append(". Cost: band error (6 dB = 1) plus brightness (half an ERB = 1), over the notes by their root mean square, which one bad note raises more than an average, and noise between the harmonics over the reference's (6 dB = 1), with how unevenly loud a patch that follows the keyboard is (6 dB past 3 = 1); ")
			.Append("<b>fast</b> from the one-period path, <b>Lunelle</b> from rendering the patch, <b>weighed</b> with what the choice charges (a little for each operator, a lot for a harmonic wave, whose numbers can't be turned by ear). Envelope error is the level's RMS difference in dB over the first second. Noise is the most any note has over the reference; loud is the furthest any note's loudness is from the reference's, and isn't in the cost. ")
			.Append("The graph is the middle note's ERB bands, reference grey, patch green.")
			.Append(heard.Any(h => h.Clean is not null) ? " Each patch is judged as a SNES would play it, the upper player and the graph; the lower player is the patch itself, which is what's saved." : "").Append("</p>");
		sb.Append("<table><tr><th>patch</th><th>structure</th><th class=n>fast</th><th class=n>Lunelle</th><th class=n>weighed</th><th class=n>env dB</th><th class=n>bright</th><th class=n>noise dB</th><th class=n>loud dB</th><th>bands</th>");
		foreach (var note in target.Notes)
			sb.Append("<th>").Append(Name(note.Midi)).Append(note.Velocity == 1 ? "" : string.Create(CultureInfo.InvariantCulture, $" at {note.Velocity:0.##}")).Append("</th>");
		sb.Append("</tr><tr><td><b>reference</b></td><td></td><td></td><td></td><td></td><td></td><td></td><td></td><td></td><td></td>");
		for (var n = 0; n < target.Notes.Length; n++)
			sb.Append($"<td><audio controls preload=none src='wav/reference-{n}.wav'></audio></td>");
		sb.Append("</tr>");
		var middle = target.Notes[target.Notes.Length / 2].Bands;
		foreach (var h in heard)
		{
			sb.Append(CultureInfo.InvariantCulture, $"<tr{(h == chosen ? " class=chosen" : "")}><td><a href='patches/{h.Label}.patch.json'>{h.Label}</a>{(h == chosen ? " <b>chosen</b>" : h.Harmonic ? " (fallback)" : "")}</td><td><code>{WebUtility.HtmlEncode(h.Structure)}</code></td>");
			sb.Append(CultureInfo.InvariantCulture, $"<td class=n>{(double.IsNaN(h.FastCost) ? "–" : h.FastCost.ToString("0.000", CultureInfo.InvariantCulture))}</td><td class=n>{h.FullCost:0.000}</td><td class=n>{(weighed is null ? "–" : weighed(h).ToString("0.000", CultureInfo.InvariantCulture))}</td><td class=n>{h.EnvelopeErrorDb:0.0}</td><td class=n>{h.BrightnessOff:+0.00;-0.00}</td><td class=n>{(h.Noise.Over > 0 ? $"+{h.Noise.Over:0}" : "")}</td><td class=n>{h.LoudnessOffDb:0}</td><td>{Bars(middle, h.Bands)}</td>");
			for (var n = 0; n < h.Audio.Length; n++)
				sb.Append($"<td><audio controls preload=none src='wav/{h.Label}-{n}.wav'></audio>{(h.Clean is null ? "" : $"<br><audio controls preload=none src='wav/{h.Label}-{n}-clean.wav'></audio>")}<br><small>{(n < h.Costs.Length ? h.Costs[n].ToString("0.00", CultureInfo.InvariantCulture) : "")}</small></td>");
			sb.Append("</tr>");
		}
		sb.Append("</table>");
		File.WriteAllText(Path.Combine(outDir, "index.html"), sb.ToString());
	}
}
