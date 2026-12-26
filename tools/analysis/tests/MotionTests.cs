using System.Text.Json.Nodes;
using Analysis.Fit;

namespace Analysis.Tests;

/// <summary>A held note's vibrato and tremolo, measured from its recording and given to every patch.</summary>
public class MotionTests
{
	private const int Rate = 44100;

	// Three harmonics with a vibrato, a tremolo and a slow slide
	private static TargetNote Held(double midi, double cents = 0, double db = 0, double hz = 5.2, double slide = 0, int seed = 0)
	{
		var rng = new Random(seed);
		var x = new double[Rate];
		double phase = 0;
		for (var i = 0; i < x.Length; i++)
		{
			var turn = Math.Sin(2 * Math.PI * hz * i / Rate + 1);
			phase += 2 * Math.PI * Pitch.Hz(midi) * Math.Pow(2, (cents * turn + slide * i / Rate) / 1200) / Rate;
			x[i] = (Math.Sin(phase) + 0.5 * Math.Sin(2 * phase) + 0.2 * Math.Sin(3 * phase)) * 0.3 * Math.Pow(10, db / 2 * turn / 20)
				+ (seed == 0 ? 0 : 0.02 * (rng.NextDouble() - 0.5));
		}
		return TargetNote.From(x, Rate, midi, 15000)!;
	}

	[Test]
	public void A_vibrato_and_a_tremolo_are_measured()
	{
		var motion = Motion.Of([Held(60, 12, 3), Held(72, 12, 3, slide: 30), Held(84, 12, 3, seed: 1)]);
		motion.VibratoHz.ShouldBe(5.2, 0.2);
		motion.VibratoCents.ShouldBe(12, 1.5);
		motion.TremoloHz.ShouldBe(5.2, 0.2);
		motion.TremoloDb.ShouldBe(3, 0.5);
	}

	[Test]
	public void A_still_note_a_slide_and_a_noisy_one_have_none()
	{
		Motion.Of([Held(60), Held(72, slide: 40), Held(84, seed: 2)]).Still.ShouldBeTrue();
		// One note of four with a vibrato is that take's, not the instrument's
		Motion.Of([Held(60, 12), Held(65), Held(72), Held(77)]).VibratoCents.ShouldBe(0);
	}

	[Test]
	public void Lunelle_plays_a_patch_with_the_motion_measured()
	{
		var patch = new Motion(5, 10, 6, 2).Onto(new Genome([new OpGene(1, false, true)], []).ToPatch([1], "", "gate", "gate"));
		var played = TargetNote.From(Listen.Render(patch, 69, 1, 1), Listen.Rate, 69, 15000)!;
		var ((vibratoHz, cents), (tremoloHz, db)) = Motion.Measure(played);
		vibratoHz.ShouldBe(5, 0.2);
		cents.ShouldBe(10, 1.5);
		tremoloHz.ShouldBe(6, 0.2);
		db.ShouldBe(2, 0.4);
	}

	[Test]
	public void One_bad_note_costs_more_than_it_would_on_average()
	{
		OverNotes.Cost([1, 1, 1]).ShouldBe(1, 1e-9);
		OverNotes.Cost([0.5, 0.5, 5]).ShouldBeGreaterThan(OverNotes.Cost([2, 2, 2]));
	}
}
