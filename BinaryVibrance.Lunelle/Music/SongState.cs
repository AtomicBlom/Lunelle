using BinaryVibrance.Lunelle.Chip;

namespace BinaryVibrance.Lunelle.Music;

/// <summary>
/// A compiled song and every array the sequencer needs to play it, made on the game thread so the audio thread takes it
/// whole (at the start, or at a swap) and allocates nothing.
/// </summary>
internal sealed class SongState
{
	public const int NoteMemory = 32;   // sounding notes remembered per placement, to let go when it stops

	public SongState(CompiledSong song)
	{
		Song = song;
		var most = Math.Max(1, song.MostPlacements);
		Cursor = new int[most];
		Active = new bool[most];
		LeadCursor = new int[most];
		LeadActive = new bool[most];
		PendingPicks = new int[song.Variations.Length];
		Published = new bool[most];
		NoteIds = new int[most * NoteMemory];
		NoteEnds = new long[most * NoteMemory];
		NoteCount = new int[most];
		Forced = new PlacementState[song.Sections.Length][];
		for (var s = 0; s < Forced.Length; s++)
			Forced[s] = new PlacementState[song.Sections[s].Placements.Length];
		Cues = new float[song.Cues.Length];
		for (var c = 0; c < Cues.Length; c++)
			Cues[c] = song.Cues[c].InitialValue;
		Latches = new bool[Math.Max(1, song.LatchCount)];
		VariationPicks = new int[song.Variations.Length];
		ShuffleOrders = new int[song.Variations.Length * Math.Max(1, song.MostOptions)];
		Levels = new float[ChipCore.GainSlotCount];
		Instruments = new ChipInstrumentState[song.Tracks.Length];
		for (var t = 0; t < Instruments.Length; t++)
		{
			var track = song.Tracks[t];
			Instruments[t] = track.Kit is { } kit
				? new ChipInstrumentState(kit, track.Group) { Gain = track.Gain }
				: new ChipInstrumentState(track.Patch!, track.Group) { Gain = track.Gain };
		}
		Peaks = new float[song.Tracks.Length];
		Muted = new bool[song.Tracks.Length];
		Soloed = new bool[song.Tracks.Length];
		TrackGain = new float[song.Tracks.Length];
		Array.Fill(TrackGain, 1f);
		HeldMacros = new float[song.Tracks.Length * Macro.Count];
		Array.Fill(HeldMacros, float.NaN);
		Core = new ChipCore(song.ChipOptions);
	}

	public CompiledSong Song { get; }

	// Each track's macros held by the game over what its song says (MusicPlayer.HoldMacro): NaN where none is
	public float[] HeldMacros { get; }
	public uint Seed { get; init; }              // what the song's variations are drawn from
	public int[] SectionMap { get; set; } = [];   // a swap: each old section's index here, by name, or 0

	// Per placement of the section playing
	public int[] Cursor { get; }
	public bool[] Active { get; }

	// Per placement of the section chosen next, while its lead-ins play (MusicSource.Commit)
	public int[] LeadCursor { get; }
	public bool[] LeadActive { get; }

	// Per variation, the option the section chosen next picked as the last bar started (0: none): its lead-ins play by
	// it, and the section takes it as it starts, while the bar still playing keeps the pick it started with
	public int[] PendingPicks { get; }
	public bool[] Published { get; }              // Active as the game reads it
	public int[] NoteIds { get; }
	public long[] NoteEnds { get; }
	public int[] NoteCount { get; }

	public PlacementState[][] Forced { get; }
	public float[] Cues { get; }                  // by slot; the game writes them whole (Volatile)
	public bool[] Latches { get; }
	public int[] VariationPicks { get; }          // by variation, how many picks it has made
	public int[] ShuffleOrders { get; }           // by variation, MostOptions each: a shuffle's order this round, options from 0
	public float[] Levels { get; }                // by gain slot, eased
	public ChipInstrumentState[] Instruments { get; }
	public float[] Peaks { get; }                 // by track, the last block's, as the game reads them
	public bool[] Muted { get; }
	public bool[] Soloed { get; }
	public float[] TrackGain { get; }
	// The chip this song plays on: its own, so a swap brings its groups, effects and voices with it
	public ChipCore Core { get; }

	private bool _corePrepared;

	/// <summary>
	/// Prepares the chip for <paramref name="rate"/> and gives it the song's instruments, once. Before the audio thread
	/// first sees this state: on any thread before a play (<see cref="MusicPlayer.Prepare"/>), on the game thread before a
	/// swap is posted, or from the source's start.
	/// </summary>
	public void PrepareCore(int rate)
	{
		if (_corePrepared)
			return;
		Core.Prepare(rate);
		for (var t = 0; t < Instruments.Length; t++)
			Core.Handle(new ChipEvent { Kind = ChipEventKind.AddInstrument, Instrument = t, Payload = Instruments[t] });
		_corePrepared = true;
	}
}
