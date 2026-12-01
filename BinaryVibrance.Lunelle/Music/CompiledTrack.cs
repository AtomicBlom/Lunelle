using BinaryVibrance.Lunelle.Chip;

namespace BinaryVibrance.Lunelle.Music;

/// <summary>A track as the sequencer reads it.</summary>
internal sealed class CompiledTrack
{
	public string Name { get; init; } = "";
	public Patch? Patch { get; init; }
	public DrumKit? Kit { get; init; }
	public int Group { get; init; }
	public float Gain { get; init; } = 1f;
	public float Pan { get; init; }
	public float HumaniseMs { get; init; }
	public float HumaniseVelocity { get; init; }
	public uint Seed { get; init; }
	public MacroFollow[] Macros { get; init; } = [];
	// Its note effects, in order: each note's copies and where its looseness comes
	public CompiledNoteStage[] NoteStages { get; init; } = [];
}

/// <summary>A track's note effect, compiled: its looseness (<see cref="Humanise"/>), or copies.</summary>
internal sealed class CompiledNoteStage
{
	public bool Humanise { get; init; }
	public CompiledCopy[] Copies { get; init; } = [];
}

/// <summary>One copy, compiled: its wait in ticks or seconds, its settings each a number or a cue's slot, and the track
/// that plays it (-1 its note's own).</summary>
internal readonly record struct CompiledCopy(double Ticks, double Seconds, CopyFollow LevelDb, float VelocityScale, CopyFollow Cents,
	int Semitones, bool HasPan, CopyFollow Pan, int Target);

/// <summary>A copy's setting: From at a cue's 0, To at 1, from the cue in Slot; a number where Slot is -1 (From = To).</summary>
internal readonly record struct CopyFollow(float From, float To, int Slot)
{
	public float At(float[] cues) => Slot < 0 ? From : From + (To - From) * Math.Clamp(Volatile.Read(ref cues[Slot]), 0f, 1f);
}
