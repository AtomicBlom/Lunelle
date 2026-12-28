using System.Numerics;
using System.Runtime.InteropServices;

namespace BinaryVibrance.Lunelle.Chip;

/// <summary>
/// Sums and products over a block, as many samples at once as the processor takes. Each sample is worked out by itself,
/// with the same operations in the same order as one at a time, so a render is the same to the bit at every width.
/// </summary>
internal static class Block
{
	/// <summary>Each of <paramref name="block"/> times <paramref name="gain"/>.</summary>
	public static void Scale(Span<float> block, float gain)
	{
		var wide = MemoryMarshal.Cast<float, Vector<float>>(block);
		var by = new Vector<float>(gain);
		for (var i = 0; i < wide.Length; i++)
			wide[i] *= by;
		for (var s = wide.Length * Vector<float>.Count; s < block.Length; s++)
			block[s] *= gain;
	}

	/// <summary><paramref name="into"/> set to <paramref name="from"/> times <paramref name="gain"/>.</summary>
	public static void Set(Span<float> into, ReadOnlySpan<float> from, float gain)
	{
		from = from[..into.Length];
		var wide = MemoryMarshal.Cast<float, Vector<float>>(into);
		var source = MemoryMarshal.Cast<float, Vector<float>>(from);
		var by = new Vector<float>(gain);
		for (var i = 0; i < wide.Length; i++)
			wide[i] = by * source[i];
		for (var s = wide.Length * Vector<float>.Count; s < into.Length; s++)
			into[s] = gain * from[s];
	}

	/// <summary><paramref name="from"/> times <paramref name="gain"/> added to <paramref name="into"/>.</summary>
	public static void Add(Span<float> into, ReadOnlySpan<float> from, float gain)
	{
		from = from[..into.Length];
		var wide = MemoryMarshal.Cast<float, Vector<float>>(into);
		var source = MemoryMarshal.Cast<float, Vector<float>>(from);
		var by = new Vector<float>(gain);
		for (var i = 0; i < wide.Length; i++)
			wide[i] += source[i] * by;
		for (var s = wide.Length * Vector<float>.Count; s < into.Length; s++)
			into[s] += from[s] * gain;
	}

	/// <summary>The largest magnitude in <paramref name="block"/>.</summary>
	public static float Peak(ReadOnlySpan<float> block)
	{
		var wide = MemoryMarshal.Cast<float, Vector<float>>(block);
		var most = Vector<float>.Zero;
		for (var i = 0; i < wide.Length; i++)
			most = Vector.Max(most, Vector.Abs(wide[i]));
		var peak = 0f;
		for (var i = 0; i < Vector<float>.Count; i++)
			peak = MathF.Max(peak, most[i]);
		for (var s = wide.Length * Vector<float>.Count; s < block.Length; s++)
			peak = MathF.Max(peak, MathF.Abs(block[s]));
		return peak;
	}
}
