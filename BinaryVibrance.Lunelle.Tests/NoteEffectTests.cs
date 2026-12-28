using BinaryVibrance.Lunelle.Chip;
using BinaryVibrance.Lunelle.Music;

namespace BinaryVibrance.Lunelle.Tests;

/// <summary>A track's note effects: copies of each note, when and how they play, how long they last, and in a file.</summary>
public class NoteEffectTests
{
	// A sine held as long as its note, at the note's pitch
	private static Patch Tone(bool mono = false) => Patch.Build(mono ? "mono tone" : "tone", p =>
	{
		if (mono)
			p.Mono();
		p.Out(p.Sine(1f, Env.Adsr(0.002f, 0.01f, 1f, 0.01f)));
	});

	private static void ShouldBeNear(int actual, int expected, int within = 300) =>
		Math.Abs(actual - expected).ShouldBeLessThanOrEqualTo(within, $"{actual} isn't within {within} of {expected}");

	[Test]
	public void A_time_is_absolute_or_a_division_of_a_note()
	{
		NoteTime.Parse("25ms").Seconds.ShouldBe(0.025, 1e-9);
		NoteTime.Parse("0.1s").Seconds.ShouldBe(0.1, 1e-9);
		NoteTime.Parse("1/16").Ticks.ShouldBe(Ticks.Sixteenth);
		NoteTime.Parse("3/16").Ticks.ShouldBe(3 * Ticks.Sixteenth);
		NoteTime.Parse("1/8.").Ticks.ShouldBe(Ticks.Eighth * 1.5);
		NoteTime.Parse("1/8t").Ticks.ShouldBe(Ticks.Triplet);
		NoteTime.Parse("1/64").Ticks.ShouldBe(60);
		NoteTime.Parse("1/8.").ToString().ShouldBe("1/8.");
		Should.Throw<FormatException>(() => NoteTime.Parse("an eighth"));
		Should.Throw<FormatException>(() => NoteTime.Parse("0/8"));
		Should.Throw<FormatException>(() => NoteTime.Parse("-5ms"));
	}

	private static List<int> Onsets(Action<SongTrack> effects, string notes = "1 . . .", int bars = 2)
	{
		var song = new Song("copies");
		var track = song.Track("click", MusicRig.Click);
		effects(track);
		song.Section("a", bars).Play(track, Line.Quarters(string.Join(" | ", Enumerable.Repeat(notes, bars))));
		using var rig = new MusicRig();
		rig.Player.Play(song);
		rig.Step(bars * MusicRig.Bar);
		return MusicRig.Onsets(rig.Left());
	}

	[Test]
	public void A_copy_plays_its_time_after_its_note_in_beats_or_milliseconds()
	{
		var eighth = Onsets(t => t.Double(NoteCopy.At("1/8")));
		eighth.Count.ShouldBe(4);
		ShouldBeNear(eighth[1], MusicRig.Beat / 2);
		ShouldBeNear(eighth[3], MusicRig.Bar + MusicRig.Beat / 2);

		var absolute = Onsets(t => t.Double(NoteCopy.At("100ms")));
		ShouldBeNear(absolute[1], MusicRig.Rate / 10);
	}

	[Test]
	public void Doubles_in_turn_copy_the_copies_and_repeats_are_spaced_copies()
	{
		// Each double copies what came before it: a note, its copy, and the copies of both
		var twice = Onsets(t => t.Double(NoteCopy.At("1/8")).Double(NoteCopy.At("1/4")), "1 . . .", 1);
		twice.Count.ShouldBe(4);
		ShouldBeNear(twice[1], MusicRig.Beat / 2);
		ShouldBeNear(twice[2], MusicRig.Beat);
		ShouldBeNear(twice[3], MusicRig.Beat * 3 / 2);

		var echo = Onsets(t => t.Repeats(NoteTime.Parse("1/8"), 3), "1 . . .", 1);
		echo.Count.ShouldBe(4);
		for (var k = 1; k <= 3; k++)
			ShouldBeNear(echo[k], k * MusicRig.Beat / 2);
	}

	[Test]
	public void A_copy_rings_on_past_its_sections_end()
	{
		// The last beat's copy falls 3/8 later: past the bar's end, as the section starts over
		var song = new Song("tail");
		var track = song.Track("click", MusicRig.Click).Double(NoteCopy.At("3/8"));
		song.Section("a", 1).Play(track, Line.Quarters(". . . 1"));
		using var rig = new MusicRig();
		rig.Player.Play(song);
		rig.Step(2 * MusicRig.Bar);

		var onsets = MusicRig.Onsets(rig.Left());
		ShouldBeNear(onsets[0], 3 * MusicRig.Beat);
		ShouldBeNear(onsets[1], 3 * MusicRig.Beat + 3 * MusicRig.Beat / 2);
	}

	[Test]
	public void A_copy_rings_on_through_a_jump()
	{
		var song = new Song("jump");
		var track = song.Track("click", MusicRig.Click).Double(NoteCopy.At("1/2"));
		song.Section("a", 4).Play(track, Line.Quarters("1 . . . | . . . . | . . . . | . . . ."));
		var b = song.Section("b", 4);
		b.Play(track, Line.Quarters(". . . . | . . . . | . . . . | . . . ."));
		using var rig = new MusicRig();
		rig.Player.Play(song);
		rig.Step(MusicRig.Beat);
		// A jump waits for the next bar line, after the copy is due
		rig.Player.Jump(b);
		rig.Step(2 * MusicRig.Bar);

		var onsets = MusicRig.Onsets(rig.Left());
		onsets.Count.ShouldBe(2);
		ShouldBeNear(onsets[1], 2 * MusicRig.Beat);
	}

	[Test]
	public void A_copy_is_quieter_by_its_level_and_pitched_by_its_cents_and_transpose()
	{
		var song = new Song("level");
		var track = song.Track("tone", Tone()).Double(NoteCopy.At("1/2").Level(-6f).Transpose(12).Cents(0f));
		song.Section("a", 1).Play(track, Line.Quarters("1 . . ."));
		using var rig = new MusicRig();
		rig.Player.Play(song);
		rig.Step(MusicRig.Bar);

		// Middle C for a beat, then its copy an octave up for a beat
		var c4 = 261.63f;
		var note = rig.Level(2_000, 16_000, c4);
		var copy = rig.Level(2 * MusicRig.Beat + 2_000, 16_000, 2 * c4);
		(copy / note).ShouldBe(0.5f, 0.06f);
	}

	[Test]
	public void A_mono_patchs_copy_plays_on_a_voice_of_its_own()
	{
		// A held note, and its copy an octave up while it still holds: both sound, the note not moved by its copy
		var song = new Song("mono");
		var track = song.Track("tone", Tone(mono: true)).Double(NoteCopy.At("1/4").Transpose(12));
		song.Section("a", 1).Play(track, Line.Quarters("1 - - ."));
		using var rig = new MusicRig();
		rig.Player.Play(song);
		rig.Step(MusicRig.Bar);

		var c4 = 261.63f;
		var both = MusicRig.Beat + 4_000;
		rig.Level(both, 12_000, c4).ShouldBeGreaterThan(0.2f);
		rig.Level(both, 12_000, 2 * c4).ShouldBeGreaterThan(0.2f);
	}

	[Test]
	public void A_copy_gives_way_to_a_parts_note_and_never_takes_its_voice()
	{
		// One voice: a held note's copy finds none free and is lost; the next note takes the voice from a copy
		var song = new Song("voices") { Voices = 1 };
		var track = song.Track("tone", Tone()).Double(NoteCopy.At("1/4").Transpose(12));
		song.Section("a", 1).Play(track, Line.Quarters("1 - - ."));
		using var rig = new MusicRig();
		rig.Player.Play(song);
		rig.Step(MusicRig.Bar);

		var c4 = 261.63f;
		rig.Level(MusicRig.Beat + 4_000, 12_000, c4).ShouldBeGreaterThan(0.2f);
		rig.Level(MusicRig.Beat + 4_000, 12_000, 2 * c4).ShouldBeLessThan(0.02f);
	}

	[Test]
	public void A_copy_can_play_on_another_track()
	{
		var song = new Song("to");
		var quiet = song.Track("quiet", MusicRig.Click).Level(-60f);
		var loud = song.Track("loud", MusicRig.Click).Double(NoteCopy.At("1/8").To(quiet));
		song.Section("a", 1).Play(loud, Line.Quarters("1 . . ."));
		using var rig = new MusicRig();
		rig.Player.Play(song);
		rig.Step(MusicRig.Bar);

		// The copy plays at the quiet track's level: not heard
		MusicRig.Onsets(rig.Left()).Count.ShouldBe(1);
		// A kit's copies go to a track of the same kit
		var open = new Song("kinds");
		var tone = open.Track("tone", MusicRig.Click);
		Should.Throw<ArgumentException>(() => open.Track("drums", DrumKit.FromPatches("clicks", (Kit.Kick, MusicRig.Click, 0))).Double(NoteCopy.At("1/8").To(tone)));
	}

	[Test]
	public void A_hits_copy_on_another_track_sits_where_that_track_does()
	{
		var song = new Song("across");
		var kit = DrumKit.FromPatches("clicks", (Kit.Kick, MusicRig.Click, 0));
		var right = song.Track("right", kit).Pan(1f);
		var drums = song.Track("drums", kit).Pan(-1f).Double(NoteCopy.At("1/8").To(right));
		song.Section("a", 1).Play(drums, Beat.Eighths((Kit.Kick, "x.......")));
		using var rig = new MusicRig();
		rig.Player.Play(song);
		rig.Step(MusicRig.Beat);

		// The hit on the left, as its track is; its copy an eighth later on the right, as the track playing it is
		var left = MusicRig.Onsets(rig.Left());
		left.Count.ShouldBe(1);
		ShouldBeNear(left[0], 0);
		var onRight = MusicRig.Onsets(rig.Right());
		onRight.Count.ShouldBe(1);
		ShouldBeNear(onRight[0], MusicRig.Beat / 2);
	}

	[Test]
	public void A_copy_never_silences_the_hit_it_copies()
	{
		// A piece that chokes itself, hit on the left and copied an eighth later on the right
		var ride = Patch.Build("ride", p => p.Out(p.Sine(1f, Env.Gate).Fixed(1000f)));
		var song = new Song("echoed");
		var drums = song.Track("drums", new DrumKit("cymbals", new DrumKitPiece(Kit.Ride, [], Patch: ride, ChokesItself: true)))
			.Pan(-1f).Double(NoteCopy.At("1/8").Pan(1f));
		song.Section("a", 1).Play(drums, Beat.Eighths((Kit.Ride, "x...x...")));
		using var rig = new MusicRig();
		rig.Player.Play(song);
		rig.Step(MusicRig.Bar);

		// The hit holds on under its copy; the next hit and its copy each take over from their own last, no louder
		var alone = rig.Rms(MusicRig.Beat / 4, MusicRig.Beat / 8);
		alone.ShouldBeGreaterThan(0.01f);
		(rig.Rms(MusicRig.Beat, MusicRig.Beat / 2) / alone).ShouldBe(1f, 0.01f);
		(rig.Rms(MusicRig.Beat * 3, MusicRig.Beat / 2) / alone).ShouldBe(1f, 0.01f);
		var copy = rig.Right().AsSpan();
		(AudioAnalysis.Rms(copy.Slice(MusicRig.Beat * 3, MusicRig.Beat / 2)) / AudioAnalysis.Rms(copy.Slice(MusicRig.Beat, MusicRig.Beat / 2))).ShouldBe(1f, 0.01f);
	}

	[Test]
	public void Humanising_first_the_copies_echo_the_performance()
	{
		static List<int> Played(bool after)
		{
			var song = new Song("loose");
			var track = song.Track("click", MusicRig.Click);
			if (after)
				track.Double(NoteCopy.At("1/8")).Humanise(8f, 0f);
			else
				track.Humanise(8f, 0f).Double(NoteCopy.At("1/8"));
			song.Section("a", 4).Play(track, Line.Quarters("1 . . . | 1 . . . | 1 . . . | 1 . . ."));
			using var rig = new MusicRig();
			rig.Player.Play(song);
			rig.Step(4 * MusicRig.Bar);
			return MusicRig.Onsets(rig.Left());
		}

		// First: each copy exactly an eighth after its (loosened) note. After: the copies loosened on their own
		var first = Played(after: false);
		var after = Played(after: true);
		first.Count.ShouldBe(8);
		after.Count.ShouldBe(8);
		for (var i = 0; i < 8; i += 2)
			ShouldBeNear(first[i + 1] - first[i], MusicRig.Beat / 2, 2);
		Enumerable.Range(0, 4).Any(i => Math.Abs(after[2 * i + 1] - after[2 * i] - MusicRig.Beat / 2) > 2).ShouldBeTrue();
	}

	[Test]
	public void Note_effects_are_read_from_and_written_to_a_file()
	{
		const string file = """
			{
			  "format": "lunelle-song/3", "name": "echoes", "tempo": 120, "scale": "C major",
			  "tracks": [
			    { "name": "click", "patch": "click", "humanise": { "ms": 4, "velocity": 0.1 },
			      "noteEffects": [{ "fx": "double", "copies": [{ "time": "1/64", "cents": 4, "pan": -0.6 }, { "time": "3/16", "level": { "follow": "energy", "from": -24, "to": -6 }, "transpose": 12, "to": "other", "warn": false }] }] },
			    { "name": "other", "patch": "click",
			      "noteEffects": [{ "fx": "double", "time": "1/8", "repeats": 3, "fade": -6, "pan": [-0.6, 0.6] }, { "fx": "humanise", "ms": 3, "velocity": 0 }] }
			  ],
			  "sections": [{ "name": "a", "bars": 1, "chords": "I", "parts": [{ "track": "click", "line": "quarters", "notes": "1 . . ." }] }]
			}
			""";
		var energy = new Cue("energy");
		var bindings = new SongBindings { Patch = n => n == MusicRig.Click.Name ? MusicRig.Click : null, Cue = n => n == "energy" ? energy : null };

		var song = SongFile.Load(file, bindings);
		var click = song.Tracks[0];
		click.NoteEffects.Count.ShouldBe(2);
		click.NoteEffects[0].ShouldBeOfType<NoteHumanise>();
		var copies = click.NoteEffects[1].ShouldBeOfType<NoteDouble>().Copies;
		copies[1].Target.ShouldBe(song.Tracks[1]);
		song.Cues.ShouldContain(energy);
		var other = song.Tracks[1];
		other.NoteEffects[0].ShouldBeOfType<NoteDouble>().Copies.Count.ShouldBe(3);
		other.NoteEffects[1].ShouldBeOfType<NoteHumanise>();

		var written = SongFile.Write(SongFile.ToJson(song));
		written.ShouldContain("\"repeats\": 3");
		written.ShouldContain("\"fx\": \"humanise\"");
		SongFile.Write(SongFile.ToJson(SongFile.Load(written, bindings))).ShouldBe(written);

		Should.Throw<FormatException>(() => SongFile.Load(file.Replace("\"1/64\"", "\"soon\""), bindings)).Message.ShouldContain("isn't a time");
		Should.Throw<FormatException>(() => SongFile.Load(file.Replace("\"to\": \"other\"", "\"to\": \"nobody\""), bindings)).Message.ShouldContain("nobody");
	}
}
