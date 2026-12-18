namespace BinaryVibrance.Lunelle.Music;

/// <summary>
/// One copy a track's <see cref="SongTrack.Double(NoteCopy[])"/> plays of each note: <see cref="Time"/> later, and as set
/// quieter (<see cref="Level(float)"/>), softer (<see cref="Velocity"/>), detuned (<see cref="Cents(float)"/>),
/// transposed, panned elsewhere, or on another track. Each setter returns a new copy, so one can be built on another.
/// <code>NoteCopy.At("1/64").Cents(4).Pan(-0.6f)</code>
/// </summary>
public sealed record NoteCopy
{
	private NoteCopy(NoteTime time) => Time = time;

	/// <summary>How long after its note it plays.</summary>
	public NoteTime Time { get; private init; }

	internal CopyValue LevelDb { get; private init; }
	internal float VelocityScale { get; private init; } = 1f;
	internal CopyValue CentsValue { get; private init; }
	/// <summary>How many semitones it is moved up (down, negative): 12 an octave-up echo.</summary>
	public int Semitones { get; private init; }
	internal CopyValue? PanValue { get; private init; }
	/// <summary>The track that plays it (<see cref="To"/>), or null for its note's own.</summary>
	public SongTrack? Target { get; private init; }
	internal bool WarnOnTarget { get; private init; } = true;

	/// <summary>A copy <paramref name="time"/> after each note, otherwise the same as it.</summary>
	public static NoteCopy At(NoteTime time) => new(time);

	/// <summary>A copy <paramref name="time"/> after each note (<c>"25ms"</c>, <c>"1/16"</c>, <c>"1/8."</c>, <c>"1/8t"</c>).</summary>
	/// <exception cref="FormatException">Text that isn't a time.</exception>
	public static NoteCopy At(string time) => new(NoteTime.Parse(time));

	/// <summary>Its level against its note's, in decibels: the same tone, quieter (or louder).</summary>
	public NoteCopy Level(float db) => this with { LevelDb = CopyValue.Of(Finite(db, "level")) };

	/// <summary>Its level following <paramref name="cue"/>: <paramref name="from"/> decibels at the cue's 0, <paramref name="to"/> at 1.</summary>
	public NoteCopy Level(Cue cue, float from, float to) => this with { LevelDb = CopyValue.Following(cue, Finite(from, "level"), Finite(to, "level")) };

	/// <summary>Its velocity, as a share of its note's: played softer, which on FM is often darker as well as quieter.</summary>
	/// <exception cref="ArgumentOutOfRangeException">A share below 0.</exception>
	public NoteCopy Velocity(float scale) =>
		float.IsFinite(scale) && scale >= 0f
			? this with { VelocityScale = scale }
			: throw new ArgumentOutOfRangeException(nameof(scale), scale, "A copy's velocity is a share of its note's, 0 or more.");

	/// <summary>Detuned by <paramref name="cents"/> (hundredths of a semitone).</summary>
	public NoteCopy Cents(float cents) => this with { CentsValue = CopyValue.Of(Finite(cents, "detune")) };

	/// <summary>Detuned by following <paramref name="cue"/>: <paramref name="from"/> cents at the cue's 0, <paramref name="to"/> at 1.</summary>
	public NoteCopy Cents(Cue cue, float from, float to) => this with { CentsValue = CopyValue.Following(cue, Finite(from, "detune"), Finite(to, "detune")) };

	/// <summary>Moved <paramref name="semitones"/> up (or down, negative): 12 an octave-up echo.</summary>
	public NoteCopy Transpose(int semitones) => this with { Semitones = semitones };

	/// <summary>Where it sits, -1 left to 1 right, in place of its note's pan.</summary>
	/// <exception cref="ArgumentOutOfRangeException">A pan outside -1 to 1.</exception>
	public NoteCopy Pan(float pan) => this with { PanValue = CopyValue.Of(PanIn(pan)) };

	/// <summary>Where it sits following <paramref name="cue"/>: <paramref name="from"/> at the cue's 0, <paramref name="to"/> at 1.</summary>
	public NoteCopy Pan(Cue cue, float from, float to) => this with { PanValue = CopyValue.Following(cue, PanIn(from), PanIn(to)) };

	/// <summary>
	/// Played by <paramref name="track"/> rather than its note's own: on its patch, at its level and pan (unless
	/// <see cref="Pan(float)"/> sets the copy's), through its group's effects, and through its own note effects too. A song
	/// warns where those would copy the copy again, unless <paramref name="warn"/> is false (it is meant).
	/// </summary>
	public NoteCopy To(SongTrack track, bool warn = true)
	{
		ArgumentNullException.ThrowIfNull(track);
		return this with { Target = track, WarnOnTarget = warn };
	}

	private static float Finite(float value, string what) =>
		float.IsFinite(value) ? value : throw new ArgumentOutOfRangeException(nameof(value), value, $"A copy's {what} is a number.");

	private static float PanIn(float pan) =>
		float.IsFinite(pan) && pan >= -1f && pan <= 1f
			? pan
			: throw new ArgumentOutOfRangeException(nameof(pan), pan, "A copy's pan runs from -1 (left) to 1 (right).");
}

/// <summary>A copy's setting: a number, or one that follows a cue from one number to another.</summary>
internal readonly record struct CopyValue(float From, float To, Cue? Cue)
{
	public static CopyValue Of(float value) => new(value, value, null);

	public static CopyValue Following(Cue cue, float from, float to)
	{
		ArgumentNullException.ThrowIfNull(cue);
		return new(from, to, cue);
	}
}
