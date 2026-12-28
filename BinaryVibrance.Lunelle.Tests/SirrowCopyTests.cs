using BinaryVibrance.Lunelle.Chip;
using BinaryVibrance.Sirrow.Dsp;

namespace BinaryVibrance.Lunelle.Tests;

/// <summary>
/// The chip's own copies of what Sirrow keeps private, against Sirrow's: its sine's table and its resonator. One of these
/// failing after a change to Sirrow means the copy (<see cref="Sine"/>, <see cref="ModeBank"/>) must follow it.
/// </summary>
public class SirrowCopyTests
{
	[Test]
	public void The_sines_table_is_the_one_Sirrow_reads()
	{
		// Each step of the table, and between it and the next: a table of another size, or read another way, differs there
		for (var i = 0; i < Sine.Size; i++)
			foreach (var between in (ReadOnlySpan<float>)[0f, 0.25f, 0.5f, 0.8125f])
			{
				var phase = (i + between) / Sine.Size;
				var a = Sine.Table[i];
				(a + (Sine.Table[i + 1] - a) * between).ShouldBe(SineTable.At(phase), $"at {phase:R}");
			}
	}

	[Test]
	public void A_bank_rings_as_Sirrows_resonators_do()
	{
		var random = new Random(2);
		for (var count = 1; count <= Mode.Max; count++)
		{
			var pair = new Pair(count);
			for (var m = 0; m < count; m++)
				pair.Set(m, 110f * (m + 1) * (1f + random.NextSingle()), 0.005f + 0.5f * random.NextSingle(), random.NextSingle());
			// Struck, left to ring, retuned and struck again, over stretches of every length a voice cuts
			for (var length = 0; length <= 64; length++)
			{
				if (length == 40)
					pair.Set(count - 1, 5000f, 0.002f, 0.5f);
				pair.Ring(length, length % 20 < 3 ? random : null);
			}
		}
	}

	[Test]
	public void A_bank_is_still_only_once_it_has_rung_out_and_rings_when_struck_again()
	{
		var pair = new Pair(5);
		for (var m = 0; m < 5; m++)
			pair.Set(m, 200f + 300f * m, 0.02f, 1f);
		pair.Bank.IsStill.ShouldBeTrue();
		for (var again = 0; again < 2; again++)
		{
			pair.Ring(1, new Random(3));
			pair.Bank.IsStill.ShouldBeFalse();
			for (var stretch = 0; stretch < 200; stretch++)
				pair.Ring(64, null);
			pair.Bank.IsStill.ShouldBeTrue();
		}
	}

	[Test]
	public void A_mode_that_rests_is_as_it_was_when_it_is_heard_again()
	{
		var pair = new Pair(6);
		for (var m = 0; m < 6; m++)
			pair.Set(m, 200f + 300f * m, 0.05f, 1f);
		var random = new Random(4);
		pair.Ring(64, random);
		pair.Rest(1);
		pair.Rest(5);
		for (var stretch = 0; stretch < 400; stretch++)
			pair.Ring(64, stretch == 3 ? random : null);
		pair.Bank.IsStill.ShouldBeFalse();   // the resting ones have still to ring out
		pair.Set(1, 510f, 0.05f, 1f);
		pair.Set(5, 1700f, 0.05f, 1f);
		pair.Ring(64, null).ShouldBeGreaterThan(0.01f);
	}

	// A bank beside the same modes as Sirrow's resonators, one at a time
	private sealed class Pair(int count)
	{
		private readonly Resonator[] _ones = new Resonator[count];
		private readonly float[] _gain = new float[count];
		private readonly bool[] _rests = new bool[count];
		private readonly float[] _scratch = new float[64 * Mode.Max];

		public ModeBank Bank { get; } = new();

		public void Set(int mode, float hz, float decaySeconds, float gain)
		{
			_ones[mode].Set(hz, decaySeconds, ChipRig.Rate);
			_gain[mode] = gain;
			_rests[mode] = false;
			Bank.Set(mode, hz, decaySeconds, ChipRig.Rate);
			Bank.SetGain(mode, gain);
		}

		public void Rest(int mode)
		{
			_rests[mode] = true;
			Bank.Rest(mode);
		}

		// Rings both for a stretch, which must agree, and returns its peak
		public float Ring(int length, Random? strike)
		{
			var struck = new float[length];
			if (strike is not null)
				for (var s = 0; s < length; s++)
					struck[s] = strike.NextSingle() * 2f - 1f;
			var expected = new float[length];
			for (var m = 0; m < count; m++)
			{
				if (_rests[m])
					continue;
				for (var s = 0; s < length; s++)
					expected[s] += _gain[m] * _ones[m].Tick(struck[s]);
				_ones[m].Flush();
			}
			var actual = new float[length];
			Bank.Ring(struck, actual, count, _scratch);
			Bits.ShouldBeSame(actual, expected, $"{count} modes for {length}");
			return AudioAnalysis.Peak(actual);
		}
	}
}
