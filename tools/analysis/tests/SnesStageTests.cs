using Analysis.Fit;
using Sources = Analysis.Fit.Sources;

namespace Analysis.Tests;

/// <summary>A voice fitted as heard through the SNES's sample player, on sounds made here.</summary>
public class SnesStageTests
{
	private const int Rate = 48000;

	private static double[] Tone(double f0, double seconds, Func<int, double> level) =>
		[.. Enumerable.Range(0, (int)(seconds * Rate)).Select(i =>
		{
			double sum = 0;
			for (var k = 1; k * f0 < Rate / 2; k++)
				sum += level(k) * Math.Sin(2 * Math.PI * k * f0 * i / Rate);
			return sum * 0.3;
		})];

	private static double Saw(int k) => 1.0 / k;

	// A sawtooth of 32 frames a period, as a sampler holds it
	private static SampleZone SawZone()
	{
		var x = Enumerable.Range(0, 128).Select(i => Enumerable.Range(1, 15).Sum(k => Math.Sin(2 * Math.PI * k * i / 32) / k) * 0.4).ToArray();
		return new SampleZone("saw", x, 16000, Pitch.Midi(500), 0, 128);
	}

	[Test]
	public void The_interpolation_dulls_a_samples_top_and_not_its_bottom()
	{
		SnesStage.Gain(0).ShouldBe(1, 1e-9);
		SnesStage.Gain(0.25).ShouldBeInRange(0.5, 0.75);
		SnesStage.Gain(0.5).ShouldBeInRange(0.1, 0.25);
	}

	// Below the chip's rate, and above it, where harmonics over 15 kHz fold back
	[Test]
	[Arguments(500.0, 16000.0, 1.0)]
	[Arguments(250.0, 8000.0, 1.0)]
	[Arguments(880.0, 42240.0, 1.0)]
	public void A_tones_harmonics_go_through_the_stage_as_its_audio_does(double f0, double sampleRate, double within)
	{
		var audio = Tone(f0, 1, Saw);
		var note = TargetNote.From(audio, Rate, Pitch.Midi(f0), 15000, sampleRate)!;
		var staged = new StagedNote(note);
		var quick = staged.Through(Harmonics.FromAudio(audio, Rate, f0, 4800, staged.Needed, double.MaxValue));
		var full = Harmonics.FromAudio(SnesStage.Through(audio, Rate, sampleRate), SnesStage.Rate, f0, 3200, 60, 15000);
		var (a, b) = (Ear.BandLevels(quick), Ear.BandLevels(full));
		for (var band = 0; band < Ear.Bands; band++)
			if (Math.Max(a[band], b[band]) > -35)
				a[band].ShouldBe(b[band], within, $"band {band}");
	}

	[Test]
	public void The_sample_the_chip_was_given_is_found_by_its_own_harmonics_only_through_the_stage()
	{
		var target = Sources.FromZones("saw", [SawZone()], "adsr 0.002 0 1 0.02", [59, 71], snesStage: true);
		target.Notes[0].Rate.ShouldBe(SnesStage.Rate);
		Heard Loop(bool stage) => HarmonicFit.Run(target, TextWriter.Null, stage).Single(h => h.Label is "loop-60" or "loop-15");
		var through = Loop(true);
		through.FullCost.ShouldBeLessThan(0.1);
		through.Rate.ShouldBe(SnesStage.Rate);
		through.Clean.ShouldNotBeNull();
		var asItIs = Loop(false);
		asItIs.FullCost.ShouldBeGreaterThan(through.FullCost + 0.3);
		asItIs.Clean.ShouldBeNull();
	}

	[Test]
	[Arguments(59)]
	[Arguments(95)]
	public void A_loop_with_a_top_at_half_its_rate_is_still_its_own_harmonics(double midi)
	{
		// Every other frame moved: harmonic 16 of 32 frames. At B6 its frames pass at 64 kHz
		var saw = SawZone();
		var zone = saw with { Samples = [.. saw.Samples.Select((v, i) => v + (i % 2 == 0 ? 0.05 : -0.05))] };
		var target = Sources.FromZones("saw", [zone], "adsr 0.002 0.1 0.5 0.02", [midi], snesStage: true);
		var loop = HarmonicFit.Run(target, TextWriter.Null, snesStage: true).Single(h => h.Label == "loop-15");
		loop.FullCost.ShouldBeLessThan(0.1);
		loop.EnvelopeErrorDb.ShouldBeLessThan(2);
	}

	[Test]
	public void The_notes_harmonics_are_raised_to_what_the_chip_was_given()
	{
		var target = Sources.FromZones("saw", [SawZone()], "adsr 0.002 0 1 0.02", [71], snesStage: true);
		var levels = HarmonicFit.FromNotes(target, snesStage: true);
		for (var k = 1; k <= 12; k++)
			(20 * Math.Log10(levels[k - 1] * k)).ShouldBe(0, 0.5, $"harmonic {k}");
		(20 * Math.Log10(HarmonicFit.FromNotes(target)[11] * 12)).ShouldBeLessThan(-6);
	}

	[Test]
	public void A_top_the_stage_would_hide_is_charged_for_and_a_natural_one_is_not()
	{
		var f0 = 250.0;
		StagedNote Staged(Func<int, double> level, out Harmonics tone)
		{
			var note = TargetNote.From(Tone(f0, 1, level), Rate, Pitch.Midi(f0), 15000, 8000)!;
			tone = note.Tone;
			return new StagedNote(note);
		}
		Staged(Saw, out var saw).Overshoot(saw).ShouldBeLessThan(0.05);
		Staged(k => k * f0 > 5000 ? 0.5 : Saw(k), out var harsh).Overshoot(harsh).ShouldBeGreaterThan(1);
	}

	[Test]
	public void A_recording_goes_through_the_stage_only_with_its_samples_rate()
	{
		var audio = Tone(440, 1, Saw);
		var options = new VoiceFitOptions { SnesStage = true, HarmonicOnly = true };
		Should.Throw<ArgumentException>(() => VoiceFit.Run(Sources.FromRecording("a4", audio, Rate)!, options, TextWriter.Null)).Message.ShouldContain("--sample-rate");
		VoiceFit.Run(Sources.FromRecording("a4", audio, Rate, sampleRate: 16000)!, options, TextWriter.Null).Chosen.Rate.ShouldBe(SnesStage.Rate);
		VoiceFit.Run(Sources.FromRecording("a4", audio, Rate)!, options with { SnesStage = false }, TextWriter.Null).Chosen.Clean.ShouldBeNull();
	}

	[Test]
	public void The_search_and_Lunelle_agree_through_the_stage()
	{
		var target = Sources.FromZones("saw", [SawZone()], "adsr 0.002 0 1 0.02", [71], snesStage: true);
		var result = VoiceFit.Run(target, new VoiceFitOptions { Rounds = 1, SnesStage = true }, TextWriter.Null);
		result.Chosen.Harmonic.ShouldBeFalse();
		foreach (var h in result.Finalists.Where(h => !h.Harmonic))
			h.FullCost.ShouldBe(h.FastCost, 0.25, h.Structure);
	}

	[Test]
	public void A_seed_gives_the_same_fit_again()
	{
		var target = Sources.FromZones("saw", [SawZone()], "adsr 0.002 0 1 0.02", [71]);
		string Fit() => VoiceFit.Run(target, new VoiceFitOptions { Rounds = 1, Seed = 3 }, TextWriter.Null).Chosen.Patch.ToJsonString();
		Fit().ShouldBe(Fit());
	}

	[Test]
	public void A_target_file_keeps_its_samples_rate()
	{
		var dir = Directory.CreateTempSubdirectory("fit-tests-").FullName;
		try
		{
			var path = Path.Combine(dir, "saw.target.json");
			Sources.FromZones("saw", [SawZone()], "adsr 0.002 0 1 0.02", [59, 71], snesStage: true).Save(path);
			var read = Target.Load(path);
			read.Notes.Select(n => Math.Round(n.SampleRate!.Value)).ShouldBe([Math.Round(16000 * Math.Pow(2, (59 - Pitch.Midi(500)) / 12)), Math.Round(16000 * Math.Pow(2, (71 - Pitch.Midi(500)) / 12))]);
			// A file from before it was written has it from the loop
			File.WriteAllLines(path, File.ReadAllLines(path).Where(l => !l.Contains("sampleRate")).Select(l => l));
			var text = File.ReadAllText(path);
			File.WriteAllText(path, System.Text.RegularExpressions.Regex.Replace(text, @""",(\s*\})", "\"$1"));
			Target.Load(path).Notes[1].SampleRate!.Value.ShouldBe(read.Notes[1].SampleRate!.Value, 1);
		}
		finally
		{
			Directory.Delete(dir, recursive: true);
		}
	}
}
