using System.Text;
using System.Text.Json.Nodes;
using Analysis.Fit;
using Sources = Analysis.Fit.Sources;

namespace Analysis.Tests;

/// <summary>What a fit aims at, and how it chooses, on sounds made here.</summary>
public class FitTests
{
	private const int Rate = 32000;

	// Harmonics at 1/k: `periods` of them, `period` samples each
	private static double[] Wave(int period, int periods, int harmonics = 6) =>
		[.. Enumerable.Range(0, period * periods).Select(i => Enumerable.Range(1, harmonics).Sum(k => Math.Sin(2 * Math.PI * k * i / period) / k) * 0.4)];

	private static JsonObject Patch(params string[] kinds) => new()
	{
		["operators"] = new JsonArray([.. kinds.Select(k => (JsonNode)new JsonObject { ["kind"] = k })]),
	};

	private static Heard Heard(string label, double cost, params string[] kinds) => new(label, "", double.NaN, Patch(kinds), [], cost, 0, 0, []);

	[Test]
	public void An_operator_patch_is_chosen_over_a_harmonic_wave_that_is_nearer()
	{
		var options = new VoiceFitOptions();
		var operators = Heard("fm", 0.7, "sine", "sine", "sine", "sine");
		VoiceFit.Choose([Heard("wave", 0.0, "harmonics"), operators], options).ShouldBe(operators);
	}

	[Test]
	public void A_harmonic_wave_is_the_fallback_when_no_operator_patch_comes_near()
	{
		var wave = Heard("wave", 0.5, "harmonics");
		VoiceFit.Choose([Heard("fm", 1.4, "sine", "sine", "sine", "sine"), wave], new VoiceFitOptions()).ShouldBe(wave);
	}

	[Test]
	public void Of_operator_patches_that_sound_alike_the_simpler_is_chosen()
	{
		var two = Heard("two", 0.31, "sine", "sine");
		VoiceFit.Choose([Heard("four", 0.30, "sine", "sine", "sine", "sine"), two], new VoiceFitOptions()).ShouldBe(two);
	}

	[Test]
	public void A_loop_gives_its_harmonics_exactly()
	{
		var (levels, _, share) = HarmonicFit.FromLoop(new LoopWave(Wave(64, 2), 64))!.Value;
		for (var k = 1; k <= 6; k++)
			levels[k - 1].ShouldBe(1.0 / k, 1e-9);
		levels[6].ShouldBe(0, 1e-9);
		share.ShouldBe(1, 1e-9);
	}

	[Test]
	public void A_period_is_found_and_noise_has_none()
	{
		Pitch.Period(Wave(100, 50))!.Value.ShouldBe(100, 0.05);
		Pitch.LoopPeriod(Wave(64, 1))!.Value.ShouldBe(64, 1e-9);
		var rng = new Random(1);
		Pitch.Period(Enumerable.Range(0, 5000).Select(_ => rng.NextDouble() - 0.5).ToArray()).ShouldBeNull();
	}

	[Test]
	public void A_recording_gives_its_note_and_its_fall()
	{
		// A4 falling 12 dB a second
		var x = Enumerable.Range(0, 48000).Select(i => Math.Sin(2 * Math.PI * 440 * i / 48000) * Math.Pow(10, -12.0 * i / 48000 / 20)).ToArray();
		var target = Sources.FromRecording("a4", x, 48000)!;
		target.Notes.Single().Midi.ShouldBe(69, 0.05);
		var words = target.HeardEnvelope.Split(' ');
		words[5].ShouldBe("fall");
		double.Parse(words[6], System.Globalization.CultureInfo.InvariantCulture).ShouldBe(5, 0.2);
	}

	[Test]
	public void What_a_reference_is_is_told_from_its_name_its_loop_and_its_pitch() => InFolder(dir =>
	{
		var loop = Pcm(Wave(64, 4));
		Wav.WriteSample(Path.Combine(dir, "lead.wav"), loop, 64, null, Rate);
		var lead = Sources.Open(Path.Combine(dir, "lead.wav")).Pitched!;
		lead.Notes.Length.ShouldBe(3);
		lead.Notes[1].Midi.ShouldBe(Pitch.Midi(Rate / 64.0), 0.01);
		lead.Loop!.Period.ShouldBe(64, 1e-6);

		Wav.WriteSample(Path.Combine(dir, "snare-2.wav"), loop, 64, null, Rate);
		Sources.Open(Path.Combine(dir, "snare-2.wav")).Struck!.Piece.ShouldBe("snare-2");

		var rng = new Random(1);
		Wav.Write(Path.Combine(dir, "burst.wav"), [.. Enumerable.Range(0, 24000).Select(_ => rng.NextDouble() - 0.5)]);
		Sources.Open(Path.Combine(dir, "burst.wav")).Pitched.ShouldBeNull();
		Should.Throw<InvalidDataException>(() => Sources.Open(Path.Combine(dir, "burst.wav"), "pitched"));
	});

	[Test]
	public void A_target_file_reads_back_as_it_was_written() => InFolder(dir =>
	{
		var zone = new SampleZone("saw", Wave(64, 4), Rate, Pitch.Midi(Rate / 64.0), 64, 256);
		var target = Sources.FromZones("saw", [zone], "adsr 0.01 0.1 0.5 0.02 steady", [60, 72]);
		var path = Path.Combine(dir, "saw.target.json");
		target.Save(path);
		var read = Sources.Open(path).Pitched!;
		read.Notes.Select(n => n.Midi).ShouldBe([60, 72]);
		read.HeardEnvelope.ShouldBe(target.HeardEnvelope);
		read.ModulatorEnvelope.ShouldBe("adsr 0.01 0 1 0.02");
		read.Loop!.Period.ShouldBe(64, 1e-9);
		for (var b = 0; b < Ear.Bands; b++)
			if (target.Notes[0].Bands[b] > -40)
				read.Notes[0].Bands[b].ShouldBe(target.Notes[0].Bands[b], 0.1);
	});

	[Test]
	public void A_SoundFont_instrument_gives_its_zones_and_envelope()
	{
		var (zones, envelope) = Sf2.Instrument(TinySoundFont(), "Lead");
		var zone = zones.ShouldHaveSingleItem();
		(zone.Name, zone.Rate, zone.RootMidi, zone.LoopStart, zone.LoopEnd).ShouldBe(("Saw", 32000, 71.0, 64, 256));
		(zone.LowKey, zone.HighKey).ShouldBe((48, 84));
		envelope.ShouldBe("adsr 0.5 0.061 0.5012 0.25 steady");
		Sf2.Dump(TinySoundFont()).Lines[1].ShouldBe("presets 0 instruments 1 samples 1");
		Should.Throw<ArgumentException>(() => Sf2.Instrument(TinySoundFont(), "Bass"));
	}

	[Test]
	public void A_voice_is_fitted_both_ways_and_the_simplest_tone_goes_to_an_operator()
	{
		// A pure tone: the YM2612's structures reach it, so the wave, which holds it exactly, is still not chosen
		var zone = new SampleZone("tone", Wave(64, 4, harmonics: 1), Rate, Pitch.Midi(Rate / 64.0), 64, 256);
		var target = Sources.FromZones("tone", [zone], "adsr 0.002 0 1 0.02", [71]);
		var options = new VoiceFitOptions { Rounds = 1, Searches = 1 };
		var result = VoiceFit.Run(target, options, TextWriter.Null);
		result.Finalists.ShouldContain(h => h.Harmonic);
		result.Chosen.Harmonic.ShouldBeFalse();
		result.Chosen.FullCost.ShouldBeLessThan(0.3);
	}

	private static short[] Pcm(double[] x) => [.. x.Select(v => (short)Math.Round(v * 32767))];

	private static void InFolder(Action<string> test)
	{
		var dir = Directory.CreateTempSubdirectory("fit-tests-").FullName;
		try
		{
			test(dir);
		}
		finally
		{
			Directory.Delete(dir, recursive: true);
		}
	}

	// One instrument of one looped sample: attack 0.5 s, sustain 6 dB down, release 0.25 s, keys 48 to 84, root 71
	private static byte[] TinySoundFont()
	{
		static byte[] Bytes(Action<BinaryWriter> write)
		{
			var m = new MemoryStream();
			using (var w = new BinaryWriter(m))
				write(w);
			return m.ToArray();
		}
		static byte[] Chunk(string id, byte[] body) => Bytes(w =>
		{
			w.Write(Encoding.ASCII.GetBytes(id));
			w.Write(body.Length);
			w.Write(body);
			if ((body.Length & 1) != 0)
				w.Write((byte)0);
		});
		static byte[] List(string type, params byte[][] chunks) => Chunk("LIST", [.. Encoding.ASCII.GetBytes(type), .. chunks.SelectMany(c => c)]);
		static byte[] Name(string s) => Encoding.ASCII.GetBytes(s.PadRight(20, '\0'));

		var pcm = Pcm(Wave(64, 4));
		(int Op, int Amount)[] generators = [(43, 48 | 84 << 8), (34, -1200), (37, 60), (36, 0), (38, -2400), (58, 71), (54, 1), (53, 0)];
		var body = new[]
		{
			List("INFO", Chunk("ifil", [2, 0, 1, 0])),
			List("sdta", Chunk("smpl", Bytes(w => { foreach (var s in pcm) w.Write(s); }))),
			List("pdta",
				Chunk("phdr", Bytes(w => { w.Write(Name("EOP")); w.Write(new byte[18]); })),
				Chunk("pbag", new byte[4]), Chunk("pmod", new byte[10]), Chunk("pgen", new byte[4]),
				Chunk("inst", Bytes(w => { w.Write(Name("Lead")); w.Write((ushort)0); w.Write(Name("EOI")); w.Write((ushort)1); })),
				Chunk("ibag", Bytes(w => { w.Write(0); w.Write((ushort)generators.Length); w.Write((ushort)0); })),
				Chunk("imod", new byte[10]),
				Chunk("igen", Bytes(w => { foreach (var (op, amount) in generators) { w.Write((ushort)op); w.Write((ushort)amount); } w.Write(0); })),
				Chunk("shdr", Bytes(w =>
				{
					w.Write(Name("Saw"));
					foreach (var v in new[] { 0, pcm.Length, 64, 256, 32000 })
						w.Write(v);
					w.Write((byte)60); w.Write((byte)0); w.Write((ushort)0); w.Write((ushort)1);
					w.Write(Name("EOS")); w.Write(new byte[26]);
				}))),
		}.SelectMany(b => b).ToArray();
		return Chunk("RIFF", [.. "sfbk"u8, .. body]);
	}
}
