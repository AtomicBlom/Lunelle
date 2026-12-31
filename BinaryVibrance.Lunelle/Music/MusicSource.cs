using BinaryVibrance.Lunelle.Chip;
using BinaryVibrance.Sirrow.Dsp;

namespace BinaryVibrance.Lunelle.Music;

/// <summary>
/// The sequencer: plays a compiled song on a chip core, on the audio clock. Each render it splits the block at every
/// event, bar line and section end, handing the core its notes between slices, so timing is exact to the frame.
/// Everything it needs comes made (<see cref="SongState"/>); it allocates nothing.
/// </summary>
internal sealed class MusicSource : AudioSource
{
	private const int PendingCapacity = 1024;
	// The most notes one note and its copies make, and how many tracks deep copies sent to another track can go
	private const int MaxNotesOut = 32;
	private const int MaxCopyDepth = 4;
	private const double LevelSeconds = 0.15;

	// A millionth of a tick: the clock adds a tick count that isn't exact in binary each frame, and would land a hair
	// short of a beat it should be on
	private const double Epsilon = 1e-6;

	// The song's own chip (SongState.Core), replaced at a swap; the game thread reads its stats
	private volatile ChipCore _core;
	// The chip a swap replaced, rendered on for a while so its notes and effects' tails ring out rather than stop: the
	// frames left, and where in the block the swap fell
	private const double OutgoingSeconds = 2.0;
	private const double OutgoingFadeSeconds = 0.25;
	private ChipCore? _outgoing;
	private int _outgoingLeft;
	private int _outgoingFrom;
	private readonly float[] _outgoingL = new float[AudioEffect.MaxBlockFrames];
	private readonly float[] _outgoingR = new float[AudioEffect.MaxBlockFrames];
	private readonly AudioEventQueue<MusicCommand> _commands = new(256);
	private SongState _state;
	private int _rate;

	// The clock: the tick within the section at the block's first frame, and ticks a frame
	private double _tick;
	private double _ticksPerFrame;
	private long _frame;
	private double _nextBar;
	private double _nextEvent = double.MaxValue;

	private int _section;
	private int _pass = 1;
	private long _bar = -1;
	private int _next = -1;
	private bool _loop;
	private int _jump = -1;
	private bool _silenced;   // a song export's end: nothing more is sequenced, and the chip rings out
	private SongState? _swap;
	private int _noteId;

	// One note and its copies on their way out (Dispatch), made once
	private readonly NoteOut[] _notes = new NoteOut[MaxNotesOut];

	// Notes tied out, waiting at their part's end for the next part to carry them on: a few slots a track, each the note's
	// id, its lane, its pitch and the frame its gate ends (0 an empty slot). A tied-out note's gate runs a moment past
	// its end, so the next part's first step, on the same frame, finds it still sounding
	private const int CarrySlots = 16;
	private const double TieGraceSeconds = 0.02;
	private readonly int[] _carryId = new int[Song.MaxTracks * CarrySlots];
	private readonly int[] _carryLane = new int[Song.MaxTracks * CarrySlots];
	private readonly float[] _carryNote = new float[Song.MaxTracks * CarrySlots];
	private readonly long[] _carryEnd = new long[Song.MaxTracks * CarrySlots];

	// Lead-ins: a song with any chooses its next section as a section's last bar starts (_committed, -1 until then; its
	// variations picked then too), and plays that section's lead-ins in that bar, each from the tick _leadBase of this
	// section. From its first note a lead-in takes its track: the tick (of this section) from which the track's own parts
	// are silent, int.MaxValue for none, and whether their notes have been let go yet
	private int _committed = -1;
	private bool _committedPicked;
	private double _leadBase;
	private readonly int[] _takenFrom = new int[Song.MaxTracks];
	private readonly bool[] _taken = new bool[Song.MaxTracks];

	// Notes a humanised track holds back, and copies, due at a frame
	private readonly long[] _pendingDue = new long[PendingCapacity];
	private readonly ChipEvent[] _pendingEvent = new ChipEvent[PendingCapacity];
	private int _pendingCount;
	private long _nextPending = long.MaxValue;

	private readonly bool[] _stack = new bool[CompiledSong.ConditionDepth];

	// The frame each track's note (a MIDI number, or a kit's piece by its index) sounds until, and each track's notes
	// sounding as the last block ended, published as two 64-bit halves of a 128-bit mask: for a tool lighting keys
	private const double HitSeconds = 0.12;
	private readonly long[] _soundingUntil = new long[Song.MaxTracks * 128];
	private readonly long[] _publishedSounding = new long[Song.MaxTracks * 2];

	// Published for the game thread
	private volatile int _publishedSection;
	private volatile int _publishedBar = 1;
	private volatile int _publishedBeat = 1;
	private long _publishedAbsoluteBar;
	private volatile int _publishedTicksLeft = int.MaxValue;
	private volatile int _publishedPass = 1;
	private volatile int _sectionStarts;
	private volatile SongState _publishedState;

	// How far back past its level a cue goes before its condition lets go
	private const float CueMargin = 0.05f;
	private volatile bool _isExact;

	public MusicSource(SongState state)
	{
		_state = state;
		_publishedState = state;
		_core = state.Core;
		_section = 0;
		Array.Fill(_takenFrom, int.MaxValue);
	}

	// Set by the game: conditions let go right at their levels
	public bool IsExact { set => _isExact = value; }

	public ChipCore Core => _core;
	public ChipStats Stats => _core.Stats;

	// What the game reads
	public SongState State => _publishedState;
	public int SectionIndex => _publishedSection;
	public int Bar => _publishedBar;
	public int Beat => _publishedBeat;
	public long AbsoluteBar => Volatile.Read(ref _publishedAbsoluteBar);
	public int TicksLeft => _publishedTicksLeft;
	public int Pass => _publishedPass;
	public int SectionStarts => _sectionStarts;

	// Which of a track's notes (or a kit's pieces) sounded as the last block ended: bit n of the 128 for note or piece n
	public UInt128 Sounding(int track) =>
		(uint)track < Song.MaxTracks
			? new UInt128((ulong)Volatile.Read(ref _publishedSounding[track * 2 + 1]), (ulong)Volatile.Read(ref _publishedSounding[track * 2]))
			: UInt128.Zero;

	// Game thread: a command for the next block
	public void Post(in MusicCommand command)
	{
		if (!_commands.TryPost(command))
			throw new InvalidOperationException("The music's command queue is full: is it playing?");
	}

	// Game thread: a cue's value, by its slot in a state's song
	public static void SetCue(SongState state, int slot, float value) => Volatile.Write(ref state.Cues[slot], value);

	// A note or a copy on its way out: its track, how many frames after the note it is due, what it plays, and where in
	// the note effects it has got to (its stage, and how many tracks deep it was sent)
	private struct NoteOut
	{
		public int Track;
		public long Delay;
		public float Note;
		public float Velocity;
		public float Pan;
		public float Gain;
		public int Stage;
		public int Depth;
	}

	protected override void OnStart(int sampleRate)
	{
		if (_rate != 0)
			throw new InvalidOperationException("A song's player plays its source once: play the song again for another.");
		_rate = sampleRate;
		_state.PrepareCore(sampleRate);
		_ticksPerFrame = TicksPerFrame(_state.Song);
		for (var slot = 0; slot < _state.Levels.Length; slot++)
			_state.Levels[slot] = -1f;
		// The first section starts here, not through Begin
		PickVariations(_state, _section);
	}

	private double TicksPerFrame(CompiledSong song) => song.Tempo * Ticks.PerBeat / (60.0 * _rate);

	protected override bool Render(Span<float> left, Span<float> right, in AudioRenderInfo info)
	{
		if (_silenced)
		{
			_core.Render(left[..info.Frames], right[..info.Frames]);
			_frame += info.Frames;
			return true;
		}
		TakeCommands();
		_core.ClearPeaks();
		var n = info.Frames;
		Steer(n);

		var start = 0;
		for (var f = 0; f < n; f++)
		{
			var frame = _frame + f;
			while (true)
			{
				var t = _tick + f * _ticksPerFrame + Epsilon;
				var song = _state.Song;
				var length = song.Sections[_section].LengthTicks;
				var ended = t >= length;
				var bar = t >= _nextBar;
				var due = t >= _nextEvent;
				var pending = frame >= _nextPending;
				if (!ended && !bar && !due && !pending)
					break;
				if (f > start)
				{
					_core.Render(left[start..f], right[start..f]);
					start = f;
				}
				if (ended)
					EndSection(length);
				else if (bar)
					BarLine(f, frame);
				else if (due)
					Fire(t, frame);
				else
					FirePending(frame);
			}
		}
		_core.Render(left[start..n], right[start..n]);
		RenderOutgoing(left, right, n);
		_tick += n * _ticksPerFrame;
		_frame += n;
		Publish();
		return true;
	}

	// What a song export steers by (SongExport), on the thread that renders, between blocks

	// Starts at another section than the first: before the first block
	internal void StartAt(int section) => _section = section;

	// The section playing, as the sequencer has it (not as published)
	internal int CurrentSection => _section;

	// The pass of it this is, 1 the first time in a row
	internal int CurrentPass => _pass;

	// The frames before the next change of section: its end, or the next bar line while a jump waits for one. 0 when the
	// next block starts with it. The same sums as Render's, so it lands on the very frame
	internal long FramesToChange()
	{
		var length = _state.Song.Sections[_section].LengthTicks;
		var frames = FramesTo(length);
		return _jump >= 0 ? Math.Min(frames, FramesTo(_nextBar)) : frames;
	}

	private long FramesTo(double tick)
	{
		var f = (long)Math.Max(0, Math.Ceiling((tick - Epsilon - _tick) / _ticksPerFrame));
		while (f > 0 && _tick + (f - 1) * _ticksPerFrame + Epsilon >= tick)
			f--;
		while (_tick + f * _ticksPerFrame + Epsilon < tick)
			f++;
		return f;
	}

	// The section that comes next at that change, as EndSection or a jump would choose it, choosing nothing
	internal int PeekNext()
	{
		if (_jump >= 0)
			return Math.Min(_jump, _state.Song.Sections.Length - 1);
		if (_committed >= 0)
			return _committed;
		var song = _state.Song;
		if (_loop)
			return _section;
		if (_next >= 0 && _next < song.Sections.Length)
			return _next;
		foreach (var exit in song.Sections[_section].Exits)
			if (Holds(exit.When))
				return exit.To;
		return _section;
	}

	// Holds a track's macro (NaN lets it go), from the next block
	internal void Hold(int track, int macro, float value) => _state.HeldMacros[track * Macro.Count + macro] = value;

	// Lets every note go and sequences nothing more: the chip rings out what it has
	internal void Silence()
	{
		_core.Handle(new ChipEvent { Kind = ChipEventKind.AllOff });
		_silenced = true;
	}

	// The chip a swap replaced, from where in the block the swap fell, added in under a fade over its last moments
	private void RenderOutgoing(Span<float> left, Span<float> right, int n)
	{
		if (_outgoing is not { } outgoing)
			return;
		var from = _outgoingFrom;
		_outgoingFrom = 0;
		var frames = n - from;
		if (frames <= 0)
			return;
		var l = _outgoingL.AsSpan(0, frames);
		var r = _outgoingR.AsSpan(0, frames);
		l.Clear();
		r.Clear();
		outgoing.Render(l, r);
		var fadeFrames = (int)(OutgoingFadeSeconds * _rate);
		for (var s = 0; s < frames; s++)
		{
			var gain = Math.Min(1f, (float)(_outgoingLeft - s) / fadeFrames);
			if (gain <= 0f)
				break;
			left[from + s] += l[s] * gain;
			right[from + s] += r[s] * gain;
		}
		_outgoingLeft -= frames;
		if (_outgoingLeft <= 0)
			_outgoing = null;
	}

	private void TakeCommands()
	{
		while (_commands.TryTake(out var command))
		{
			// A steering command goes to the song it was meant for: one swapped in but not yet taken, if the game had posted it
			var state = _swap ?? _state;
			switch (command.Kind)
			{
				case MusicCommandKind.Swap:
					_swap = (SongState)command.Payload!;
					break;
				case MusicCommandKind.Next:
					_next = command.A;
					break;
				case MusicCommandKind.Jump:
					_jump = command.A;
					break;
				case MusicCommandKind.Loop:
					_loop = command.Value != 0f;
					break;
				case MusicCommandKind.Mute:
					state.Muted[command.A] = command.Value != 0f;
					ApplyMutes(state);
					break;
				case MusicCommandKind.Solo:
					state.Soloed[command.A] = command.Value != 0f;
					ApplyMutes(state);
					break;
				case MusicCommandKind.TrackGain:
					state.TrackGain[command.A] = command.Value;
					state.Instruments[command.A].Gain = state.Song.Tracks[command.A].Gain * command.Value;
					break;
				case MusicCommandKind.Force:
					state.Forced[command.A][command.B] = (PlacementState)(int)command.Value;
					break;
				case MusicCommandKind.HoldMacro:
					state.HeldMacros[command.A * Macro.Count + command.B] = command.Value;
					break;
			}
		}
	}

	// A track is silent while muted, or while another is soloed and it isn't
	private static void ApplyMutes(SongState state)
	{
		var anySolo = false;
		foreach (var solo in state.Soloed)
			anySolo |= solo;
		for (var t = 0; t < state.Instruments.Length; t++)
			state.Instruments[t].Muted = state.Muted[t] || (anySolo && !state.Soloed[t]);
	}

	// Once a block: each part's level eased toward its cue into its gain slot, and each macro a track's song steers
	private void Steer(int n)
	{
		var state = _state;
		var song = state.Song;
		var keep = (float)Math.Exp(-n / (LevelSeconds * _rate));
		foreach (var placement in song.Sections[_section].Placements)
		{
			if (placement.GainSlot < 0)
				continue;
			var target = Math.Clamp(Volatile.Read(ref state.Cues[placement.LevelSlot]), 0f, 1f);
			ref var level = ref state.Levels[placement.GainSlot];
			level = level < 0f ? target : target + (level - target) * keep;
			_core.GainSlots[placement.GainSlot] = level;
		}
		for (var t = 0; t < song.Tracks.Length; t++)
			foreach (var macro in song.Tracks[t].Macros)
			{
				var value = macro.Slot < 0 ? macro.From : macro.From + (macro.To - macro.From) * Volatile.Read(ref state.Cues[macro.Slot]);
				state.Instruments[t].Macros[macro.Macro] = Math.Clamp(value, 0f, 1f);
			}
		// A macro the section sweeps is where the section has got to, over whatever its track said
		var section = song.Sections[_section];
		if (section.Sweeps.Length > 0)
		{
			var through = (float)Math.Clamp(_tick / section.LengthTicks, 0.0, 1.0);
			foreach (var sweep in section.Sweeps)
				state.Instruments[sweep.Track].Macros[sweep.Macro] = Math.Clamp(sweep.From + (sweep.To - sweep.From) * through, 0f, 1f);
		}
		// A macro the game holds is that, over all of it
		for (var t = 0; t < song.Tracks.Length; t++)
			for (var m = 0; m < Macro.Count; m++)
				if (state.HeldMacros[t * Macro.Count + m] is var held && !float.IsNaN(held))
					state.Instruments[t].Macros[m] = Math.Clamp(held, 0f, 1f);
	}

	// The section's end: Loop holds it; else a section a tool chose; else the first of its exits that holds, on the pass
	// ending; else the same again
	private void EndSection(int length)
	{
		// Chosen as its last bar started, where the song has lead-ins; else now
		var next = _committed >= 0 ? _committed : ChooseNext();
		var picked = _committedPicked;
		if (picked)
			for (var v = 0; v < _state.PendingPicks.Length; v++)
				if (_state.PendingPicks[v] > 0)
					Volatile.Write(ref _state.Cues[v], _state.PendingPicks[v]);
		ClearLeadIns();
		_next = -1;
		_tick -= length;
		Begin(next, sameCounts: next == _section, pick: !picked);
	}

	// The section to play next: Loop holds this one; else a section a tool chose; else the first of its exits that holds,
	// on the pass ending; else the same again
	private int ChooseNext()
	{
		var song = _state.Song;
		if (_loop)
			return _section;
		if (_next >= 0 && _next < song.Sections.Length)
			return _next;
		foreach (var exit in song.Sections[_section].Exits)
			if (Holds(exit.When))
				return exit.To;
		return _section;
	}

	// The last bar of a section starting, in a song with lead-ins: the next section chosen now, its variations picked, and
	// the lead-ins of its parts that will play (their conditions asked as of its first pass) set going. Each takes its
	// track from its first note: the track's own parts play nothing from there
	private void Commit(double barTick)
	{
		var state = _state;
		var next = ChooseNext();
		_next = -1;
		_committed = next;
		var named = state.Song.Sections[next].Variations;
		foreach (var v in named)
			state.PendingPicks[v] = NextOption(state, v) + 1;
		_committedPicked = true;
		_leadBase = barTick;
		var placements = state.Song.Sections[next].Placements;
		var forced = state.Forced[next];
		// Its parts' conditions asked as the section will be: its pass, and its picks (put back after)
		var pass = _pass;
		_pass = next == _section ? pass + 1 : 1;
		foreach (var v in named)
			(state.Cues[v], state.PendingPicks[v]) = (state.PendingPicks[v], (int)state.Cues[v]);
		for (var p = 0; p < placements.Length; p++)
		{
			var placement = placements[p];
			var plays = placement.LeadIn.Length > 0 && forced[p] switch
			{
				PlacementState.On => true,
				PlacementState.Off => false,
				_ => Holds(placement.Condition),
			};
			state.LeadActive[p] = plays;
			state.LeadCursor[p] = 0;
			if (!plays)
				continue;
			var track = placement.Track;
			_takenFrom[track] = Math.Min(_takenFrom[track], (int)Math.Round(barTick) + placement.LeadInFrom);
			// A part whose level follows a cue starts at it, as SnapLevels would as its section starts
			if (placement.GainSlot >= 0 && state.Levels[placement.GainSlot] < 0f)
			{
				var target = Math.Clamp(Volatile.Read(ref state.Cues[placement.LevelSlot]), 0f, 1f);
				state.Levels[placement.GainSlot] = target;
				_core.GainSlots[placement.GainSlot] = target;
			}
		}
		_pass = pass;
		foreach (var v in named)
			(state.Cues[v], state.PendingPicks[v]) = (state.PendingPicks[v], (int)state.Cues[v]);
	}

	// No section chosen ahead and no lead-in playing: at a section's start, a jump or a swap
	private void ClearLeadIns()
	{
		_committed = -1;
		_committedPicked = false;
		Array.Clear(_state.LeadActive);
		Array.Clear(_state.PendingPicks);
		Array.Fill(_takenFrom, int.MaxValue);
		Array.Clear(_taken);
	}

	// A section starting at tick 0, which is then a bar line and a phrase start; its variations pick now unless they did as
	// the section before's last bar started
	private void Begin(int section, bool sameCounts, bool pick = true)
	{
		_pass = sameCounts ? _pass + 1 : 1;
		_section = section;
		_nextBar = 0;
		_nextEvent = double.MaxValue;
		Array.Clear(_state.Active);
		Array.Clear(_state.NoteCount);
		SnapLevels();
		_sectionStarts++;
		if (pick)
			PickVariations(_state, section);
	}

	// The variations the section starting names, each picking its next option before the section's parts are first asked
	private static void PickVariations(SongState state, int section)
	{
		var sections = state.Song.Sections;
		if (section < 0 || section >= sections.Length)
			return;
		foreach (var v in sections[section].Variations)
			Pick(state, v);
	}

	// Variation v's next option, into its cue's slot (variation v is in slot v): at random by its weights, in turn, or the
	// next of a shuffled round. Every draw is the seed the song was prepared with, the variation's name and how many picks
	// it has made, so the same seed makes the same picks; nothing is allocated
	private static void Pick(SongState state, int v) => Volatile.Write(ref state.Cues[v], NextOption(state, v) + 1);

	// Variation v's next option, from 0, its count moved on
	private static int NextOption(SongState state, int v)
	{
		var variation = state.Song.Variations[v];
		var n = variation.Options;
		var count = state.VariationPicks[v]++;
		int option;
		switch (variation.Pick)
		{
			case VariationPick.Cycle:
				option = count % n;
				break;
			case VariationPick.Shuffle:
				{
					var order = state.ShuffleOrders.AsSpan(v * state.Song.MostOptions, n);
					var at = count % n;
					if (at == 0)
						Shuffle(order, state.Seed ^ variation.Seed, (uint)(count / n), count > 0 ? order[n - 1] : -1);
					option = order[at];
					break;
				}
			default:
				{
					var draw = Unit(Mix(state.Seed ^ variation.Seed, (uint)count));
					option = 0;
					while (option < n - 1 && draw >= variation.Cumulative[option])
						option++;
					break;
				}
		}
		return option;
	}

	// A new order of the options 0 to order.Length - 1 for round `round` (Fisher-Yates), not starting with `last`, the
	// previous round's last, so no option plays twice running
	private static void Shuffle(Span<int> order, uint seed, uint round, int last)
	{
		for (var i = 0; i < order.Length; i++)
			order[i] = i;
		var h = Mix(seed, round ^ 0x5F3759DFu);
		for (var i = order.Length - 1; i > 0; i--)
		{
			h = Mix(h, (uint)i);
			var j = (int)(h % (uint)(i + 1));
			(order[i], order[j]) = (order[j], order[i]);
		}
		if (order[0] == last)
			(order[0], order[^1]) = (order[^1], order[0]);
	}

	// A well-mixed 32 bits from two
	private static uint Mix(uint a, uint b)
	{
		var h = (a ^ b) * 0x9E3779B1u;
		h ^= h >> 16;
		h *= 0x85EBCA6Bu;
		h ^= h >> 13;
		h *= 0xC2B2AE35u;
		h ^= h >> 16;
		return h;
	}

	// 0 to just under 1
	private static float Unit(uint h) => (h >> 8) / 16777216f;

	private void BarLine(int f, long frame)
	{
		var barTick = _nextBar;
		if (_swap is { } swap)
		{
			TakeSwap(swap, barTick, f);
			return;
		}
		if (_jump >= 0)
		{
			var target = Math.Min(_jump, _state.Song.Sections.Length - 1);
			_jump = -1;
			// What was sounding is let go, and nothing held back or chosen for the old section carries over, but copies:
			// a track's echoes ring on through a jump
			LetGoAll(frame);
			KeepCopiesOnly();
			Array.Clear(_carryEnd);
			ClearLeadIns();
			_next = -1;
			// The jump's section starts at this frame
			_tick = -f * _ticksPerFrame;
			Begin(target, sameCounts: false);
			return;
		}

		_bar++;
		var song = _state.Song;
		_nextBar = barTick + song.TicksPerBar;
		var placements = song.Sections[_section].Placements;
		var forced = _state.Forced[_section];
		var bar = (int)Math.Round(barTick);
		for (var p = 0; p < placements.Length; p++)
		{
			var placement = placements[p];
			// An on-phrase part is asked only where it starts over; an on-bar one at every bar line
			if (placement.OnPhrase && bar % placement.LoopTicks != 0)
				continue;
			var wanted = forced[p] switch
			{
				PlacementState.On => true,
				PlacementState.Off => false,
				_ => Holds(placement.Condition),
			};
			if (wanted && !_state.Active[p])
			{
				_state.Active[p] = true;
				var events = placement.Events;
				var cursor = 0;
				while (cursor < events.Length && events[cursor].Tick < bar)
					cursor++;
				_state.Cursor[p] = cursor;
			}
			else if (!wanted && _state.Active[p])
			{
				_state.Active[p] = false;
				LetGo(p, frame);
			}
		}
		// The last bar starting, in a song with lead-ins: the next section is chosen now, and its lead-ins set going
		if (song.HasLeadIns && _committed < 0 && barTick + song.TicksPerBar >= song.Sections[_section].LengthTicks - Epsilon)
			Commit(barTick);
		NextEvent();
	}

	// The song rebuilt (or another), taken at a bar line: the section of the same name, at the same bar, the new tempo, on
	// the new song's own chip. The old chip lets go of its notes and rings out under the new one for a while
	private void TakeSwap(SongState swap, double barTick, int f)
	{
		_swap = null;
		_core.Handle(new ChipEvent { Kind = ChipEventKind.AllOff });
		Array.Clear(_soundingUntil);
		_outgoing = _core;
		_outgoingLeft = (int)(OutgoingSeconds * _rate);
		_outgoingFrom = f;
		_core = swap.Core;
		// What a humanised track held back, and what was tied out, was meant for the old song's instruments
		_pendingCount = 0;
		_nextPending = long.MaxValue;
		Array.Clear(_carryEnd);
		ClearLeadIns();

		var section = _section < swap.SectionMap.Length ? swap.SectionMap[_section] : 0;
		var song = swap.Song;
		var tick = barTick < song.Sections[section].LengthTicks ? barTick : 0;
		for (var slot = 0; slot < swap.Levels.Length; slot++)
			swap.Levels[slot] = -1f;
		// The section carries on, so its picks do: each variation the new song shares by name keeps its pick and how many it
		// has made, and its shuffled round where it has as many options; one the section names that the old song hadn't
		// picks now, as it would have as the section started
		var old = _state;
		for (var v = 0; v < song.Variations.Length; v++)
		{
			var kept = false;
			for (var o = 0; o < old.Song.Variations.Length && !kept; o++)
			{
				if (old.Song.Variations[o].Name != song.Variations[v].Name)
					continue;
				kept = true;
				var n = song.Variations[v].Options;
				swap.VariationPicks[v] = old.VariationPicks[o];
				Volatile.Write(ref swap.Cues[v], Math.Min(Volatile.Read(ref old.Cues[o]), n));
				if (old.Song.Variations[o].Options == n)
					old.ShuffleOrders.AsSpan(o * old.Song.MostOptions, n).CopyTo(swap.ShuffleOrders.AsSpan(v * song.MostOptions, n));
				else if (song.Variations[v].Pick == VariationPick.Shuffle)
					// A new count of options: this round starts over
					swap.VariationPicks[v] -= swap.VariationPicks[v] % n;
			}
			if (!kept && Array.IndexOf(song.Sections[section].Variations, v) >= 0)
				Pick(swap, v);
		}
		_state = swap;
		_publishedState = swap;
		_section = section;
		_ticksPerFrame = TicksPerFrame(song);
		_tick = tick - f * _ticksPerFrame;
		_nextBar = tick;
		_nextEvent = double.MaxValue;
		_next = -1;
		ApplyMutes(swap);
		SnapLevels();
	}

	// Whether a placement's or an exit's condition holds now, run over its postfix steps
	private bool Holds(ConditionOp[] program)
	{
		if (program.Length == 0)
			return true;
		var cues = _state.Cues;
		var latches = _state.Latches;
		var hold = _isExact ? 0f : CueMargin;
		var top = 0;
		foreach (var op in program)
		{
			switch (op.Kind)
			{
				case ConditionOpKind.Above:
					{
						var value = Volatile.Read(ref cues[op.Slot]);
						var on = latches[op.Latch] ? value >= op.Value - hold : value >= op.Value;
						latches[op.Latch] = on;
						_stack[top++] = on;
						break;
					}
				case ConditionOpKind.Below:
					{
						var value = Volatile.Read(ref cues[op.Slot]);
						var on = latches[op.Latch] ? value <= op.Value + hold : value <= op.Value;
						latches[op.Latch] = on;
						_stack[top++] = on;
						break;
					}
				case ConditionOpKind.Is:
					_stack[top++] = MathF.Abs(Volatile.Read(ref cues[op.Slot]) - op.Value) < 0.5f;
					break;
				case ConditionOpKind.PassAbove:
					_stack[top++] = _pass > op.Value;
					break;
				case ConditionOpKind.PassBelow:
					_stack[top++] = _pass < op.Value;
					break;
				case ConditionOpKind.PassIs:
					_stack[top++] = _pass == (int)op.Value;
					break;
				case ConditionOpKind.And:
					top--;
					_stack[top - 1] = _stack[top - 1] && _stack[top];
					break;
				case ConditionOpKind.Or:
					top--;
					_stack[top - 1] = _stack[top - 1] || _stack[top];
					break;
				case ConditionOpKind.Not:
					_stack[top - 1] = !_stack[top - 1];
					break;
			}
		}
		return _stack[0];
	}

	// Every active part's events due by tick t, and every lead-in's into the next section. A note of an option its
	// variation didn't pick is passed over, and so is a track's own once a lead-in has taken it
	private void Fire(double t, long frame)
	{
		var state = _state;
		var song = state.Song;
		var placements = song.Sections[_section].Placements;
		for (var p = 0; p < placements.Length; p++)
		{
			if (!state.Active[p])
				continue;
			var placement = placements[p];
			var events = placement.Events;
			var takenFrom = _takenFrom[placement.Track];
			ref var cursor = ref state.Cursor[p];
			while (cursor < events.Length && events[cursor].Tick <= t)
			{
				ref readonly var e = ref events[cursor];
				if (e.Tick < takenFrom && Picked(in e))
					Dispatch(placement, p, cursor, in e, frame);
				cursor++;
			}
		}
		if (_committed >= 0)
		{
			var next = song.Sections[_committed].Placements;
			for (var p = 0; p < next.Length; p++)
			{
				if (!state.LeadActive[p])
					continue;
				var placement = next[p];
				var events = placement.LeadIn;
				ref var cursor = ref state.LeadCursor[p];
				while (cursor < events.Length && _leadBase + events[cursor].Tick <= t)
				{
					ref readonly var e = ref events[cursor];
					// The lead-in's first note: what the track's own parts still sound is let go
					var track = placement.Track;
					if (!_taken[track])
					{
						_taken[track] = true;
						for (var q = 0; q < placements.Length; q++)
							if (placements[q].Track == track && state.NoteCount[q] > 0)
								LetGo(q, frame);
					}
					if (e.Choice == 0 || (state.PendingPicks[e.Choice - 1] is var pending && pending > 0 ? pending : (int)MathF.Round(Volatile.Read(ref state.Cues[e.Choice - 1]))) == e.Option)
						Dispatch(placement, -1, cursor, in e, frame);
					cursor++;
				}
			}
		}
		NextEvent();
	}

	// Whether an event plays: always, unless it is in an option of a variation that picked another
	private bool Picked(in SongEvent e) =>
		e.Choice == 0 || (int)MathF.Round(Volatile.Read(ref _state.Cues[e.Choice - 1])) == e.Option;

	private void Dispatch(CompiledPlacement placement, int p, int index, in SongEvent e, long frame)
	{
		var state = _state;
		var tracks = state.Song.Tracks;
		if (state.Instruments[placement.Track].Muted)
			return;
		// The note, then what its track's note effects make of it, in their order: each copy goes on through the effects
		// after the one that made it (its own track's), or through all of another track's that plays it
		var hit = e.Piece >= 0;
		var count = 1;
		_notes[0] = new NoteOut { Track = placement.Track, Note = e.Note, Velocity = e.Velocity, Pan = tracks[placement.Track].Pan, Gain = 1f };
		for (var i = 0; i < count; i++)
		{
			var stages = tracks[_notes[i].Track].NoteStages;
			for (var s = _notes[i].Stage; s < stages.Length; s++)
			{
				var stage = stages[s];
				if (stage.Humanise)
				{
					Loosen(ref _notes[i], tracks[_notes[i].Track], index, i);
					continue;
				}
				foreach (var copy in stage.Copies)
				{
					var x = _notes[i];
					var depth = copy.Target < 0 ? x.Depth : x.Depth + 1;
					if (count == MaxNotesOut || depth > MaxCopyDepth)
						break;
					var target = copy.Target < 0 ? x.Track : copy.Target;
					var wait = copy.Seconds > 0 ? (long)Math.Round(copy.Seconds * _rate) : (long)Math.Round(copy.Ticks / _ticksPerFrame);
					var cues = state.Cues;
					_notes[count++] = new NoteOut
					{
						Track = target,
						Delay = x.Delay + wait,
						Note = hit ? x.Note : x.Note + copy.Semitones + copy.Cents.At(cues) / 100f,
						Velocity = Math.Clamp(x.Velocity * copy.VelocityScale, 0f, 1f),
						Pan = copy.HasPan ? copy.Pan.At(cues) : copy.Target < 0 ? x.Pan : tracks[target].Pan,
						Gain = x.Gain * Units.DbToGain(copy.LevelDb.At(cues)),
						Stage = copy.Target < 0 ? s + 1 : 0,
						Depth = depth,
					};
				}
			}
		}
		for (var i = 0; i < count; i++)
			Send(placement, p, in e, in _notes[i], i, frame);
	}

	// A player's looseness on one note (or copy, the i-th this note made): late by up to twice the track's time, its
	// velocity either way by up to its share. Two numbers from the track, the bar and the event (and a copy's place), so
	// the song plays the same every time; a part's own note draws what it always has
	private void Loosen(ref NoteOut note, CompiledTrack track, int index, int i)
	{
		if (track.HumaniseMs <= 0f && track.HumaniseVelocity <= 0f)
			return;
		var h = track.Seed;
		h = (h ^ (uint)_bar) * 0x9E3779B1u;
		h = (h ^ (uint)index) * 0x85EBCA6Bu;
		if (i > 0)
			h = (h ^ (uint)i) * 0xC2B2AE35u;
		h ^= h >> 15;
		var u1 = (h & 0xFFFF) / 65536f;
		var u2 = (h >> 16) / 65536f;
		note.Velocity = Math.Clamp(note.Velocity * (1f + (u2 - 0.5f) * 2f * track.HumaniseVelocity), 0f, 1f);
		note.Delay += (long)(u1 * 2f * track.HumaniseMs * _rate / 1000f);
	}

	// One note out to the chip: the part's own (lane 0, remembered so the part can let it go) or a copy (its own lane, the
	// track's tail: it gates off by itself, and rings on past the part, the section and a jump)
	private void Send(CompiledPlacement placement, int p, in SongEvent e, in NoteOut note, int lane, long frame)
	{
		var delay = note.Delay;
		ChipEvent chip;
		var frames = 0;
		if (e.Piece >= 0)
			chip = new ChipEvent { Kind = ChipEventKind.Hit, Instrument = note.Track, PieceIndex = e.Piece, Velocity = note.Velocity, Note = 60f, Pan = note.Pan };
		else
		{
			frames = Math.Max(1, (int)(e.Length / _ticksPerFrame));
			if ((e.Tie & SongEvent.TieOut) != 0)
				frames += (int)(TieGraceSeconds * _rate);
			// Tied in: the same note this track (and lane) still sounds, tied out of the part before, carries on
			var carried = (e.Tie & SongEvent.TieIn) != 0 ? TakeCarry(note.Track, lane, note.Note, frame + delay) : 0;
			chip = new ChipEvent
			{
				Kind = carried > 0 ? ChipEventKind.Extend : ChipEventKind.NoteOn,
				Instrument = note.Track,
				NoteId = carried > 0 ? carried : ++_noteId,
				Note = note.Note,
				Velocity = note.Velocity,
				Pan = note.Pan,
				Frames = frames,
			};
			if (lane == 0 && p >= 0)
				Remember(p, chip.NoteId, frame + delay + frames);
			if ((e.Tie & SongEvent.TieOut) != 0)
				PutCarry(note.Track, lane, note.Note, chip.NoteId, frame + delay + frames);
		}
		chip.GainSlot = placement.GainSlot + 1;
		chip.Lane = lane;
		chip.CopyGain = note.Gain;
		var key = e.Piece >= 0 ? Math.Min(e.Piece, 127) : Math.Clamp((int)MathF.Round(note.Note), 0, 127);
		ref var until = ref _soundingUntil[note.Track * 128 + key];
		until = Math.Max(until, frame + delay + (e.Piece >= 0 ? (long)(HitSeconds * _rate) : frames));
		if (delay > 0)
		{
			// A copy is the first to go when the queue is full; a part's note then plays now rather than not at all
			if (_pendingCount < PendingCapacity)
			{
				_pendingDue[_pendingCount] = frame + delay;
				_pendingEvent[_pendingCount] = chip;
				_pendingCount++;
				if (frame + delay < _nextPending)
					_nextPending = frame + delay;
			}
			else if (lane == 0)
				_core.Handle(in chip);
		}
		else
			_core.Handle(in chip);
	}

	// A note sounding for a part, to let go if the part stops
	private void Remember(int p, int id, long end)
	{
		var state = _state;
		var count = state.NoteCount[p];
		var at = p * SongState.NoteMemory;
		if (count == SongState.NoteMemory)
		{
			// Full: the oldest makes room
			Array.Copy(state.NoteIds, at + 1, state.NoteIds, at, SongState.NoteMemory - 1);
			Array.Copy(state.NoteEnds, at + 1, state.NoteEnds, at, SongState.NoteMemory - 1);
			count--;
		}
		state.NoteIds[at + count] = id;
		state.NoteEnds[at + count] = end;
		state.NoteCount[p] = count + 1;
	}

	// A part stopping: each of its notes still sounding let go
	private void LetGo(int p, long frame)
	{
		var state = _state;
		var at = p * SongState.NoteMemory;
		for (var i = 0; i < state.NoteCount[p]; i++)
			if (state.NoteEnds[at + i] > frame)
				_core.Handle(new ChipEvent { Kind = ChipEventKind.NoteOff, NoteId = state.NoteIds[at + i] });
		state.NoteCount[p] = 0;
	}

	// Every part of the section playing let go of its notes
	private void LetGoAll(long frame)
	{
		Array.Clear(_soundingUntil);
		var count = _state.Song.Sections[_section].Placements.Length;
		for (var p = 0; p < count; p++)
			if (_state.NoteCount[p] > 0)
				LetGo(p, frame);
	}

	// A section's parts whose level follows a cue, set to it at once where they have no level yet (a section's first
	// entry, a new song's chip): eased from there by Steer, rather than heard at full gain until the next block
	private void SnapLevels()
	{
		var state = _state;
		var placements = state.Song.Sections[_section].Placements;
		for (var p = 0; p < placements.Length; p++)
		{
			var placement = placements[p];
			if (placement.GainSlot < 0 || state.Levels[placement.GainSlot] >= 0f)
				continue;
			var target = Math.Clamp(Volatile.Read(ref state.Cues[placement.LevelSlot]), 0f, 1f);
			state.Levels[placement.GainSlot] = target;
			_core.GainSlots[placement.GainSlot] = target;
		}
	}

	// The tied-out note on this track and lane at this pitch still sounding at frame `at`, taken: its id, or 0 for none
	private int TakeCarry(int track, int lane, float note, long at)
	{
		for (var i = track * CarrySlots; i < (track + 1) * CarrySlots; i++)
			if (_carryEnd[i] >= at && _carryLane[i] == lane && MathF.Abs(_carryNote[i] - note) < 0.01f)
			{
				_carryEnd[i] = 0;
				return _carryId[i];
			}
		return 0;
	}

	// A note tied out, kept for the next part: in an empty slot, or the one ending soonest
	private void PutCarry(int track, int lane, float note, int id, long end)
	{
		var slot = track * CarrySlots;
		for (var i = slot; i < (track + 1) * CarrySlots; i++)
			if (_carryEnd[i] < _carryEnd[slot])
				slot = i;
		_carryId[slot] = id;
		_carryLane[slot] = lane;
		_carryNote[slot] = note;
		_carryEnd[slot] = end;
	}

	// The notes held back, but copies: a part's own notes go with it
	private void KeepCopiesOnly()
	{
		var kept = 0;
		var next = long.MaxValue;
		for (var i = 0; i < _pendingCount; i++)
		{
			if (_pendingEvent[i].Lane == 0)
				continue;
			_pendingDue[kept] = _pendingDue[i];
			_pendingEvent[kept] = _pendingEvent[i];
			next = Math.Min(next, _pendingDue[kept]);
			kept++;
		}
		_pendingCount = kept;
		_nextPending = next;
	}

	private void FirePending(long frame)
	{
		var next = long.MaxValue;
		for (var i = 0; i < _pendingCount;)
		{
			if (_pendingDue[i] <= frame)
			{
				_core.Handle(in _pendingEvent[i]);
				_pendingCount--;
				_pendingDue[i] = _pendingDue[_pendingCount];
				_pendingEvent[i] = _pendingEvent[_pendingCount];
				continue;
			}
			next = Math.Min(next, _pendingDue[i]);
			i++;
		}
		_nextPending = next;
	}

	// The earliest event of any active part
	private void NextEvent()
	{
		var next = double.MaxValue;
		var placements = _state.Song.Sections[_section].Placements;
		for (var p = 0; p < placements.Length; p++)
		{
			if (!_state.Active[p])
				continue;
			var cursor = _state.Cursor[p];
			var events = placements[p].Events;
			if (cursor < events.Length && events[cursor].Tick < next)
				next = events[cursor].Tick;
		}
		if (_committed >= 0)
		{
			var leads = _state.Song.Sections[_committed].Placements;
			for (var p = 0; p < leads.Length; p++)
			{
				if (!_state.LeadActive[p])
					continue;
				var cursor = _state.LeadCursor[p];
				var events = leads[p].LeadIn;
				if (cursor < events.Length && _leadBase + events[cursor].Tick < next)
					next = _leadBase + events[cursor].Tick;
			}
		}
		_nextEvent = next;
	}

	private void Publish()
	{
		var state = _state;
		var song = state.Song;
		var t = Math.Max(0, _tick + Epsilon);
		_publishedSection = _section;
		_publishedBar = (int)(t / song.TicksPerBar) + 1;
		_publishedBeat = (int)(t % song.TicksPerBar / song.TicksPerBeat) + 1;
		Volatile.Write(ref _publishedAbsoluteBar, Math.Max(0, _bar));
		_publishedTicksLeft = (int)Math.Max(0, song.Sections[_section].LengthTicks - t);
		_publishedPass = _pass;
		Array.Copy(state.Active, state.Published, state.Active.Length);
		var peaks = _core.InstrumentPeak;
		for (var i = 0; i < state.Peaks.Length && i < peaks.Length; i++)
			Volatile.Write(ref state.Peaks[i], peaks[i]);
		for (var track = 0; track < song.Tracks.Length; track++)
		{
			ulong low = 0, high = 0;
			var at = track * 128;
			for (var k = 0; k < 64; k++)
			{
				if (_soundingUntil[at + k] > _frame)
					low |= 1UL << k;
				if (_soundingUntil[at + 64 + k] > _frame)
					high |= 1UL << k;
			}
			Volatile.Write(ref _publishedSounding[track * 2], (long)low);
			Volatile.Write(ref _publishedSounding[track * 2 + 1], (long)high);
		}
	}
}
