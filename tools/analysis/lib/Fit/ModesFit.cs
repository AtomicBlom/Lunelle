using System.Collections.Concurrent;
using System.Globalization;
using System.Numerics;
using System.Text.Json.Nodes;
using BinaryVibrance.Lunelle.Chip;

namespace Analysis.Fit;

/// <summary>One ringing partial of a note: its frequency against the note's, its level at the strike in dB, and the seconds it takes to fall 60 dB.</summary>
public readonly record struct Partial(double Ratio, double Db, double Decay);

/// <summary>
/// A struck voice as what rings: a tap driving a bank of resonances (Lunelle's <c>modes</c>), each at a ratio, for a time
/// and at a level read off the recordings. Bars and bells have ratios no operator of a search takes, and in every struck or
/// plucked thing the overtones die before the note does. There's no structure to search, so only the numbers are tuned, by a
/// model of the ringing that takes microseconds.
/// </summary>
public static class ModesFit
{
	/// <summary>The driver: the shortest tap Lunelle's envelope makes, half a millisecond up and the same down.</summary>
	private const string Tap = "decay 0.0005";

	/// <summary>A note's partials, the strongest first.</summary>
	public static List<Partial> Partials(TargetNote note, double maxHz)
	{
		const int n = 32768;
		var (x, rate) = (note.Audio, note.Rate);
		var f0 = note.Tone.F0;
		var len = Math.Min(x.Length, (int)(0.4 * rate));
		// Loudest at the strike, or an overtone gone in a tenth of a second is lost under the rest
		var buf = new Complex[n];
		for (var i = 0; i < len; i++)
			buf[i] = x[i] * (0.5 + 0.5 * Math.Cos(Math.PI * i / len));
		RenderCompare.Fft(buf);
		var top = Math.Min(n / 2 - 2, (int)(maxHz * n / rate));
		var db = buf.Take(n / 2).Select(c => 20 * Math.Log10(c.Magnitude + 1e-12)).ToArray();
		var apart = Math.Max(4, (int)(0.3 * f0 * n / rate));
		var floor = db.Take(top).Max() - 45;
		var found = new List<Partial>();
		for (var i = Math.Max(2, (int)(0.8 * f0 * n / rate)); i < top; i++)
		{
			if (db[i] < floor || db[i] < db.AsSpan(Math.Max(1, i - apart), Math.Min(top, i + apart) - Math.Max(1, i - apart) + 1).ToArray().Max())
				continue;
			var (a, c) = (db[i - 1], db[i + 1]);
			var hz = (i + 0.5 * (a - c) / (a - 2 * db[i] + c)) * rate / n;
			if (Falling(x, rate, hz) is { } fall)
				found.Add(new(hz / f0, fall.Db, fall.Decay));
		}
		return [.. found.OrderByDescending(p => p.Db)];
	}

	// A partial's level at the strike and its fall, from a line through its level until it's lost
	private static (double Db, double Decay)? Falling(double[] x, int rate, double hz)
	{
		var window = (int)(Math.Max(0.04, 4 / hz) * rate);
		var hop = window / 2;
		var points = new List<(double T, double Db)>();
		for (var from = 0; from + window <= x.Length && from < 0.8 * rate; from += hop)
		{
			double re = 0, im = 0, sum = 0;
			for (var i = 0; i < window; i++)
			{
				var w = Moments.Shape((i + 0.5) / window);
				var (sin, cos) = Math.SinCos(2 * Math.PI * hz * i / rate);
				re += w * x[from + i] * cos;
				im += w * x[from + i] * sin;
				sum += w;
			}
			points.Add(((from + window / 2.0) / rate, 20 * Math.Log10(2 * Math.Sqrt(re * re + im * im) / sum + 1e-12)));
		}
		if (points.Count < 3)
			return null;
		var most = points.Take(4).Max(p => p.Db);
		var kept = points.TakeWhile(p => p.Db > most - 35).ToList();
		if (kept.Count < 3)
			kept = points.Take(3).ToList();
		var (mt, md) = (kept.Average(p => p.T), kept.Average(p => p.Db));
		var slope = kept.Sum(p => (p.T - mt) * (p.Db - md)) / kept.Sum(p => (p.T - mt) * (p.T - mt));
		return (md - slope * mt, Math.Clamp(-60 / Math.Min(slope, -1), 0.02, 12));
	}

	/// <summary>The partials the notes share: each a ratio within a few percent from note to note, the strongest and most often there first.</summary>
	public static List<Partial> Shared(IReadOnlyList<List<Partial>> notes)
	{
		var all = notes.Where(n => n.Count > 0).SelectMany(n => n.Take(16).Select(p => p with { Db = p.Db - n[0].Db })).OrderBy(p => p.Ratio).ToList();
		var groups = new List<List<Partial>>();
		foreach (var p in all)
		{
			// Near the one below it, and no wider in all than a bar's overtones drift over the keyboard
			if (groups.Count > 0 && p.Ratio < groups[^1][^1].Ratio * 1.04 && p.Ratio < groups[^1][0].Ratio * 1.14)
				groups[^1].Add(p);
			else
				groups.Add([p]);
		}
		static double Weight(Partial p) => Math.Pow(10, p.Db / 20);
		static double Middle(IEnumerable<double> of) => of.Order().ToList() is var s ? s[s.Count / 2] : 0;
		return [.. groups.OrderByDescending(g => g.Sum(Weight)).Select(g =>
		{
			var half = g.Sum(Weight) / 2;
			double so = 0;
			var ratio = g.First(p => (so += Weight(p)) >= half).Ratio;
			return new Partial(ratio, Middle(g.Select(p => p.Db)), Middle(g.Select(p => p.Decay)));
		})];
	}

	/// <summary>
	/// The numbers of a bank: for each mode its level in dB once struck and its decay, both at the pivot; then how the note's
	/// and its overtones' levels and decays follow the keyboard, one of each for every operator. All 0–1 for the search.
	/// </summary>
	/// <param name="Ratios">The modes' ratios, the lowest first: that one is the note, in an operator of its own.</param>
	/// <param name="Operators">How many operators the modes are shared between, since a keyLevel is an operator's.</param>
	public sealed record Bank(double[] Ratios, int Operators, double Pivot, bool Keyboard, bool Dynamic = false)
	{
		public int Dims => VelocityAt + (Dynamic ? Operators : 0);

		private int VelocityAt => Ratios.Length * 2 + (Keyboard ? 2 * Operators : 0);

		/// <summary>How far an operator follows the velocity, 0 to 1.</summary>
		public double Follows(double[] u, int op) => Dynamic ? Math.Round(u[VelocityAt + op], 3) : 0;

		/// <summary>The operator a mode is in: the overtones shared out in order.</summary>
		public int Of(int mode) => mode == 0 ? 0 : 1 + (mode - 1) * (Operators - 1) / (Ratios.Length - 1);

		public static double Level(double u) => -54 * (1 - u);
		public static double LevelToUnit(double db) => Math.Clamp(1 + db / 54, 0, 1);
		public static double Decay(double u) => 0.02 * Math.Pow(500, u);
		public static double DecayToUnit(double s) => Math.Clamp(Math.Log(s / 0.02) / Math.Log(500), 0, 1);

		/// <summary>From 0–1, a keyLevel of −15 to +18 dB an octave: a tap rings high modes less, which the level makes up for.</summary>
		public static double KeyLevel(double u) => Math.Round(-15 + 33 * u, 1);
		public static double KeyLevelToUnit(double db) => Math.Clamp((db + 15) / 33, 0, 1);

		/// <summary>An operator's keyLevel and keyDecay (0 to 0.75).</summary>
		public (double Level, double Decay) Keys(double[] u, int op) => !Keyboard ? (0, 0)
			: (KeyLevel(u[2 * Ratios.Length + op]), Math.Round(0.75 * u[2 * Ratios.Length + Operators + op], 3));

		/// <summary>One mode at a note, as Lunelle works it out: its own level in dB, and its decay.</summary>
		public (double Db, double Decay) Given(double[] u, int mode, double midi)
		{
			var (level, fall) = Keys(u, Of(mode));
			var octaves = (midi - Pivot) / 12;
			return (Level(u[mode]) - Struck(Ratios[mode] * Pitch.Hz(Pivot)) + level * octaves, Decay(u[Ratios.Length + mode]) * Math.Pow(1 - fall, octaves));
		}

		/// <summary>One mode at a note, struck: its level in dB as it's heard, and its decay.</summary>
		public (double Db, double Decay) At(double[] u, int mode, double midi, double velocity = 1)
		{
			var (db, decay) = Given(u, mode, midi);
			return (db + Struck(Ratios[mode] * Pitch.Hz(midi)) + (Dynamic ? 20 * Math.Log10(Math.Max(1e-6, Dynamics.Level(Follows(u, Of(mode)), velocity))) : 0), decay);
		}

		public JsonObject ToPatch(double[] u, string about)
		{
			string F(double v) => v.ToString("0.#####", CultureInfo.InvariantCulture);
			var top = Enumerable.Range(0, Ratios.Length).Max(m => Given(u, m, 60).Db);
			JsonNode Mode(int m) => $"at {F(Math.Round(Ratios[m], 3))} {F(Given(u, m, 60).Decay)} {(Math.Pow(10, (Given(u, m, 60).Db - top) / 20)).ToString("0.#######", CultureInfo.InvariantCulture)}";
			var ops = new JsonArray(new JsonObject { ["name"] = "strike", ["kind"] = "level", ["envelope"] = Tap });
			var outs = new JsonArray();
			void Bank(string name, IEnumerable<int> modes, (double Level, double Decay) keys, double follows)
			{
				var (keyLevel, keyDecay) = keys;
				var of = modes.Select(Mode).ToArray();
				var o = new JsonObject { ["name"] = name, ["kind"] = "modes", ["modes"] = new JsonArray(of), ["drivenBy"] = new JsonArray("strike") };
				if (keyLevel != 0)
					o["keyLevel"] = keyLevel;
				if (keyDecay != 0)
					o["keyDecay"] = keyDecay;
				if (follows > 0)
					o["velocity"] = follows;
				ops.Add((JsonNode)o);
				outs.Add((JsonNode)new JsonObject { ["op"] = name });
			}
			foreach (var op in Enumerable.Range(0, Ratios.Length).GroupBy(Of))
				Bank(op.Key == 0 ? "note" : Operators == 2 ? "overtones" : $"overtones{op.Key}", op, Keys(u, op.Key), Follows(u, op.Key));
			return new JsonObject { ["format"] = "lunelle-patch/2", ["about"] = about, ["operators"] = ops, ["out"] = outs };
		}
	}

	// The tap as Lunelle makes it, and what it gives a mode by its frequency, in dB: from about 1 kHz up, 12 less an octave
	private static readonly double[] TapWave = MakeTap();

	private static double[] MakeTap()
	{
		var env = new BinaryVibrance.Sirrow.Dsp.Envelope();
		env.Prepare(PatchFile.Envelope(Tap), Listen.Rate);
		env.Gate(true);
		return [.. Enumerable.Range(0, 96).Select(_ => (double)env.Next())];
	}

	private static readonly ConcurrentDictionary<double, double> StruckAt = new();

	private static double Struck(double hz) => StruckAt.GetOrAdd(hz, static hz =>
	{
		var sum = Complex.Zero;
		for (var i = 0; i < TapWave.Length; i++)
			sum += TapWave[i] * Complex.FromPolarCoordinates(1, -2 * Math.PI * hz * i / Listen.Rate);
		return 20 * Math.Log10(Complex.Abs(sum) + 1e-9);
	});

	/// <summary>A bank's brightness over the stretch the steady judge reads (<see cref="Harmonics.FromAudio"/>), each mode at the harmonic nearest it as there.</summary>
	private static double Centre(Bank bank, double[] u, TargetNote note)
	{
		const int steps = 8;
		var window = Math.Min(16384.0 / Listen.Rate, 0.9);
		double sum = 0, weighted = 0;
		for (var m = 0; m < bank.Ratios.Length; m++)
		{
			var k = Math.Max(1, Math.Round(bank.Ratios[m]));
			if (k >= note.Tone.Power.Length)
				continue;
			var (db, decay) = bank.At(u, m, note.Midi, note.Velocity);
			var p = Math.Pow(10, db / 10) * Held(0.1, window, decay, steps);
			sum += p;
			weighted += p * Ear.ErbRate(k * note.Tone.F0);
		}
		return sum > 1e-30 ? weighted / sum : 0;
	}

	// A decaying partial's power through the window from a moment on
	private static double Held(double from, double window, double decay, int steps)
	{
		double p = 0;
		for (var s = 0; s < steps; s++)
		{
			var at = (s + 0.5) / steps;
			var w = Moments.Shape(at);
			p += w * w * Math.Pow(10, -6 * (from + at * window) / decay) / steps;
		}
		return p;
	}

	/// <summary>A bank's moments at a note, worked out and not rendered.</summary>
	public static Moments Ringing(Bank bank, double[] u, double midi, double maxHz, double velocity = 1)
	{
		const int steps = 8;
		var power = new double[Moments.Dying.Length][];
		for (var t = 0; t < power.Length; t++)
			power[t] = new double[Ear.Bands];
		for (var m = 0; m < bank.Ratios.Length; m++)
		{
			var hz = bank.Ratios[m] * Pitch.Hz(midi);
			if (hz > maxHz || hz >= 0.45 * Listen.Rate)
				continue;
			var (db, decay) = bank.At(u, m, midi, velocity);
			var a = Math.Pow(10, db / 10);
			for (var t = 0; t < power.Length; t++)
				Moments.Add(power[t], hz, a * Held(Moments.Dying[t], Moments.Window, decay, steps));
		}
		return new(power);
	}

	/// <summary>Banks of a few sizes, each tuned, heard through Lunelle.</summary>
	public static List<Heard> Run(Target target, int seed)
	{
		var partials = target.Notes.Select(n => Partials(n, target.MaxHz)).ToList();
		var shared = Shared(partials);
		if (shared.Count == 0)
			return [];
		var wanted = target.Notes.Select(n => n.Moments(target.MaxHz)).ToArray();
		var keyboard = target.Notes.Select(n => Math.Round(n.Midi)).Distinct().Count() > 1;
		var pivot = target.Notes[target.Notes.Length / 2].Midi;
		// An operator has eight modes at most, and the note has one of its own
		// An overtone each to an operator where they're few, or two or three operators for many
		var sizes = new[] { (2, 2), (3, 2), (3, 3), (4, 2), (4, 4), (6, 2), (6, 3), (6, 6), (9, 2), (9, 4) }
			.Where(s => s.Item1 <= shared.Count && (keyboard || s.Item2 == 2)).DefaultIfEmpty((shared.Count, Math.Min(2, shared.Count))).ToList();
		return [.. sizes.AsParallel().Select(shape =>
		{
			var (size, operators) = shape;
			var modes = shared.Take(size).OrderBy(p => p.Ratio).ToList();
			var bank = new Bank([.. modes.Select(p => p.Ratio)], operators, pivot, keyboard, target.Dynamic);
			double Cost(double[] u)
			{
				Span<double> costs = stackalloc double[target.Notes.Length], loud = stackalloc double[target.Notes.Length];
				for (var i = 0; i < costs.Length; i++)
				{
					costs[i] = wanted[i].Off(Ringing(bank, u, target.Notes[i].Midi, target.MaxHz, target.Notes[i].Velocity)) / 6 + 2 * Math.Abs(Centre(bank, u, target.Notes[i]) - target.Notes[i].Centre);
					double held = 0;
					for (var m = 0; m < bank.Ratios.Length; m++)
					{
						// The mean over the stretch a note's level is read from
						var (db, decay) = bank.At(u, m, target.Notes[i].Midi, target.Notes[i].Velocity);
						var k = 6 * Math.Log(10) / decay;
						held += Math.Pow(10, db / 10) * (Math.Exp(-0.1 * k) - Math.Exp(-0.5 * k)) / k;
					}
					loud[i] = 10 * Math.Log10(held + 1e-15) + Dynamics.Db(target.Notes[i].Velocity);
				}
				return OverNotes.Cost(costs) + Dynamics.Charge(target, loud, keyboard);
			}
			// What makes up for the tap from one octave to the next, so each note starts as loud
			double Rise(double ratio) => Struck(ratio * Pitch.Hz(pivot)) - Struck(2 * ratio * Pitch.Hz(pivot));
			var most = modes.Max(p => p.Db);
			double[] start = [.. modes.Select(p => Bank.LevelToUnit(p.Db - most - 3)), .. modes.Select(p => Bank.DecayToUnit(p.Decay)), .. keyboard ? (double[])[.. Enumerable.Range(0, operators).Select(op => Bank.KeyLevelToUnit(Rise(Enumerable.Range(0, size).Where(m => bank.Of(m) == op).Average(m => bank.Ratios[m])))),
				.. Enumerable.Repeat(0.4, operators)] : [], .. Enumerable.Repeat(Genome.VelocityStart, target.Dynamic ? operators : 0)];
			var best = Enumerable.Range(0, 3).Select(k => Cmaes.Minimize(Cost, start, 0.1 + 0.08 * k, 700 * bank.Dims, new Random(seed + 100 * size + 10 * operators + k))).MinBy(r => r.Cost);
			var words = "a tap ringing " + string.Join(", ", bank.Ratios.Order().Select(r => "×" + r.ToString("0.##", CultureInfo.InvariantCulture)));
			var patch = Listen.Levelled(bank.ToPatch(best.Best, $"{target.About}: {words}"), target);
			return Listen.Hear($"modes-{size}{(operators == 2 ? "" : $"-in-{operators}")}", patch, words, best.Cost, 1, target);
		})];
	}
}
