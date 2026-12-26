using System.Globalization;

namespace Analysis.Fit;

/// <summary>An envelope as a file writes it, worked out at any moment as Lunelle plays it while the note is held.</summary>
public readonly record struct Shape(double Attack, double Decay, double Sustain, double Release)
{
	/// <summary>Lunelle's own shortest.</summary>
	private const double Least = 0.0005;

	public static Shape Of(string envelope)
	{
		static double N(string s) => double.Parse(s, CultureInfo.InvariantCulture);
		return envelope.Split(' ') switch
		{
			["decay", var d] => new(Least, N(d), 0, N(d)),
			["adsr", var a, var d, var s, var r, ..] => new(N(a), N(d), N(s), N(r)),
			_ => new(0.005, 0, 1, 0.02),
		};
	}

	public double At(double t)
	{
		var attack = Math.Max(Attack, Least);
		return t < attack ? Math.Max(0, t / attack) : Sustain + (1 - Sustain) * Math.Pow(10, -3 * (t - attack) / Math.Max(Decay, Least));
	}

	/// <summary>Its level over a stretch, by the power it leaves under the stretch's window.</summary>
	public double Over(double from, double seconds)
	{
		const int steps = 12;
		double power = 0, all = 0;
		for (var s = 0; s < steps; s++)
		{
			var at = (s + 0.5) / steps;
			var w = Moments.Shape(at);
			var level = At(from + at * seconds);
			power += w * w * level * level;
			all += w * w;
		}
		return Math.Sqrt(power / all);
	}

	public override string ToString() => string.Create(CultureInfo.InvariantCulture, $"adsr {Attack:0.####} {Decay:0.####} {Sustain:0.####} {Release:0.####}");
}

/// <summary>
/// What a search may change of its operators' envelopes: for a struck target, how long each rings, since the overtones of
/// anything struck die before the note; for a held one whose recordings have their attacks, how fast the heard operators
/// and the modulators come in, since most things brighten as they start.
/// </summary>
public sealed record Timing(bool Struck, Shape Heard, Shape Bent)
{
	/// <summary>How many numbers it takes: a decay each and how they follow the keyboard, or two attacks.</summary>
	public int Dims(int operators, bool keyboard) => Struck ? operators + (keyboard ? 2 : 0) : 2;

	public static double Decay(double u) => 0.03 * Math.Pow(300, u);
	public static double DecayToUnit(double seconds) => Math.Clamp(Math.Log(seconds / 0.03) / Math.Log(300), 0, 1);
	public static double Attack(double u) => 0.002 * Math.Pow(300, u);
	public static double AttackToUnit(double seconds) => Math.Clamp(Math.Log(Math.Max(seconds, 0.002) / 0.002) / Math.Log(300), 0, 1);

	/// <summary>An octave's share off a decay: 0 to 0.75.</summary>
	public static double KeyDecay(double u) => Math.Round(0.75 * u, 3);

	/// <summary>Where a new operator's decay starts, or the attacks: at the target's own.</summary>
	public double StartOf(bool heard) => Struck ? DecayToUnit((heard ? Heard : Bent).Decay is > 0 and var d ? d : 1) : AttackToUnit((heard ? Heard : Bent).Attack);
	public const double KeyDecayStart = 0.3;
}
