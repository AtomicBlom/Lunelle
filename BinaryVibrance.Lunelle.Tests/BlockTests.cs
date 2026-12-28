using System.Numerics;
using BinaryVibrance.Lunelle.Chip;

namespace BinaryVibrance.Lunelle.Tests;

/// <summary>The sums over a block, to the bit what one sample at a time gives, at every length around the processor's width.</summary>
public class BlockTests
{
	private static readonly int Longest = 3 * Vector<float>.Count + 3;

	[Test]
	public void A_block_of_any_length_is_worked_out_as_one_sample_at_a_time()
	{
		var random = new Random(1);
		for (var length = 0; length <= Longest; length++)
		{
			var from = Samples(random, Longest + 2);
			var into = Samples(random, Longest + 2);
			const float Gain = 0.7310586f;
			// From the second sample, so that no block starts where an array does
			Same(into, from, length, static (i, _) => i * Gain, static (i, _) => Block.Scale(i, Gain));
			Same(into, from, length, static (_, f) => Gain * f, static (i, f) => Block.Set(i, f, Gain));
			Same(into, from, length, static (i, f) => i + f * Gain, static (i, f) => Block.Add(i, f, Gain));
		}
	}

	[Test]
	public void The_peak_is_found_wherever_it_is_and_nowhere_else()
	{
		for (var length = 0; length <= Longest; length++)
		{
			// Louder on both sides of the block than in it
			var samples = new float[length + 2];
			samples[0] = samples[^1] = 9f;
			var block = samples.AsSpan(1, length);
			Block.Peak(block).ShouldBe(0f);
			for (var at = 0; at < length; at++)
			{
				block.Fill(0.25f);
				block[at] = -0.5f;
				Block.Peak(block).ShouldBe(0.5f, $"{at} of {length}");
			}
		}
	}

	private delegate void Wide(Span<float> into, ReadOnlySpan<float> from);

	private static void Same(float[] into, float[] from, int length, Func<float, float, float> one, Wide wide)
	{
		var expected = into.ToArray();
		for (var s = 1; s <= length; s++)
			expected[s] = one(into[s], from[s]);
		var actual = into.ToArray();
		wide(actual.AsSpan(1, length), from.AsSpan(1, length));
		Bits.ShouldBeSame(actual, expected, $"a block of {length}");
	}

	private static float[] Samples(Random random, int count)
	{
		var samples = new float[count];
		for (var i = 0; i < count; i++)
			samples[i] = random.NextSingle() * 2f - 1f;
		return samples;
	}
}
