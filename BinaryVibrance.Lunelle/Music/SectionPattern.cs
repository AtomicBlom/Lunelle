using BinaryVibrance.Lunelle.Chip;

namespace BinaryVibrance.Lunelle.Music;

/// <summary>
/// What a placement plays through its whole section (<see cref="MusicPlayer.SectionPatternOf(Placement, Scale?)"/>): every pass of its part,
/// each sounding over the chords under it, and the fill in the last bar where it has one (from <see cref="FillTick"/>,
/// -1 for none). <see cref="LoopTicks"/> is one pass, whole bars.
/// </summary>
public readonly record struct SectionPattern(int LengthTicks, int LoopTicks, int FillTick, int TicksPerBar, DrumKit? Kit, IReadOnlyList<PatternEvent> Events)
{
	/// <summary>
	/// Its lead-in (<see cref="Placement.LeadIn(Part)"/>), in ticks from the start of the bar before its section, which it
	/// ends on the bar line into it; empty for none.
	/// </summary>
	public IReadOnlyList<PatternEvent> LeadIn { get; init; } = [];
}
