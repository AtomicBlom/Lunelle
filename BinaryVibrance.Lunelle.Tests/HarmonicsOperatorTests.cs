using BinaryVibrance.Lunelle;
using BinaryVibrance.Lunelle.Chip;
using BinaryVibrance.Sirrow.Dsp;

namespace BinaryVibrance.Lunelle.Tests;

/// <summary>The harmonic wave: its harmonics at the levels given, free of aliasing at a high note, and kept by its file.</summary>
public class HarmonicsOperatorTests
{
	private static float[] Play(Patch patch, float note, double seconds = 0.6)
	{
		using var rig = new ChipRig();
		var instrument = rig.Chip.AddInstrument(patch);
		rig.Chip.NoteOn(instrument, note, 1f);
		rig.Seconds(seconds);
		return rig.Left(0.1, seconds - 0.1);
	}

	// A sinusoid's amplitude at hz, from a Hann-windowed DFT at exactly that frequency
	private static double Amplitude(float[] x, double hz)
	{
		double re = 0, im = 0, sum = 0;
		for (var i = 0; i < x.Length; i++)
		{
			var w = 0.5 - 0.5 * Math.Cos(2 * Math.PI * i / (x.Length - 1));
			var a = 2 * Math.PI * hz * i / ChipRig.Rate;
			re += x[i] * w * Math.Cos(a);
			im -= x[i] * w * Math.Sin(a);
			sum += w;
		}
		return 2 * Math.Sqrt(re * re + im * im) / sum;
	}

	[Test]
	public void One_harmonic_is_a_sine()
	{
		var sine = Play(Patch.Build("sine", p => p.Out(p.Sine(1f, Env.Gate))), 57);
		var wave = Play(Patch.Build("wave", p => p.Out(p.Harmonics([1f], 1f, Env.Gate))), 57);

		var most = 0f;
		for (var i = 0; i < sine.Length; i++)
			most = MathF.Max(most, MathF.Abs(sine[i] - wave[i]));

		most.ShouldBeLessThan(2e-3f);
	}

	[Test]
	public void Its_harmonics_stand_as_given()
	{
		var x = Play(Patch.Build("wave", p => p.Out(p.Harmonics([1f, 0.5f, 0f, 0.25f], 1f, Env.Gate))), 57);
		var hz = Units.NoteToHz(57);
		var first = Amplitude(x, hz);

		(Amplitude(x, 2 * hz) / first).ShouldBeInRange(0.48, 0.52);
		(Amplitude(x, 3 * hz) / first).ShouldBeLessThan(0.005);
		(Amplitude(x, 4 * hz) / first).ShouldBeInRange(0.24, 0.26);
	}

	[Test]
	public void A_high_note_drops_the_harmonics_past_Nyquist_rather_than_folding_them()
	{
		// A saw's 64 harmonics at C7: past the eighth they would fold back between the harmonics
		var saw = Enumerable.Range(1, 64).Select(k => 1f / k).ToArray();
		var x = Play(Patch.Build("saw", p => p.Out(p.Harmonics(saw, 1f, Env.Gate))), 96);
		var hz = Units.NoteToHz(96);

		var total = x.Average(v => (double)v * v);
		var harmonic = Enumerable.Range(1, (int)(ChipRig.Rate / 2 / hz)).Sum(k => Math.Pow(Amplitude(x, k * hz), 2) / 2);

		(1 - harmonic / total).ShouldBeLessThan(0.005);
	}

	[Test]
	public void It_is_modulated_and_fed_back_as_a_sine_is()
	{
		var plain = Play(Patch.Build("plain", p => p.Out(p.Harmonics([1f, 0.3f], 1f, Env.Gate))), 57);
		var modulated = Play(Patch.Build("fm", p =>
		{
			var mod = p.Sine(3f, Env.Gate, 0.5f);
			p.Out(p.Harmonics([1f, 0.3f], 1f, Env.Gate).ModulatedBy(mod, 2f).Feedback(0.5f));
		}), 57);
		var hz = Units.NoteToHz(57);

		// Sidebands at the carrier ± the modulator: the fourth harmonic, which the plain wave hasn't
		(Amplitude(modulated, 4 * hz) / Amplitude(modulated, hz)).ShouldBeGreaterThan(0.05);
		(Amplitude(plain, 4 * hz) / Amplitude(plain, hz)).ShouldBeLessThan(0.005);
	}

	[Test]
	public void Its_file_and_code_keep_its_harmonics_and_phases()
	{
		var patch = Patch.Build("wave", p => p.Out(p.Harmonics([1f, 0.5f, 0.25f], 2f, Env.Gate, 0.8f, phases: [0f, 0.25f, 0.5f])));

		var read = PatchFile.Read(PatchFile.Write(PatchSpec.From(patch)));
		var op = read.Operators[0];
		op.Kind.ShouldBe(OperatorKind.Harmonics);
		op.Harmonics.ShouldBe([1f, 0.5f, 0.25f]);
		op.HarmonicPhases.ShouldBe([0f, 0.25f, 0.5f]);
		op.Ratio.ShouldBe(2f);

		var again = Play(read.ToPatch(), 57);
		var first = Play(patch, 57);
		again.ShouldBe(first);

		PatchCode.Write(patch).ShouldContain("p.Harmonics([1f, 0.5f, 0.25f], 2f, Env.Gate, 0.8f, phases: [0f, 0.25f, 0.5f])");
	}

	[Test]
	[Arguments(0, false, "1 to 64")]
	[Arguments(65, false, "1 to 64")]
	[Arguments(3, true, "harmonic")]
	public void A_wave_without_harmonics_to_play_is_refused(int count, bool silent, string message)
	{
		var levels = Enumerable.Repeat(silent ? 0f : 1f, count).ToArray();
		Should.Throw<PatchException>(() => Patch.Build("bad", p => p.Out(p.Harmonics(levels, 1f, Env.Gate))))
			.Message.ShouldContain(message);
	}

	[Test]
	public void A_phase_for_some_harmonics_and_not_others_is_refused() =>
		Should.Throw<PatchException>(() => Patch.Build("bad", p => p.Out(p.Harmonics([1f, 0.5f], 1f, Env.Gate, phases: [0f]))))
			.Message.ShouldContain("phases");
}
