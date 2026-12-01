using BinaryVibrance.Lunelle.Chip;
using BinaryVibrance.Lunelle.Music;

namespace BinaryVibrance.Lunelle.Tests;

/// <summary>A part's variation items (Part.Choose) and lead-ins (Placement.LeadIn): music that plays only where it's needed.</summary>
public class LeadInTests
{
	private const float C4 = 261.63f, E4 = 329.63f, G4 = 392.00f, A4 = 440.00f;

	// A sine held as long as its note
	private static Patch Tone => Patch.Build("tone", p => p.Out(p.Sine(1f, Env.Adsr(0.002f, 0.01f, 1f, 0.01f))));

	// The level of a pitch over beat `beat` (from 0) of the render
	private static float At(MusicRig rig, int beat, float hz) => rig.Level(beat * MusicRig.Beat + 2_000, MusicRig.Beat - 4_000, hz);

	[Test]
	public void A_variation_item_plays_the_option_picked_each_time_round()
	{
		// Two bars played again and again: a bar of C, then a bar ending on option 1 (E) the first time, option 2 (G) the next
		var song = new Song("choose");
		var tone = song.Track("tone", Tone);
		var end = song.Variation("end", 2, VariationPick.Cycle);
		var a = song.Section("a", 2);
		a.Play(tone, Part.Sequence((Line.Quarters("1 1 1 1"), 1), (Part.Choose(end, Line.Quarters("1 1 1 3"), Line.Quarters("1 1 1 5")), 1)));
		using var rig = new MusicRig();
		rig.Player.Play(song);
		rig.Step(6 * MusicRig.Bar);

		At(rig, 7, E4).ShouldBeGreaterThan(0.3f);
		At(rig, 7, G4).ShouldBeLessThan(0.05f);
		At(rig, 15, G4).ShouldBeGreaterThan(0.3f);
		At(rig, 15, E4).ShouldBeLessThan(0.05f);
		At(rig, 23, E4).ShouldBeGreaterThan(0.3f);
		At(rig, 6, C4).ShouldBeGreaterThan(0.3f);
	}

	[Test]
	public void A_choice_wants_an_option_for_each_and_all_alike_in_length()
	{
		var song = new Song("choose");
		var tone = song.Track("tone", Tone);
		var end = song.Variation("end", 2, VariationPick.Cycle);
		Should.Throw<ArgumentException>(() => Part.Choose(end, Line.Quarters("3")));
		Should.Throw<ArgumentException>(() => Part.Choose(end, Line.Quarters("3"), Part.Choose(end, Line.Quarters("3"), Line.Quarters("5"))));
		Should.Throw<NotationException>(() => song.Section("a", 1).Play(tone, Part.Choose(end, Line.Quarters("3"), Line.Quarters("5 5"))));
	}

	// Two two-bar sections, a then b; b's tone part has a lead-in on its last beat (A), and a bass track plays on through
	private static (Song Song, Section A, Section B) Pickup()
	{
		var song = new Song("pickup");
		var tone = song.Track("tone", Tone);
		var bass = song.Track("bass", Tone).Octave(2);
		var a = song.Section("a", 2);
		a.Play(tone, Line.Quarters("1 1 1 1"));
		a.Play(bass, Line.Quarters("5 5 5 5"));
		var b = song.Section("b", 2);
		b.Play(tone, Line.Quarters("3 3 3 3")).LeadIn(Line.Quarters(". . . 6"));
		b.Play(bass, Line.Quarters("5 5 5 5"));
		b.Then(a);
		return (song, a, b);
	}

	[Test]
	public void A_lead_in_takes_its_track_in_the_bar_before_its_section()
	{
		var (song, a, b) = Pickup();
		a.Then(b);
		using var rig = new MusicRig();
		rig.Player.Play(song);
		rig.Step(3 * MusicRig.Bar);

		// Not in a's first bar: its own note
		At(rig, 3, C4).ShouldBeGreaterThan(0.3f);
		At(rig, 3, A4).ShouldBeLessThan(0.05f);
		// a's last bar: its own notes, then the lead-in's A on the last beat in place of a's C
		At(rig, 6, C4).ShouldBeGreaterThan(0.3f);
		At(rig, 7, A4).ShouldBeGreaterThan(0.3f);
		At(rig, 7, C4).ShouldBeLessThan(0.05f);
		// The bass plays on under it
		At(rig, 7, 98.00f).ShouldBeGreaterThan(0.3f);
		// Then b
		At(rig, 8, E4).ShouldBeGreaterThan(0.3f);
	}

	[Test]
	public void A_lead_in_plays_before_its_section_comes_round_again_but_not_at_the_songs_start()
	{
		// b alone, playing itself again: its lead-in on the last beat of each pass, and nothing before the first
		var song = new Song("again");
		var tone = song.Track("tone", Tone);
		song.Section("b", 1).Play(tone, Line.Quarters("3 3 3 3")).LeadIn(Line.Quarters(". . . 6"));
		using var rig = new MusicRig();
		rig.Player.Play(song);
		rig.Step(2 * MusicRig.Bar);

		At(rig, 0, E4).ShouldBeGreaterThan(0.3f);
		At(rig, 3, A4).ShouldBeGreaterThan(0.3f);
		At(rig, 3, E4).ShouldBeLessThan(0.05f);
		At(rig, 4, E4).ShouldBeGreaterThan(0.3f);
	}

	[Test]
	public void A_song_with_lead_ins_chooses_its_next_section_as_the_last_bar_starts()
	{
		// a goes to c while the cue is high, else b; the cue goes high halfway through a's last bar: too late, b comes
		// (with its lead-in), and c only after
		var energy = new Cue("energy");
		var (song, a, b) = Pickup();
		var c = song.Section("c", 1);
		c.Play(song.Tracks[0], Line.Quarters("5 5 5 5"));
		a.Exit(c, energy.Above(0.5f));
		a.Then(b);
		using var rig = new MusicRig();
		rig.Player.Play(song);
		rig.Step(MusicRig.Bar + 2 * MusicRig.Beat);
		rig.Player.Set(energy, 1f);
		rig.Step(MusicRig.Bar);

		At(rig, 7, A4).ShouldBeGreaterThan(0.3f);
		At(rig, 8, E4).ShouldBeGreaterThan(0.3f);
		At(rig, 8, G4).ShouldBeLessThan(0.05f);
	}

	[Test]
	public void A_section_coming_again_keeps_its_pick_through_its_last_bar_while_its_lead_in_plays_the_next()
	{
		// The next pass is chosen (and its variation picked) as the last bar starts, for a lead-in on another track; the bar
		// still playing keeps the pick it started with: E the first time, G the second
		var song = new Song("again");
		var tone = song.Track("tone", Tone);
		var other = song.Track("other", Tone).Octave(2);
		var end = song.Variation("end", 2, VariationPick.Cycle);
		var a = song.Section("a", 2);
		a.Play(tone, Part.Sequence((Line.Quarters("1 1 1 1"), 1), (Part.Choose(end, Line.Quarters("1 1 1 3"), Line.Quarters("1 1 1 5")), 1)));
		a.Play(other, Line.Quarters("1 . . .")).LeadIn(Line.Quarters(". . . 5"));
		using var rig = new MusicRig();
		rig.Player.Play(song);
		rig.Step(4 * MusicRig.Bar);

		At(rig, 7, E4).ShouldBeGreaterThan(0.3f);
		At(rig, 7, G4).ShouldBeLessThan(0.05f);
		At(rig, 7, 98.00f).ShouldBeGreaterThan(0.3f);
		At(rig, 15, G4).ShouldBeGreaterThan(0.3f);
		At(rig, 15, E4).ShouldBeLessThan(0.05f);
	}

	[Test]
	public void A_tool_drawing_a_part_sees_only_the_option_picked()
	{
		// One bar ending on E the first time round and G the next: drawn, option 1 until it plays, then the pass's own
		var song = new Song("drawn");
		var tone = song.Track("tone", Tone);
		var end = song.Variation("end", 2, VariationPick.Cycle);
		var placement = song.Section("a", 1).Play(tone, Part.Choose(end, Line.Quarters("1 1 1 3"), Line.Quarters("1 1 1 5")));
		using var rig = new MusicRig();
		float Last() => rig.Player.SectionPatternOf(placement).Events.MaxBy(e => e.Tick).Note;

		rig.Player.SectionPatternOf(placement).Events.Count.ShouldBe(4);
		Last().ShouldBe(64f);
		rig.Player.Play(song);
		rig.Step(MusicRig.Bar / 2);
		Last().ShouldBe(64f);
		rig.Step(MusicRig.Bar);
		Last().ShouldBe(67f);
		rig.Player.Pattern(placement).Events.Count.ShouldBe(4);
	}
}
