namespace Analysis.Fit;

/// <summary>
/// How a patch answers how hard it's played. A target may have the same notes soft and loud: then each is played at its own
/// velocity, and the search finds how far each operator, and the filter, follows it. A modulator that does brightens a loud
/// note, as brass and pianos do; a heard operator that does makes it louder over what Lunelle gives every patch.
/// </summary>
public static class Dynamics
{
	/// <summary>Within this many dB of the reference's, soft is as far under loud as it should be: two takes differ by as much.</summary>
	public const double Free = 3;

	/// <summary>What Lunelle does to a whole patch at a velocity, in dB: its gain goes as the velocity squared.</summary>
	public static double Db(double velocity) => 40 * Math.Log10(velocity);

	/// <summary>An operator's level at a velocity, for how far it follows it (0 to 1), as Lunelle has it.</summary>
	public static double Level(double follow, double velocity) => 1 - follow + follow * velocity;

	/// <summary>The notes played as hard as each other, by their places: only among these should a patch be even.</summary>
	public static int[][] Alike(IReadOnlyList<TargetNote> notes) =>
		[.. Enumerable.Range(0, notes.Count).GroupBy(i => notes[i].Velocity).Select(g => g.ToArray())];

	/// <summary>Each pitch's softest and loudest note, by their places, where it has more than one velocity.</summary>
	public static (int Soft, int Loud)[] Pairs(IReadOnlyList<TargetNote> notes) =>
		[.. Enumerable.Range(0, notes.Count).GroupBy(i => Math.Round(notes[i].Midi)).Select(g => (Soft: g.MinBy(i => notes[i].Velocity), Loud: g.MaxBy(i => notes[i].Velocity)))
			.Where(p => notes[p.Soft].Velocity < notes[p.Loud].Velocity)];

	/// <summary>How far soft is under loud over the pairs, in dB, from each note's level.</summary>
	public static double Step((int Soft, int Loud)[] pairs, ReadOnlySpan<double> db)
	{
		double sum = 0;
		foreach (var (soft, loud) in pairs)
			sum += db[loud] - db[soft];
		return pairs.Length > 0 ? sum / pairs.Length : 0;
	}

	/// <summary>How far a patch of one operator has to follow the velocity for the reference's step from soft to loud, 0 to 1.</summary>
	public static double Follow(Target target)
	{
		if (target.LoudnessStep is not { } wanted)
			return 0;
		double Off(double follow) => Math.Abs(wanted - Step(target.SoftAndLoud, [.. target.Notes.Select(n => Db(n.Velocity) + 20 * Math.Log10(Level(follow, n.Velocity)))]));
		return Enumerable.Range(0, 101).Select(i => i / 100.0).MinBy(Off);
	}

	/// <summary>
	/// What a patch is charged for its loudness: how uneven the keyboard is, among notes played alike, where its levels follow
	/// it (<see cref="Evenness"/>), and how far its step from soft to loud is from the reference's past what's free, 6 dB being 1.
	/// </summary>
	public static double Charge(Target target, ReadOnlySpan<double> db, bool followsKeys)
	{
		double charge = 0;
		if (followsKeys)
		{
			Span<double> alike = stackalloc double[db.Length];
			foreach (var group in target.PlayedAlike)
			{
				for (var i = 0; i < group.Length; i++)
					alike[i] = db[group[i]];
				charge = Math.Max(charge, Evenness.Charge(alike[..group.Length]));
			}
		}
		if (target.LoudnessStep is { } wanted)
			charge += Math.Max(0, Math.Abs(Step(target.SoftAndLoud, db) - wanted) - Free) / 6;
		return charge;
	}
}
