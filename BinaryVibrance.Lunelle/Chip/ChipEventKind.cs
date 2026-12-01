namespace BinaryVibrance.Lunelle.Chip;

/// <summary>What a <see cref="ChipEvent"/> asks the chip's core to do.</summary>
internal enum ChipEventKind : byte
{
	AddInstrument,
	NoteOn,
	NoteOff,
	Hit,
	Macro,
	AllOff,
	ReplaceInstrument,
	Extend,             // a note tied on: the voice playing NoteId gated on for Frames more, no new attack; else a note on
}
