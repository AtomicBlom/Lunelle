using System.Runtime.CompilerServices;

namespace BinaryVibrance.Lunelle.Chip;

/// <summary>
/// One period of a <see cref="OperatorKind.Harmonics"/> wave, written from its harmonics' levels and phases, kept as
/// several tables each holding only the first so many harmonics (1, 2, 3, 4, 6, 8, 12 and on, to all of them), so a note
/// plays the table whose top harmonic stays under its rate's Nyquist: no aliasing at any pitch. Every table is scaled by
/// the full wave's peak, so the wave is as loud at every pitch and a wave of one harmonic is as loud as a sine.
/// </summary>
public sealed class HarmonicTable
{
	/// <summary>The most harmonics a wave has.</summary>
	public const int MaxHarmonics = 64;

	/// <summary>Points in each table's period, read with linear interpolation: 32 a cycle of the 64th harmonic, within 60 dB.</summary>
	public const int Size = 2048;

	// The ladder of how many harmonics a table holds: each 1.5 times or so the last, so a note loses little at the top
	private static readonly int[] Ladder = [1, 2, 3, 4, 6, 8, 12, 16, 24, 32, 48, 64];

	private readonly float[][] _tables;
	private readonly int[] _counts;

	private HarmonicTable(float[][] tables, int[] counts)
	{
		_tables = tables;
		_counts = counts;
	}

	/// <summary>The harmonics the full wave holds: its last with a level other than 0.</summary>
	public int Harmonics => _counts[^1];

	/// <summary>
	/// The tables for a wave whose harmonic k (from 1) has level <paramref name="levels"/>[k − 1] and starts
	/// <paramref name="phases"/>[k − 1] of its cycle in (0 where there are none): the sum of level × sin(2π(k t + phase)).
	/// </summary>
	public static HarmonicTable Build(ReadOnlySpan<float> levels, ReadOnlySpan<float> phases)
	{
		var top = levels.Length;
		while (top > 0 && levels[top - 1] == 0f)
			top--;
		top = Math.Max(top, 1);
		var counts = Ladder.Where(c => c < top).Append(top).ToArray();
		var full = new double[Size];
		var tables = new float[counts.Length][];
		var partial = new double[Size];
		var k = 0;
		for (var t = 0; t < counts.Length; t++)
		{
			for (; k < counts[t]; k++)
			{
				var level = k < levels.Length ? levels[k] : 0f;
				if (level == 0f)
					continue;
				var phase = k < phases.Length ? phases[k] : 0f;
				for (var i = 0; i < Size; i++)
					partial[i] += level * Math.Sin(2 * Math.PI * ((k + 1) * (double)i / Size + phase));
			}
			tables[t] = new float[Size + 1];
			for (var i = 0; i < Size; i++)
				tables[t][i] = (float)partial[i];
			if (t == counts.Length - 1)
				partial.CopyTo(full, 0);
		}
		var peak = full.Max(Math.Abs);
		var scale = peak > 0 ? (float)(1 / peak) : 1f;
		foreach (var table in tables)
		{
			for (var i = 0; i < Size; i++)
				table[i] *= scale;
			table[Size] = table[0];
		}
		return new HarmonicTable(tables, counts);
	}

	/// <summary>The table for a wave moving <paramref name="cyclesPerSample"/> of its period a sample: the most harmonics whose top stays under 0.45 of the rate.</summary>
	public float[] For(float cyclesPerSample)
	{
		var t = 0;
		while (t + 1 < _counts.Length && _counts[t + 1] * cyclesPerSample <= 0.45f)
			t++;
		return _tables[t];
	}

	/// <summary>A table's value at <paramref name="phase"/>, in cycles: any value, negative or past 1, wraps.</summary>
	[MethodImpl(MethodImplOptions.AggressiveInlining)]
	public static float At(float[] table, float phase)
	{
		phase -= MathF.Floor(phase);
		var x = phase * Size;
		var i = (int)x;
		if (i >= Size)
			i = Size - 1;
		var a = table[i];
		return a + (table[i + 1] - a) * (x - i);
	}
}
