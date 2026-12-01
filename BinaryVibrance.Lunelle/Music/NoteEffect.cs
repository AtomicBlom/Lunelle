namespace BinaryVibrance.Lunelle.Music;

/// <summary>
/// One of a track's note effects, run in order over each note its parts play: <see cref="NoteDouble"/>, copies of it, or
/// <see cref="NoteHumanise"/>, a player's looseness. Each runs over what those before it made, so a double after a double
/// copies the copies, and humanising after a double loosens each copy on its own.
/// </summary>
public abstract class NoteEffect
{
	private protected NoteEffect()
	{
	}
}

/// <summary>
/// Copies of each note, each later, and as set quieter, detuned, panned or on another track: a doubled part, a
/// slapback, a multi-tap echo. The copies are the track's, not its part's: they ring on past the part's end, a section's
/// and a jump. Each copy plays on a voice of its own, so a mono patch's copies don't take its note's voice, and a copy is
/// the first a song gives up when it runs out of voices.
/// </summary>
public sealed class NoteDouble : NoteEffect
{
	internal NoteDouble(IReadOnlyList<NoteCopy> copies) => Copies = copies;

	internal NoteDouble(NoteTime every, int repeats, float fadeDb, IReadOnlyList<float> pans)
	{
		Every = every;
		Repeats = repeats;
		FadeDb = fadeDb;
		Pans = pans;
		var copies = new NoteCopy[repeats];
		for (var k = 1; k <= repeats; k++)
		{
			var time = every.IsAbsolute ? NoteTime.Ms(every.Seconds * 1000 * k) : TimesOf(every, k);
			var copy = NoteCopy.At(time).Level(fadeDb * k);
			copies[k - 1] = pans.Count > 0 ? copy.Pan(pans[(k - 1) % pans.Count]) : copy;
		}
		Copies = copies;
	}

	/// <summary>The copies, written out (the repeats' too).</summary>
	public IReadOnlyList<NoteCopy> Copies { get; }

	// The shorthand it was written as, if it was: repeats this far apart, each this much quieter than the last, panned
	// in turn
	internal NoteTime Every { get; }
	internal int Repeats { get; }
	internal float FadeDb { get; }
	internal IReadOnlyList<float> Pans { get; } = [];

	// k of a division (a file writes the repeats' spacing, not k times it)
	private static NoteTime TimesOf(NoteTime every, int k) => k == 1 ? every : NoteTime.OfTicks(every.Ticks * k);
}

/// <summary>
/// A player's looseness, at its place among a track's note effects: <see cref="SongTrack.Humanise"/>'s, first unless a
/// track puts it later. First, a double's copies echo the performance exactly; after it, each copy is loosened on its own,
/// like a second player.
/// </summary>
public sealed class NoteHumanise : NoteEffect
{
	internal static readonly NoteHumanise Instance = new();

	private NoteHumanise()
	{
	}
}
