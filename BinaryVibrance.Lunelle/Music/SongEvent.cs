namespace BinaryVibrance.Lunelle.Music;

/// <summary>One note or hit of a compiled placement, in ticks from its section's start.</summary>
internal struct SongEvent
{
	public int Tick;
	public int Length;      // ticks the note sounds; a hit's is its step
	public float Note;      // a MIDI note; 60 for a hit
	public int Piece;       // the kit piece's index, or -1 for a pitched note
	public float Velocity;
	public byte Tie;        // TieIn: carries on the track's note of the same pitch if it is still sounding; TieOut: waits at
	public int Choice;       // 0, or 1 + the slot of the variation whose pick it waits on (a part's "variation" item): it plays
							 // only while that variation's pick is Option
	public byte Option;     // the option (from 1) it is in, where Choice is set
	                        // its part's end for the next part to carry it on

	public const byte TieIn = 1;
	public const byte TieOut = 2;
}
