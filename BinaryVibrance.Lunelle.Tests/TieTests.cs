using BinaryVibrance.Lunelle.Chip;
using BinaryVibrance.Lunelle.Music;

namespace BinaryVibrance.Lunelle.Tests;

/// <summary>Ties: a note that slides to its part's end carried on, unbroken, by the next part that opens tied in to it.</summary>
public class TieTests
{
	private static Line.RawNote[] Notes(Line line) => ((Line.Parsed)line.Parse(Meter.FourFour)).Notes;

	// A sine held as long as its note
	private static Patch Tone => Patch.Build("tone", p => p.Out(p.Sine(1f, Env.Adsr(0.002f, 0.01f, 1f, 0.01f))));

	[Test]
	public void A_tie_in_strikes_a_note_or_holds_the_one_sounding()
	{
		var opening = Notes(Line.Quarters("-1 - . ."));
		opening.ShouldHaveSingleItem().TieIn.ShouldBeTrue();
		opening[0].Length.ShouldBe(2 * Ticks.Quarter);

		// The same note already sounding: just a hold
		var held = Notes(Line.Quarters("1 - -1 -"));
		held.ShouldHaveSingleItem().Length.ShouldBe(4 * Ticks.Quarter);
		held[0].TieIn.ShouldBeFalse();
		Notes(Line.Quarters("1 - -2 -")).Length.ShouldBe(2);

		NoteToken.ParseStack("-1/3/5")!.ShouldAllBe(n => n.Tie);
		NoteToken.Stack(NoteToken.ParseStack("-1/3/5")!).ShouldBe("-1/3/5");
		NoteToken.Parse("-b3'")!.Value.ShouldBe(new NoteToken(3, 1, -1, Tie: true));
		NoteToken.ParseStack("1/-3").ShouldBeNull();
	}

	// A held note across two one-bar sections, tied or not: what the second section's note does
	private static float[] Across(string first, string second)
	{
		var song = new Song("ties");
		var track = song.Track("tone", Tone);
		var a = song.Section("a", 1);
		a.Play(track, Line.Quarters(first));
		var b = song.Section("b", 1);
		b.Play(track, Line.Quarters(second));
		a.Then(b);
		using var rig = new MusicRig();
		rig.Player.Play(song);
		rig.Step(2 * MusicRig.Bar);
		return rig.Left();
	}

	[Test]
	public void A_tied_note_carries_on_across_a_section_unbroken()
	{
		// Tied: one note from the first beat to the end of the second section's second beat, never quiet
		var tied = Across("1~ - - -", "-1 - . .");
		MusicRig.Onsets(tied).Count.ShouldBe(1);
		var c4 = 261.63f;
		var edge = MusicRig.Bar - 2_000;
		AudioAnalysis.LevelAt(tied.AsSpan(edge, 4_000), c4, MusicRig.Rate).ShouldBeGreaterThan(0.3f);

		// Not tied: the note stops short of the edge and is struck again after it
		MusicRig.Onsets(Across("1 - - -", "1 - . .")).Count.ShouldBe(2);
	}

	[Test]
	public void A_tie_in_with_nothing_to_carry_on_is_struck()
	{
		// Another note was tied out: the tie in finds nothing of its pitch, and plays
		var other = Across("2~ - - -", "-1 - . .");
		MusicRig.Onsets(other).Count.ShouldBe(1);
		var c4 = 261.63f;
		AudioAnalysis.LevelAt(other.AsSpan(MusicRig.Bar + 4_000, 8_000), c4, MusicRig.Rate).ShouldBeGreaterThan(0.3f);
	}

	[Test]
	public void A_pattern_ties_into_its_own_next_pass()
	{
		// One bar played twice in a two-bar section: its last note ties into its first, a pass later
		var song = new Song("loop");
		var track = song.Track("tone", Tone);
		song.Section("a", 2).Play(track, Line.Quarters("-1 . . 1~"));
		using var rig = new MusicRig();
		rig.Player.Play(song);
		rig.Step(2 * MusicRig.Bar);

		// The last beat's note runs into the second pass's first: onsets at the start and each fourth beat, none where the
		// passes meet
		var onsets = MusicRig.Onsets(rig.Left());
		onsets.Count.ShouldBe(3);
		Math.Abs(onsets[1] - 3 * MusicRig.Beat).ShouldBeLessThan(300);
		Math.Abs(onsets[2] - (MusicRig.Bar + 3 * MusicRig.Beat)).ShouldBeLessThan(300);
	}
}
