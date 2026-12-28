namespace BinaryVibrance.Lunelle.Chip;

/// <summary>One cycle of a sine: the very table Sirrow's <see cref="Sirrow.Dsp.SineTable"/> reads, for a loop to read it without a call a sample.</summary>
internal static class Sine
{
	public const int Size = 4096;

	public static readonly float[] Table = Make();

	private static float[] Make()
	{
		var table = new float[Size + 1];
		for (var i = 0; i <= Size; i++)
			table[i] = (float)Math.Sin(2 * Math.PI * i / Size);
		return table;
	}
}
