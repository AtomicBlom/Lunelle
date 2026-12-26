using System.Collections.Concurrent;
using System.Globalization;
using System.Numerics;
using System.Text.Json.Nodes;
using BinaryVibrance.Lunelle.Chip;

namespace Analysis.Fit;

/// <summary>
/// Noise put to a patch that has been fitted already: a breath or a bow under a held one, a knock at the front of a struck
/// one. Noise adds to a tone without changing it, so it needs no search beside it: what the patch lacks is worked out from
/// how it was heard, a noise operator is tuned to it by sums, and the patch is heard again with it.
/// </summary>
public static class NoiseFit
{
	/// <summary>A noise's colour: white, pink, or white ringing one broad fixed resonance.</summary>
	public enum Colour { White, Pink, Body }

	// Lunelle's own noise at level 1, as power a bin over the window's: by band, from two seconds of it
	private static readonly ConcurrentDictionary<bool, double[]> Colours = new();

	private static double[] Density(bool pink) => Colours.GetOrAdd(pink, static pink =>
	{
		const int n = 4096;
		var x = Listen.Render(new JsonObject
		{
			["format"] = "lunelle-patch/2",
			["operators"] = new JsonArray(Operator(pink, "gate", 1, 0)),
			["out"] = new JsonArray(new JsonObject { ["op"] = "noise" }),
			["gain"] = -20,
		}, 60, 3, 2.2);
		var sum = new double[Ear.Bands];
		var count = new int[Ear.Bands];
		for (var from = 4800; from + n <= x.Length; from += n / 2)
		{
			var buf = new Complex[n];
			double window = 0;
			for (var i = 0; i < n; i++)
			{
				var w = Moments.Shape((i + 0.5) / n);
				window += w * w;
				buf[i] = x[from + i] * w;
			}
			RenderCompare.Fft(buf);
			for (var i = 2; i < n / 2; i++)
			{
				var b = (int)Ear.ErbRate(i * (double)Listen.Rate / n);
				if (b >= Ear.Bands)
					break;
				sum[b] += buf[i].Magnitude * buf[i].Magnitude / window * 100;
				count[b]++;
			}
		}
		// The lowest bands are narrower than a bin
		for (var b = Ear.Bands - 2; b >= 0; b--)
			if (count[b] == 0)
				(sum[b], count[b]) = (sum[b + 1], count[b + 1]);
		return [.. sum.Select((s, b) => s / Math.Max(1, count[b]))];
	});

	private static JsonObject Operator(bool pink, string envelope, double level, double keyLevel, double follows = 0)
	{
		var o = new JsonObject { ["name"] = "noise", ["kind"] = "noise", ["envelope"] = envelope, ["level"] = Math.Round(level, 7) };
		if (pink)
			o["pink"] = true;
		if (keyLevel != 0)
			o["keyLevel"] = keyLevel;
		if (follows > 0)
			o["velocity"] = follows;
		return o;
	}

	private static double Hz(double erb) => (Math.Pow(10, erb / 21.4) - 1) / 0.00437;

	/// <summary>The power one of Lunelle's resonances passes, by its frequency and the seconds it rings.</summary>
	public static double Ring(double hz, double centre, double seconds)
	{
		var r = Math.Exp(-6.9078 / (Math.Max(seconds, 1e-4) * Listen.Rate));
		var w = 2 * Math.PI * centre / Listen.Rate;
		var z = Complex.FromPolarCoordinates(1, -2 * Math.PI * hz / Listen.Rate);
		var h = Math.Sin(w) / (1 - 2 * r * Math.Cos(w) * z + r * r * z * z);
		return h.Magnitude * h.Magnitude;
	}

	/// <summary>The numbers of a noise, all 0–1 for the search: its level and how that follows the keyboard, a knock's decay, a body's place and ring.</summary>
	private readonly record struct Shape(Colour Colour, bool Struck, bool Keyboard, bool Dynamic)
	{
		public int Dims => 1 + (Keyboard ? 1 : 0) + (Struck ? 1 : 0) + (Dynamic ? 1 : 0) + (Colour == Colour.Body ? 2 : 0);
		/// <summary>Its level in dB against the patch's own.</summary>
		public double Level(double[] u) => -80 + 90 * u[0];
		public double KeyLevel(double[] u) => Keyboard ? Math.Round(-12 + 24 * u[1], 1) : 0;
		/// <summary>A knock is over in a third of a second at the most: longer, it's a hiss under the note.</summary>
		public double Decay(double[] u) => 0.01 * Math.Pow(30, u[Keyboard ? 2 : 1]);
		/// <summary>How far it follows the velocity past what the patch does, 0 to 1: a harder strike knocks more.</summary>
		public double Follows(double[] u) => Dynamic ? Math.Round(u[1 + (Keyboard ? 1 : 0) + (Struck ? 1 : 0)], 3) : 0;
		public double BodyHz(double[] u) => 200 * Math.Pow(50, u[^2]);
		public double BodyRing(double[] u) => 0.0002 * Math.Pow(25, u[^1]);
		public double[] Start => [0.45, .. Keyboard ? [0.5] : Array.Empty<double>(), .. Struck ? [0.4] : Array.Empty<double>(), .. Dynamic ? [Genome.VelocityStart] : Array.Empty<double>(), .. Colour == Colour.Body ? [0.6, 0.35] : Array.Empty<double>()];
	}

	/// <summary>The patch with each colour of noise that makes it nearer by the sums, heard through Lunelle.</summary>
	public static List<Heard> Add(Heard heard, Target target, int seed)
	{
		var notes = target.Notes;
		var keyboard = notes.Select(n => Math.Round(n.Midi)).Distinct().Count() > 1;
		var pivot = notes[notes.Length / 2].Midi;
		var gain = Math.Pow(10, Number(heard.Patch["gain"], 0) / 20);
		var from = Listen.Rate / 10;
		var step = heard.Step;
		var held = notes.Select((n, i) => Breath.Of(heard.Audio[i], Listen.Rate, Pitch.Hz(n.Midi) / step, from, target.MaxHz)).ToArray();
		var tones = notes.Select((n, i) => Listen.ToneOf(heard.Audio[i], Listen.Rate, n, step)).ToArray();
		var moments = notes.Select((n, i) => Moments.Of(heard.Audio[i], Listen.Rate, target.MaxHz, target.Read)).ToArray();
		// The patch's own loudness, as it would be at full velocity: a noise's level is against it
		var own = Math.Sqrt(heard.Audio.Select((x, i) => x.Take(Listen.Rate / 2).Average(v => v * v) / Math.Pow(notes[i].Velocity, 4)).Average());
		if (own <= 0)
			return [];
		// A breath comes in as the patch does: by the envelope of the first operator heard
		var first = (string?)heard.Patch["out"]![0]!["op"];
		var comesIn = (string?)heard.Patch["operators"]!.AsArray().First(o => (string?)o!["name"] == first)!["envelope"] ?? target.HeardEnvelope;
		var breath = Fit.Shape.Of(comesIn);
		var filter = notes.Select(n => Filter(heard.Patch, n.Midi, n.Velocity)).ToArray();

		double Cost(Shape shape, double[]? u)
		{
			Span<double> costs = stackalloc double[notes.Length];
			var density = Density(shape.Colour == Colour.Pink);
			var envelope = u is not null && shape.Struck ? new Fit.Shape(0.0005, shape.Decay(u), 0, 0) : breath;
			for (var i = 0; i < notes.Length; i++)
			{
				var note = notes[i];
				// The noise's power a bin in each band, over the window's
				var noise = new double[Ear.Bands];
				if (u is not null)
				{
					var level = own * Math.Pow(10, (shape.Level(u) + shape.KeyLevel(u) * (note.Midi - pivot) / 12) / 20)
						* note.Velocity * note.Velocity * Dynamics.Level(shape.Follows(u), note.Velocity);
					for (var b = 0; b < Ear.Bands; b++)
					{
						var hz = Hz(b + 0.5);
						noise[b] = hz > target.MaxHz ? 0 : level * level * density[b] * (filter[i]?.Power(hz, Listen.Rate) ?? 1)
							* (shape.Colour == Colour.Body ? Ring(hz, shape.BodyHz(u), shape.BodyRing(u)) : 1);
					}
				}
				// How much of it is left by the stretch the tone is read from
				var left = Left(envelope, 0.1, held[i].Window / Listen.Rate / 0.375);
				var tone = tones[i];
				var power = (double[])tone.Power.Clone();
				for (var k = 1; k < power.Length; k++)
					if ((int)Ear.ErbRate(k * tone.F0) is var b && b < Ear.Bands)
						power[k] += noise[b] * held[i].Window * left * tone.F0 / held[i].BinHz;
				tone = tone with { Power = power };
				costs[i] = 2 * Math.Abs(Ear.Centre(tone) - note.Centre);
				if (target.Read is { } at)
				{
					var by = new double[at.Length][];
					for (var m = 0; m < by.Length; m++)
					{
						by[m] = (double[])(moments[i].Power[m] ?? new double[Ear.Bands]).Clone();
						var still = Left(envelope, at[m], Moments.Window) * 0.375 * Moments.Window * Listen.Rate;
						for (var b = 0; b < Ear.Bands; b++)
							by[m][b] += noise[b] * still * (Hz(b + 1) - Hz(b)) / Moments.BinHz(Listen.Rate);
					}
					costs[i] += note.Moments(target.MaxHz, at).Off(new Moments(by)) / 6;
				}
				else
					costs[i] += Listen.BandsOff(Ear.BandLevels(tone), note.Bands) / 6;
				if (!target.Struck)
				{
					double added = 0;
					var with = new double[Ear.Bands];
					for (var b = 0; b < Ear.Bands; b++)
					{
						with[b] = noise[b] * held[i].Window * (Hz(b + 1) - Hz(b)) / held[i].BinHz;
						added += with[b];
					}
					for (var b = 0; b < Ear.Bands; b++)
						with[b] = 10 * Math.Log10((Math.Pow(10, held[i].Db[b] / 10) * held[i].Total + with[b]) / (held[i].Total + added) + 1e-12);
					costs[i] += Breath.Weight * note.Breath(target.MaxHz).Off(with) / 6;
				}
			}
			return OverNotes.Cost(costs);
		}

		var without = Cost(new(Colour.White, target.Struck, keyboard, target.Dynamic), null);
		return [.. Enum.GetValues<Colour>().AsParallel().Select(colour =>
		{
			var shape = new Shape(colour, target.Struck, keyboard, target.Dynamic);
			var (u, cost) = Enumerable.Range(0, 2).Select(k => Cmaes.Minimize(v => Cost(shape, v), shape.Start, 0.15 + 0.1 * k, 200 * shape.Dims, new Random(seed + 10 * (int)colour + k))).MinBy(r => r.Cost);
			// Less gained than an operator is charged, and it isn't worth hearing
			if (cost > without - 0.02)
				return null;
			var key = shape.KeyLevel(u);
			var level = own / gain * Math.Pow(10, (shape.Level(u) + key * (60 - pivot) / 12) / 20);
			var patch = heard.Patch.DeepClone().AsObject();
			var ops = patch["operators"]!.AsArray();
			ops.Add((JsonNode)Operator(colour == Colour.Pink, shape.Struck ? $"decay {F(shape.Decay(u))}" : comesIn, level, key, shape.Follows(u)));
			if (colour == Colour.Body)
				ops.Add((JsonNode)new JsonObject
				{
					["name"] = "noiseBody", ["kind"] = "modes",
					["modes"] = new JsonArray($"fixed {F(Math.Round(shape.BodyHz(u)))} {F(shape.BodyRing(u))}"), ["drivenBy"] = new JsonArray("noise"),
				});
			patch["out"]!.AsArray().Add((JsonNode)new JsonObject { ["op"] = colour == Colour.Body ? "noiseBody" : "noise" });
			var words = (shape.Struck ? "a knock of " : "a breath of ") + (colour switch { Colour.White => "white noise", Colour.Pink => "pink noise", _ => $"noise about {shape.BodyHz(u):0} Hz" });
			patch["about"] = $"{(string?)patch["about"]}, with {words}";
			return Listen.Hear($"{heard.Label}+{colour.ToString().ToLowerInvariant()}", Listen.Levelled(patch, target), $"{heard.Structure}, with {words}", cost, step, target);
		}).Where(h => h is not null).Select(h => h!)];

		static string F(double v) => v.ToString("0.#####", CultureInfo.InvariantCulture);
	}

	// The share of a noise's power its envelope leaves over a stretch
	private static double Left(Fit.Shape envelope, double from, double seconds) => envelope.Over(from, seconds) is var l ? l * l : 0;

	// A patch's filter at a note, from its file
	private static FilterNow? Filter(JsonObject patch, double midi, double velocity)
	{
		if (patch["filter"] is not JsonObject f)
			return null;
		var kind = Enum.Parse<FilterKind>((string)f["kind"]!, true);
		return new(kind, Number(f["cutoff"], 0) * Math.Pow(2, Number(f["keyTrack"], 0) * (midi - 60) / 12 + 4 * Number(f["velocity"], 0) * (velocity - 1)), Number(f["q"], 0.7));
	}

	// A patch read from a file has its numbers as text, and one made here has whichever kind it was given
	private static double Number(JsonNode? n, double otherwise) => n is null ? otherwise : double.Parse(n.ToJsonString(), CultureInfo.InvariantCulture);
}
