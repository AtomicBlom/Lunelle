using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Analysis.Fit;

/// <summary>One note of a target: its reference audio and steady tone, and what the fast path plays it at.</summary>
public sealed class TargetNote
{
	public required double Midi { get; init; }
	public required double[] Audio { get; init; }
	public required int Rate { get; init; }
	public required Harmonics Tone { get; init; }

	/// <summary>How hard it was played, over 0 to 1.</summary>
	public double Velocity { get; init; } = 1;

	/// <summary>The rate the frames of the sample behind this note pass at, in hertz, where there is one and it's known: what a
	/// console's stage (<see cref="SnesStage"/>) plays a patch at.</summary>
	public double? SampleRate { get; init; }

	public double[] Bands { get; private set; } = [];
	public double Centre { get; private set; }

	/// <summary>What's between its harmonics, in dB against them (<see cref="Noise"/>): breath, bow, room.</summary>
	public double NoiseDb { get; private set; }
	public int Period { get; private set; }

	public void Prepare()
	{
		Bands = Ear.BandLevels(Tone);
		Centre = Ear.Centre(Tone);
		NoiseDb = Noise.Between(Audio, Rate, Pitch.Hz(Midi), Rate / 10, tune: true);
		Period = FastPath.Snap(Tone.F0).Period;
	}

	/// <summary>Its tone as it dies, or as it comes in.</summary>
	public Moments Moments(double maxHz, double[]? at = null) => _moments ??= Fit.Moments.Of(Audio, Rate, maxHz, at);

	private Moments? _moments;

	/// <summary>The noise under it, band by band.</summary>
	public Breath Breath(double maxHz) => _breath ??= Fit.Breath.Of(Audio, Rate, Tone.F0, Rate / 10, maxHz);

	private Breath? _breath;

	/// <summary>A note heard from its start at pitch <paramref name="midi"/>, or null where it's silent: no tone to fit.</summary>
	public static TargetNote? From(double[] audio, int rate, double midi, double maxHz, double? sampleRate = null, double velocity = 1)
	{
		var tone = Harmonics.FromAudio(audio, rate, Pitch.Hz(midi), rate / 10, 60, maxHz);
		if (tone.Power.Skip(1).Sum() <= 1e-12)
			return null;
		var n = new TargetNote { Midi = midi, Audio = audio, Rate = rate, Tone = tone, SampleRate = sampleRate, Velocity = velocity };
		n.Prepare();
		return n;
	}
}

/// <summary>A sampled voice's loop: its samples, and its fundamental's period in them.</summary>
public sealed record LoopWave(double[] Samples, double Period);

/// <summary>
/// What a fit aims at: a voice at the notes it plays, with the envelope it's known to have. It comes from a recording, a
/// looped sample, a SoundFont's instrument (<see cref="Sources"/>), or a target file (<c>fit-target/1</c>), which is how
/// a tool that reads some other format hands a voice to the fitter.
/// </summary>
public sealed class Target
{
	public const string Format = "fit-target/1";

	public required string Name { get; init; }
	public required TargetNote[] Notes { get; init; }
	public required double MaxHz { get; init; }
	public required string HeardEnvelope { get; init; }
	public required string ModulatorEnvelope { get; init; }
	public double HoldSeconds { get; init; } = 0.6;
	public string About { get; init; } = "";

	/// <summary>Whether it's struck or plucked: its envelope falls to nothing while it's held.</summary>
	public bool Struck => HeardEnvelope.Split(' ') is ["decay", ..] || (HeardEnvelope.Split(' ') is ["adsr", _, _, var sustain, ..] && double.Parse(sustain, CultureInfo.InvariantCulture) == 0);

	/// <summary>
	/// How long its notes take to come in, for a held target whose recordings have their attacks: the middle one's time to
	/// come within a decibel of its held level. 0 where most of them start as loud as they go on, their attacks cut off.
	/// </summary>
	public double? Attack => _attack ??= Struck ? double.NaN : AttackOf(Notes);

	private double? _attack;

	/// <summary>Whether there's an attack to fit.</summary>
	public bool ComesIn => Attack is double.NaN ? false : Attack > 0;

	private static double AttackOf(TargetNote[] notes)
	{
		var each = notes.Select(n =>
		{
			var hop = (int)(Math.Max(0.02, 2 / n.Tone.F0) * n.Rate);
			double Db(int from) => 10 * Math.Log10(n.Audio.Skip(from).Take(hop).DefaultIfEmpty().Average(v => v * v) + 1e-14);
			var held = 10 * Math.Log10(n.Audio.Skip(n.Rate / 4).Take(n.Rate / 2).DefaultIfEmpty().Average(v => v * v) + 1e-14);
			if (Db(0) > held - 9)
				return 0.0;
			var at = 0;
			while (at < n.Rate / 2 && Db(at) < held - 1)
				at += n.Rate / 200;
			return (at + hop / 2.0) / n.Rate;
		}).Order().ToArray();
		return each.Count(a => a > 0) * 2 > each.Length ? each[each.Length / 2] : 0;
	}

	/// <summary>The moments its notes are judged at, or null for one steady stretch.</summary>
	public double[]? Read => Struck ? Fit.Moments.Dying : ComesIn ? Fit.Moments.Coming : null;

	/// <summary>What of the envelopes a search has to find.</summary>
	public Timing? Timing => Struck ? new(true, Shape.Of(HeardEnvelope), Shape.Of(ModulatorEnvelope))
		: ComesIn ? new(false, Shape.Of(HeardEnvelope) with { Attack = Attack!.Value }, Shape.Of(ModulatorEnvelope) with { Attack = Attack!.Value }) : null;

	/// <summary>Whether its notes are played at more than one velocity, so how a patch follows it can be found.</summary>
	public bool Dynamic => Notes.Any(n => n.Velocity != Notes[0].Velocity);

	/// <summary>Its notes by how hard they're played, and each pitch's softest and loudest, by their places.</summary>
	public int[][] PlayedAlike => _alike ??= Dynamics.Alike(Notes);
	public (int Soft, int Loud)[] SoftAndLoud => _pairs ??= Dynamics.Pairs(Notes);

	private int[][]? _alike;
	private (int, int)[]? _pairs;

	/// <summary>
	/// How far its soft notes are under its loud ones, in dB, or null where it has none at both or their recordings have been
	/// levelled: where soft is nearly as loud as loud, its loudness says nothing.
	/// </summary>
	public double? LoudnessStep => (_step ??= Dynamics.Step(SoftAndLoud, [.. Notes.Select(n => Listen.Level(n.Audio, n.Rate))])) is >= 3 and var step ? step : null;

	private double? _step;

	/// <summary>The vibrato and tremolo its notes share, which every patch gets.</summary>
	public Motion Motion => _motion ??= Motion.Of(Notes);

	private Motion? _motion;

	/// <summary>The sample's loop, where it has one: its harmonics can be read off it exactly.</summary>
	public LoopWave? Loop { get; init; }

	/// <summary>An envelope's modulators: its attack and release, held open between, so the tone they make stays steady.</summary>
	public static string ModulatorsOf(string envelope) =>
		envelope.Split(' ') is ["adsr", var a, _, _, var r, ..] ? $"adsr {a} 0 1 {r}" : envelope;

	/// <summary>Writes the target's file at <paramref name="path"/>, its audio as WAVs beside it.</summary>
	public void Save(string path)
	{
		var dir = Path.GetDirectoryName(Path.GetFullPath(path))!;
		Directory.CreateDirectory(dir);
		var stem = Path.GetFileName(path).Split('.')[0];
		var notes = new JsonArray();
		for (var i = 0; i < Notes.Length; i++)
		{
			var wav = $"{stem}-note-{i}.wav";
			Wav.Write(Path.Combine(dir, wav), Notes[i].Audio, Notes[i].Rate);
			var note = new JsonObject { ["midi"] = Notes[i].Midi, ["wav"] = wav };
			if (Notes[i].Velocity != 1)
				note["velocity"] = Notes[i].Velocity;
			if (Notes[i].SampleRate is { } sampleRate)
				note["sampleRate"] = sampleRate;
			notes.Add((JsonNode)note);
		}
		var json = new JsonObject
		{
			["format"] = Format,
			["name"] = Name,
			["about"] = About,
			["envelope"] = HeardEnvelope,
			["modulatorEnvelope"] = ModulatorEnvelope,
			["hold"] = HoldSeconds,
			["maxHz"] = MaxHz,
			["notes"] = notes,
		};
		if (Loop is { } loop)
		{
			Wav.Write(Path.Combine(dir, $"{stem}-loop.wav"), Scaled(loop.Samples));
			json["loop"] = new JsonObject { ["wav"] = $"{stem}-loop.wav", ["period"] = loop.Period };
		}
		File.WriteAllText(path, json.ToJsonString(new JsonSerializerOptions { WriteIndented = true }));

		// Only the loop's shape is read, so it's written as loud as it goes
		static double[] Scaled(double[] x)
		{
			var top = Math.Max(1e-12, x.Max(Math.Abs));
			return [.. x.Select(v => v / top)];
		}
	}

	public static Target Load(string path)
	{
		var j = JsonNode.Parse(File.ReadAllText(path))!.AsObject();
		if ((string?)j["format"] != Format)
			throw new InvalidDataException($"{path} isn't a target file (\"format\": \"{Format}\")");
		var dir = Path.GetDirectoryName(Path.GetFullPath(path))!;
		var maxHz = (double?)j["maxHz"] ?? 15000;
		var loop = j["loop"] is { } l ? new LoopWave(Wav.Read(Path.Combine(dir, (string)l["wav"]!)).Samples, (double)l["period"]!) : null;
		var notes = new List<TargetNote>();
		foreach (var n in j["notes"]!.AsArray())
		{
			var (audio, rate) = Wav.Read(Path.Combine(dir, (string)n!["wav"]!));
			var midi = (double)n["midi"]!;
			var velocity = (double?)n["velocity"] ?? 1;
			if (velocity is not (> 0 and <= 1))
				throw new InvalidDataException($"{path}: a velocity of {velocity.ToString(CultureInfo.InvariantCulture)}, which isn't over 0 and at most 1");
			// Where the file doesn't say the sample's rate, its loop does: so many frames to a period
			if (TargetNote.From(audio, rate, midi, maxHz, (double?)n["sampleRate"] ?? Pitch.Hz(midi) * loop?.Period, velocity) is { } note)
				notes.Add(note);
		}
		if (notes.Count == 0)
			throw new InvalidDataException($"{path}: every note is silent");
		var envelope = (string)j["envelope"]!;
		return new Target
		{
			Name = (string?)j["name"] ?? Path.GetFileName(path).Split('.')[0],
			About = (string?)j["about"] ?? "",
			Notes = [.. notes.OrderBy(n => n.Midi).ThenBy(n => n.Velocity)],
			MaxHz = maxHz,
			HeardEnvelope = envelope,
			ModulatorEnvelope = (string?)j["modulatorEnvelope"] ?? ModulatorsOf(envelope),
			HoldSeconds = (double?)j["hold"] ?? 0.6,
			Loop = loop,
		};
	}

	public string Describe() => string.Create(CultureInfo.InvariantCulture,
		$"{Name}: notes {string.Join(", ", Notes.Select(n => n.Midi.ToString("0.0", CultureInfo.InvariantCulture) + (n.Velocity == 1 ? "" : string.Create(CultureInfo.InvariantCulture, $" at {n.Velocity:0.##}"))))}, envelope {HeardEnvelope}{(Motion.Still ? "" : $", {Motion}")}{(Struck ? ", struck" : ComesIn ? string.Create(CultureInfo.InvariantCulture, $", coming in over {Attack * 1000:0} ms") : ", its attack not in the recordings")}");
}
