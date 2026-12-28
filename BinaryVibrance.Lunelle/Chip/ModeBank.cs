using System.Runtime.InteropServices;
using System.Runtime.Intrinsics;

namespace BinaryVibrance.Lunelle.Chip;

/// <summary>
/// The modes of one operator, up to <see cref="Mode.Max"/>, rung together, four at a time: each the two-pole resonator
/// Sirrow's <see cref="Sirrow.Dsp.Resonator"/> is, to the bit.
/// </summary>
internal sealed class ModeBank
{
	private readonly float[] _a1 = new float[Mode.Max], _a2 = new float[Mode.Max], _b0 = new float[Mode.Max];
	private readonly float[] _y1 = new float[Mode.Max], _y2 = new float[Mode.Max];
	private readonly float[] _gain = new float[Mode.Max];
	private readonly int[] _rests = new int[Mode.Max];   // every bit set for a mode that rests

	/// <summary>Whether every mode has rung out: with nothing striking them they stay silent.</summary>
	public bool IsStill { get; private set; } = true;

	public void Clear()
	{
		Array.Clear(_y1);
		Array.Clear(_y2);
		Array.Clear(_a1);
		Array.Clear(_a2);
		Array.Clear(_b0);
		Array.Clear(_gain);
		Array.Clear(_rests);
		IsStill = true;
	}

	/// <summary>As <see cref="Sirrow.Dsp.Resonator.Set"/>.</summary>
	public void Set(int mode, float hz, float decaySeconds, int rate)
	{
		var r = MathF.Exp(-6.9078f / (MathF.Max(decaySeconds, 1e-4f) * rate));
		var w = 2f * MathF.PI * hz / rate;
		_a1[mode] = 2f * r * MathF.Cos(w);
		_a2[mode] = -r * r;
		_b0[mode] = MathF.Sin(w);
	}

	/// <summary>Has <paramref name="mode"/> heard at <paramref name="gain"/>, from where it was if it rested.</summary>
	public void SetGain(int mode, float gain)
	{
		_gain[mode] = gain;
		_rests[mode] = 0;
	}

	/// <summary>Has <paramref name="mode"/> neither heard, struck nor dying away until it is given a gain again.</summary>
	public void Rest(int mode)
	{
		_gain[mode] = 0f;
		_rests[mode] = -1;
	}

	/// <summary>Adds what the first <paramref name="count"/> modes ring, struck by <paramref name="struck"/>, to <paramref name="into"/>;
	/// <paramref name="scratch"/> holds <see cref="Mode.Max"/> samples a frame.</summary>
	public void Ring(ReadOnlySpan<float> struck, Span<float> into, int count, float[] scratch)
	{
		var rung = MemoryMarshal.Cast<float, Vector128<float>>(scratch.AsSpan());
		var still = Vector128<float>.Zero;
		var fours = (count + 3) / 4;
		for (var f = 0; f < fours; f++)
		{
			var a1 = Vector128.Create<float>(_a1.AsSpan(f * 4, 4));
			var a2 = Vector128.Create<float>(_a2.AsSpan(f * 4, 4));
			var b0 = Vector128.Create<float>(_b0.AsSpan(f * 4, 4));
			var gain = Vector128.Create<float>(_gain.AsSpan(f * 4, 4));
			var y1 = Vector128.Create<float>(_y1.AsSpan(f * 4, 4));
			var y2 = Vector128.Create<float>(_y2.AsSpan(f * 4, 4));
			for (int s = 0, at = f; s < struck.Length; s++, at += 2)
			{
				var y = b0 * Vector128.Create(struck[s]) + a1 * y1 + a2 * y2;
				y2 = y1;
				y1 = y;
				rung[at] = gain * y;
			}
			// One that rests is left as it was
			var rests = Vector128.Create<int>(_rests.AsSpan(f * 4, 4)).AsSingle();
			y1 = Vector128.ConditionalSelect(rests, Vector128.Create<float>(_y1.AsSpan(f * 4, 4)), y1);
			y2 = Vector128.ConditionalSelect(rests, Vector128.Create<float>(_y2.AsSpan(f * 4, 4)), y2);
			// Kept out of the denormal range, as a resonator's Flush does
			var least = Vector128.Create(1e-15f);
			y1 = Vector128.AndNot(y1, Vector128.LessThan(Vector128.Abs(y1), least));
			y2 = Vector128.AndNot(y2, Vector128.LessThan(Vector128.Abs(y2), least));
			y1.CopyTo(_y1.AsSpan(f * 4, 4));
			y2.CopyTo(_y2.AsSpan(f * 4, 4));
			still |= y1 | y2;
		}
		IsStill = Vector128.EqualsAll(still, Vector128<float>.Zero);
		// Summed in the modes' order, which is what keeps the bits
		for (int s = 0, at = 0; s < into.Length; s++, at += Mode.Max)
		{
			var sum = into[s];
			for (var m = 0; m < count; m++)
				sum += scratch[at + m];
			into[s] = sum;
		}
	}
}
