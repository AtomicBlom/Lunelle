using BinaryVibrance.Sirrow.Dsp;
using BinaryVibrance.Lunelle.Chip;
using BinaryVibrance.Lunelle.Music;

namespace BinaryVibrance.Lunelle.Tests;

/// <summary>The sequencer, heard: notes on the clock, parts coming and going on cues, sections in turn, fills, mutes, humanising and swing.</summary>
public class SequencerTests
{
	private static void ShouldBeNear(int actual, int expected, int within = 16) =>
		Math.Abs(actual - expected).ShouldBeLessThanOrEqualTo(within, $"onset at {actual}, expected {expected}");

	private static (Song Song, SongTrack Track, Section Section) Clicks(int bars = 1)
	{
		var song = new Song("clicks");
		var track = song.Track("click", MusicRig.Click);
		var section = song.Section("a", bars);
		return (song, track, section);
	}

	[Test]
	public void Quarter_notes_land_on_the_beats()
	{
		var (song, track, section) = Clicks();
		section.Play(track, Line.Quarters("1 1 1 1"));
		using var rig = new MusicRig();
		rig.Player.Play(song);
		rig.Step(MusicRig.Bar + 10_000);

		var onsets = MusicRig.Onsets(rig.Left());
		onsets.Count.ShouldBe(5);
		for (var i = 0; i < 5; i++)
			ShouldBeNear(onsets[i], i * MusicRig.Beat);
	}

	[Test]
	public void A_part_comes_in_at_the_bar_after_its_cue()
	{
		var cue = new Cue("energy");
		var (song, track, section) = Clicks();
		section.Play(track, Line.Quarters("1 1 1 1")).When(cue.Above(0.5f));
		using var rig = new MusicRig();
		rig.Player.Play(song);
		rig.Step(40_000);
		rig.Player.Set(cue, 1f);
		rig.Step(MusicRig.Bar);

		ShouldBeNear(MusicRig.Onsets(rig.Left())[0], MusicRig.Bar);
	}

	[Test]
	[Arguments(false, true)]
	[Arguments(true, false)]
	public void A_part_holds_on_a_little_past_its_level_unless_cues_are_exact(bool isExact, bool isHeard)
	{
		var (up, down) = (new Cue("up"), new Cue("down"));
		var (song, track, section) = Clicks();
		section.Play(track, Line.Quarters("1 1 1 1")).When(up.Above(0.5f));
		section.Play(track, Line.Quarters("1 1 1 1")).When(down.Below(0.5f));
		using var rig = new MusicRig();
		// Said before it plays, it holds for whatever plays next
		rig.Player.IsExact = isExact;
		rig.Player.Set(up, 0.5f);
		rig.Player.Set(down, 0.5f);
		rig.Player.Play(song);
		rig.Step(MusicRig.Bar / 2);
		rig.Player.Set(up, 0.47f);
		rig.Player.Set(down, 0.53f);
		rig.Step(MusicRig.Bar * 2);

		MusicRig.Onsets(rig.Left()).Exists(static at => at > MusicRig.Bar - 1000).ShouldBe(isHeard);

		// And said while it plays, it is so from the next bar
		rig.Player.IsExact = true;
		rig.Step(MusicRig.Bar * 2);
		MusicRig.Onsets(rig.Left()).Exists(static at => at > MusicRig.Bar * 3).ShouldBeFalse();
	}

	[Test]
	public void An_on_phrase_part_comes_in_where_it_starts_over()
	{
		var cue = new Cue("energy");
		var (song, track, section) = Clicks(bars: 8);
		section.Play(track, Line.Quarters("1 1 1 1 | 1 1 1 1 | 1 1 1 1 | 1 1 1 1")).When(cue.Above(0.5f)).OnPhrase();
		using var rig = new MusicRig();
		rig.Player.Play(song);
		rig.Step(100_000);
		rig.Player.Set(cue, 1f);
		rig.Step(4 * MusicRig.Bar);

		ShouldBeNear(MusicRig.Onsets(rig.Left())[0], 4 * MusicRig.Bar);
	}

	[Test]
	public void An_on_bar_part_stops_at_the_bar_after_its_cue_drops()
	{
		var cue = new Cue("energy", 1f);
		var (song, track, section) = Clicks();
		section.Play(track, Line.Quarters("1 1 1 1")).When(cue.Above(0.5f));
		using var rig = new MusicRig();
		rig.Player.Play(song);
		rig.Step(MusicRig.Bar + 20_000);
		rig.Player.Set(cue, 0f);
		rig.Step(2 * MusicRig.Bar);

		MusicRig.Onsets(rig.Left()).ShouldAllBe(o => o < 2 * MusicRig.Bar);
	}

	[Test]
	public void A_condition_holds_through_a_hovering_cue()
	{
		var cue = new Cue("energy", 1f);
		var (song, track, section) = Clicks();
		section.Play(track, Line.Quarters("1 1 1 1")).When(cue.Above(0.5f));
		using var rig = new MusicRig();
		rig.Player.Play(song);
		rig.Step(MusicRig.Bar / 2);
		rig.Player.Set(cue, 0.47f);
		rig.Step(MusicRig.Bar);
		MusicRig.Onsets(rig.Left()).ShouldContain(o => Math.Abs(o - MusicRig.Bar) <= 16);

		rig.Player.Set(cue, 0.44f);
		rig.Step(MusicRig.Bar);
		MusicRig.Onsets(rig.Left()).ShouldAllBe(o => o < 2 * MusicRig.Bar);
	}

	[Test]
	public void A_parts_level_follows_its_cue()
	{
		var cue = new Cue("energy", 1f);
		var song = new Song("level");
		var track = song.Track("tone", ChipRig.Tone);
		song.Section("a", 1).Play(track, Line.Eighths("1 1 1 1 1 1 1 1")).Level(cue);
		using var rig = new MusicRig();
		rig.Player.Play(song);
		rig.Step(MusicRig.Bar);
		var loud = rig.Rms(0, MusicRig.Bar);
		rig.Player.Set(cue, 0f);
		rig.Step(MusicRig.Rate + MusicRig.Bar);

		var quiet = rig.Rms(MusicRig.Bar + MusicRig.Rate, MusicRig.Bar);
		loud.ShouldBeGreaterThan(20f * quiet);
	}

	[Test]
	public void Sections_follow_their_exits()
	{
		var song = new Song("exits");
		var track = song.Track("tone", ChipRig.Tone);
		var a = song.Section("a", 1);
		a.Play(track, Line.Quarters("1 - - -"));
		var b = song.Section("b", 1);
		b.Play(track, Line.Quarters("8 - - -"));
		a.Then(b);
		b.Then(a);
		using var rig = new MusicRig();
		rig.Player.Play(song);
		rig.Step(3 * MusicRig.Bar);

		rig.Pitch(MusicRig.Bar / 4, MusicRig.Bar / 2).ShouldBe(261.6, 3);
		rig.Pitch(MusicRig.Bar + MusicRig.Bar / 4, MusicRig.Bar / 2).ShouldBe(523.3, 5);
		rig.Pitch(2 * MusicRig.Bar + MusicRig.Bar / 4, MusicRig.Bar / 2).ShouldBe(261.6, 3);
	}

	[Test]
	public void An_exit_on_a_cue_chooses_the_next_section()
	{
		var cue = new Cue("energy");
		var song = new Song("cued exits");
		var track = song.Track("tone", ChipRig.Tone);
		var a = song.Section("a", 1);
		a.Play(track, Line.Quarters("1 - - -"));
		var b = song.Section("b", 1);
		b.Play(track, Line.Quarters("8 - - -"));
		a.Exit(b, cue.Above(0.5f));
		b.Exit(b, cue.Above(0.5f));
		b.Then(a);
		using var rig = new MusicRig();
		rig.Player.Play(song);
		rig.Step(2 * MusicRig.Bar + MusicRig.Bar / 2);
		rig.Player.Set(cue, 1f);
		rig.Step(MusicRig.Bar + MusicRig.Bar / 2);

		rig.Pitch(MusicRig.Bar + MusicRig.Bar / 4, MusicRig.Bar / 2).ShouldBe(261.6, 3);
		rig.Pitch(2 * MusicRig.Bar + MusicRig.Bar / 4, MusicRig.Bar / 2).ShouldBe(261.6, 3);
		rig.Pitch(3 * MusicRig.Bar + MusicRig.Bar / 4, MusicRig.Bar / 2).ShouldBe(523.3, 5);
	}

	[Test]
	public void A_fill_takes_the_sections_last_bar()
	{
		var song = new Song("fill");
		var track = song.Track("tone", ChipRig.Tone);
		song.Section("a", 2).Play(track, Line.Quarters("1 - - -")).EndWith(Line.Quarters("5 - - -"));
		using var rig = new MusicRig();
		rig.Player.Play(song);
		rig.Step(2 * MusicRig.Bar);

		rig.Pitch(MusicRig.Bar / 4, MusicRig.Bar / 2).ShouldBe(261.6, 3);
		rig.Pitch(MusicRig.Bar + MusicRig.Bar / 4, MusicRig.Bar / 2).ShouldBe(392.0, 4);
	}

	[Test]
	public void Mute_solo_and_force()
	{
		static (Song, SongTrack, SongTrack, Placement) Two()
		{
			var song = new Song("two");
			var click = song.Track("click", MusicRig.Click);
			var other = song.Track("other", MusicRig.Click);
			var section = song.Section("a", 1);
			var placement = section.Play(click, Line.Quarters("1 1 1 1"));
			section.Play(other, Line.Quarters(". . . ."));
			return (song, click, other, placement);
		}

		using (var rig = new MusicRig())
		{
			var (song, click, _, _) = Two();
			rig.Player.Play(song);
			rig.Player.Mute(click, true);
			rig.Step(MusicRig.Bar);
			MusicRig.Onsets(rig.Left()).ShouldBeEmpty();
		}
		using (var rig = new MusicRig())
		{
			var (song, _, other, _) = Two();
			rig.Player.Play(song);
			rig.Player.Solo(other, true);
			rig.Step(MusicRig.Bar);
			MusicRig.Onsets(rig.Left()).ShouldBeEmpty();
		}
		using (var rig = new MusicRig())
		{
			var song = new Song("forced");
			var click = song.Track("click", MusicRig.Click);
			var placement = song.Section("a", 1).Play(click, Line.Quarters("1 1 1 1"));
			rig.Player.Play(song);
			rig.Step(MusicRig.Bar / 2);
			rig.Player.Force(placement, PlacementState.Off);
			rig.Step(MusicRig.Bar);
			MusicRig.Onsets(rig.Left()).ShouldAllBe(o => o < MusicRig.Bar);
			rig.Player.Force(placement, PlacementState.On);
			rig.Step(MusicRig.Bar);
			MusicRig.Onsets(rig.Left()).ShouldContain(o => Math.Abs(o - 2 * MusicRig.Bar) <= 16);
		}
	}

	private static float[] Humanised(bool humanise)
	{
		var song = new Song("loose");
		var track = song.Track("click", MusicRig.Click);
		if (humanise)
			track.Humanise(6f, 0.1f);
		song.Section("a", 2).Play(track, Line.Quarters("1 1 1 1"));
		using var rig = new MusicRig();
		rig.Player.Play(song);
		rig.Step(2 * MusicRig.Bar);
		return rig.Left();
	}

	[Test]
	public void Humanising_only_delays_and_plays_the_same_every_time()
	{
		var straight = MusicRig.Onsets(Humanised(false));
		var loose = MusicRig.Onsets(Humanised(true));

		loose.Count.ShouldBe(straight.Count);
		for (var i = 0; i < straight.Count; i++)
		{
			loose[i].ShouldBeGreaterThanOrEqualTo(straight[i]);
			(loose[i] - straight[i]).ShouldBeLessThanOrEqualTo(600);
		}
		Humanised(true).ShouldBe(Humanised(true));
	}

	[Test]
	public void Swing_moves_the_second_eighth()
	{
		var song = new Song("swing");
		var track = song.Track("click", MusicRig.Click).Swing(0.667f);
		song.Section("a", 1).Play(track, Line.Eighths("1 1 . . . . . ."));
		using var rig = new MusicRig();
		rig.Player.Play(song);
		rig.Step(MusicRig.Bar / 2);

		ShouldBeNear(MusicRig.Onsets(rig.Left())[1], 16_000);
	}

	[Test]
	public void A_kit_tracks_pan_places_its_hits_on_top_of_its_pieces_own()
	{
		static (float Left, float Right) Heard(float piecePan, float trackPan)
		{
			var click = Patch.Build("click", p =>
			{
				p.Out(p.Sine(1f, Env.Decay(0.01f)).Fixed(1000f));
				p.Pan(piecePan);
			});
			var song = new Song("kit pan");
			var drums = song.Track("drums", DrumKit.FromPatches("clicks", (Kit.Kick, click, 0))).Pan(trackPan);
			song.Section("a", 1).Play(drums, Beat.Eighths((Kit.Kick, "x.x.x.x.")));
			using var rig = new MusicRig();
			rig.Player.Play(song);
			rig.Step(MusicRig.Bar);
			return (AudioAnalysis.Rms(rig.Left()), AudioAnalysis.Rms(rig.Right()));
		}

		// A track hard right: its hits are silent on the left
		var right = Heard(0f, 1f);
		right.Right.ShouldBeGreaterThan(0.01f);
		right.Left.ShouldBeLessThan(right.Right * 0.001f);
		// Added to the piece's own pan, not put in its place: a piece hard left on a track hard right sits in the middle
		var middle = Heard(-1f, 1f);
		middle.Right.ShouldBeGreaterThan(0.01f);
		middle.Left.ShouldBe(middle.Right, middle.Right * 0.01f);
	}
}
