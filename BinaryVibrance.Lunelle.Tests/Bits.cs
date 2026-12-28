namespace BinaryVibrance.Lunelle.Tests;

/// <summary>Comparing samples to the bit, but for the sign of a zero, which is never heard.</summary>
internal static class Bits
{
	public static void ShouldBeSame(ReadOnlySpan<float> actual, ReadOnlySpan<float> expected, string what)
	{
		actual.Length.ShouldBe(expected.Length, what);
		for (var s = 0; s < actual.Length; s++)
			if (actual[s] != expected[s])
				throw new ShouldAssertException($"{what}: sample {s} is {actual[s]:R}, and should be {expected[s]:R}.");
	}
}
