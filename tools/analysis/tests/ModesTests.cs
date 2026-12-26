using System.Text.Json.Nodes;
using Analysis.Fit;

namespace Analysis.Tests;

/// <summary>Struck resonances: what's read off a recording, the model of the ringing against Lunelle, and the fit.</summary>
public class ModesTests
{
	private const int Rate = 48000;

	// A bar: overtones at ratios no string has, dying before the note, sooner the higher it's played
	private static double[] Bar(double midi)
	{
		var x = new double[Rate];
		foreach (var (ratio, level, decay) in new[] { (1.0, 0.5, 2.5), (2.76, 0.4, 0.5), (5.4, 0.3, 0.2) })
			for (var i = 0; i < x.Length; i++)
				x[i] += level * Math.Pow(10, -3.0 * i / Rate / (decay * Math.Pow(0.7, (midi - 72) / 12))) * Math.Sin(2 * Math.PI * ratio * Pitch.Hz(midi) * i / Rate);
		return x;
	}

	private static Target Struck(params double[] midi) => new()
	{
		Name = "bar", MaxHz = 15000, HeardEnvelope = "adsr 0.002 1.5 0 0.1", ModulatorEnvelope = "adsr 0.002 1.5 0 0.1", HoldSeconds = 1,
		Notes = [.. midi.Select(m => TargetNote.From(Bar(m), Rate, m, 15000)!)],
	};

	[Test]
	public void A_bars_partials_are_read_off_it()
	{
		var found = ModesFit.Partials(Struck(72).Notes[0], 15000).Take(3).OrderBy(p => p.Ratio).ToList();
		found.Select(p => p.Ratio).ShouldBe([1, 2.76, 5.4], 0.02);
		found[0].Decay.ShouldBe(2.5, 0.3);
		found[1].Decay.ShouldBe(0.5, 0.05);
		found[2].Decay.ShouldBe(0.2, 0.03);
		(found[0].Db - found[2].Db).ShouldBe(4.4, 1);
	}

	[Test]
	public void The_model_of_the_ringing_is_Lunelles()
	{
		var bank = new ModesFit.Bank([1, 2.76, 5.4], 2, 72, true);
		double[] u = [0.95, 0.9, 0.85, 0.7, 0.5, 0.35, 0.5, 0.6, 0.3, 0.6];
		var patch = bank.ToPatch(u, "");
		patch["gain"] = -50;
		foreach (var midi in new[] { 55.0, 72, 86 })
			ModesFit.Ringing(bank, u, midi, 15000).Off(Moments.Of(Listen.Render(patch, midi, 1, 1), Rate, 15000)).ShouldBeLessThan(2, $"at {midi}");
	}

	[Test]
	public void The_moments_tell_a_bars_overtone_from_a_strings_and_a_slow_fall_from_a_fast_one()
	{
		Moments Of(double ratio, double decay) => Moments.Of([.. Enumerable.Range(0, Rate).Select(i =>
			Math.Pow(10, -1.5 * i / Rate) * Math.Sin(2 * Math.PI * 1000 * i / Rate) + 0.7 * Math.Pow(10, -3.0 * i / Rate / decay) * Math.Sin(2 * Math.PI * 1000 * ratio * i / Rate))], Rate, 15000);
		Of(2.76, 0.3).Off(Of(2.76, 0.3)).ShouldBe(0, 1e-9);
		Of(2.76, 0.3).Off(Of(2.78, 0.3)).ShouldBeLessThan(1.5);
		Of(2.76, 0.3).Off(Of(3, 0.3)).ShouldBeGreaterThan(3);
		Of(2.76, 0.3).Off(Of(2.76, 2)).ShouldBeGreaterThan(3);
	}

	[Test]
	public void A_bar_is_fitted_by_what_rings()
	{
		var chosen = VoiceFit.Run(Struck(60, 72, 84), new VoiceFitOptions { Open = true, Rounds = 1, Searches = 1 }, TextWriter.Null).Chosen;
		chosen.Label.ShouldStartWith("modes-3");
		chosen.FullCost.ShouldBeLessThan(0.6);
	}

	[Test]
	public void What_holds_isnt_struck_and_a_YM2612_doesnt_ring()
	{
		new Target { Name = "", MaxHz = 1, Notes = [], HeardEnvelope = "adsr 0.02 0 1 0.05", ModulatorEnvelope = "" }.Struck.ShouldBeFalse();
		new Target { Name = "", MaxHz = 1, Notes = [], HeardEnvelope = "decay 0.4", ModulatorEnvelope = "" }.Struck.ShouldBeTrue();
		VoiceFit.Run(Struck(72), new VoiceFitOptions { Rounds = 1, Searches = 1 }, TextWriter.Null).Finalists
			.ShouldAllBe(h => h.Patch["operators"]!.AsArray().All(o => (string?)o!["kind"] != "modes"));
	}
}
