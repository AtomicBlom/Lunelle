using System.Buffers.Binary;
using System.Text;

namespace Analysis;

/// <summary>PCM WAV files: 8- or 16-bit in, mixed to mono (or one channel); 16-bit mono out. In memory or on disk.</summary>
public static class Wav
{
	/// <summary>The file's samples, mono (the channels' mean), and its rate.</summary>
	public static (double[] Samples, int Rate) Read(string path) => Decode(File.ReadAllBytes(path), path);

	/// <summary>A WAV's samples, mono (the channels' mean) or only its first channel, and its rate.</summary>
	public static (double[] Samples, int Rate) Decode(byte[] data, string name = "WAV", bool firstChannel = false)
	{
		if (data.Length < 12 || Encoding.ASCII.GetString(data, 0, 4) != "RIFF" || Encoding.ASCII.GetString(data, 8, 4) != "WAVE")
			throw new InvalidDataException($"{name} isn't a WAV file");
		int channels = 0, rate = 0, bits = 0;
		for (var at = 12; at + 8 <= data.Length;)
		{
			var id = Encoding.ASCII.GetString(data, at, 4);
			var size = BitConverter.ToInt32(data, at + 4);
			var body = at + 8;
			if (id == "fmt ")
			{
				channels = BitConverter.ToInt16(data, body + 2);
				rate = BitConverter.ToInt32(data, body + 4);
				bits = BitConverter.ToInt16(data, body + 14);
			}
			else if (id == "data")
			{
				if (bits != 8 && bits != 16)
					throw new InvalidDataException($"{name}: {bits}-bit samples (8 or 16 only)");
				var width = bits / 8;
				var frames = Math.Min(size, data.Length - body) / (width * channels);
				var used = firstChannel ? 1 : channels;
				var mono = new double[frames];
				for (var f = 0; f < frames; f++)
				{
					var sum = 0.0;
					for (var c = 0; c < used; c++)
					{
						var p = body + (f * channels + c) * width;
						sum += bits == 16 ? BitConverter.ToInt16(data, p) / 32768.0 : (data[p] - 128) / 128.0;
					}
					mono[f] = sum / used;
				}
				return (mono, rate);
			}
			at = body + size + (size & 1);
		}
		throw new InvalidDataException($"{name} has no sample data");
	}

	/// <summary>The raw bytes of a WAV's sample data, as they are (8-bit samples, say).</summary>
	public static byte[] DataBytes(byte[] data)
	{
		for (var at = 12; at + 8 <= data.Length;)
		{
			var size = BitConverter.ToInt32(data, at + 4);
			if (Encoding.ASCII.GetString(data, at, 4) == "data")
				return data.AsSpan(at + 8, Math.Min(size, data.Length - at - 8)).ToArray();
			at += 8 + size + (size & 1);
		}
		throw new InvalidDataException("no sample data");
	}

	/// <summary>16-bit mono at <paramref name="rate"/>, clipped to full scale.</summary>
	public static void Write(string path, ReadOnlySpan<double> samples, int rate = Dsp.Fs, bool truncate = false) =>
		File.WriteAllBytes(path, Encode(samples, rate, truncate));

	/// <summary>
	/// 16-bit mono at <paramref name="rate"/>: each sample ×32767 rounded half to even (numpy's round) and clipped, or,
	/// with <paramref name="truncate"/>, clipped to ±1 first and truncated (numpy's astype).
	/// </summary>
	public static byte[] Encode(ReadOnlySpan<double> samples, int rate = Dsp.Fs, bool truncate = false)
	{
		var bytes = new byte[44 + samples.Length * 2];
		var s = bytes.AsSpan();
		"RIFF"u8.CopyTo(s);
		BinaryPrimitives.WriteInt32LittleEndian(s[4..], 36 + samples.Length * 2);
		"WAVEfmt "u8.CopyTo(s[8..]);
		BinaryPrimitives.WriteInt32LittleEndian(s[16..], 16);
		BinaryPrimitives.WriteInt16LittleEndian(s[20..], 1);
		BinaryPrimitives.WriteInt16LittleEndian(s[22..], 1);
		BinaryPrimitives.WriteInt32LittleEndian(s[24..], rate);
		BinaryPrimitives.WriteInt32LittleEndian(s[28..], rate * 2);
		BinaryPrimitives.WriteInt16LittleEndian(s[32..], 2);
		BinaryPrimitives.WriteInt16LittleEndian(s[34..], 16);
		"data"u8.CopyTo(s[36..]);
		BinaryPrimitives.WriteInt32LittleEndian(s[40..], samples.Length * 2);
		for (var i = 0; i < samples.Length; i++)
		{
			var v = truncate
				? (short)(Math.Clamp(samples[i], -1, 1) * 32767)
				: (short)Math.Clamp(Math.Round(samples[i] * 32767), -32768, 32767);
			BinaryPrimitives.WriteInt16LittleEndian(s[(44 + 2 * i)..], v);
		}
		return bytes;
	}

	/// <summary>The loop a WAV's smpl chunk gives, its end exclusive, or null where it has none.</summary>
	public static (int Start, int End)? Loop(byte[] data)
	{
		for (var at = 12; at + 8 <= data.Length;)
		{
			var size = BitConverter.ToInt32(data, at + 4);
			if (Encoding.ASCII.GetString(data, at, 4) == "smpl" && size >= 60 && at + 8 + 60 <= data.Length && BitConverter.ToInt32(data, at + 8 + 28) > 0)
				return (BitConverter.ToInt32(data, at + 8 + 44), BitConverter.ToInt32(data, at + 8 + 48) + 1);
			at += 8 + size + (size & 1);
		}
		return null;
	}

	/// <summary>16-bit stereo.</summary>
	public static void WriteStereo(string path, ReadOnlySpan<short> left, ReadOnlySpan<short> right, int rate)
	{
		using var w = new BinaryWriter(File.Create(path));
		Header(w, left.Length * 4, 2, rate, 0);
		for (var i = 0; i < left.Length; i++)
		{
			w.Write(left[i]);
			w.Write(right[i]);
		}
	}

	/// <summary>A 16-bit mono sample, its loop (from <paramref name="loopStart"/> to its end; −1 for none) and root note in a smpl chunk.</summary>
	public static void WriteSample(string path, ReadOnlySpan<short> samples, int loopStart, double? midiRoot, int rate)
	{
		using var w = new BinaryWriter(File.Create(path));
		var looped = loopStart >= 0 && loopStart < samples.Length;
		Header(w, samples.Length * 2, 1, rate, looped ? 68 : 0);
		foreach (var s in samples)
			w.Write(s);
		if (!looped)
			return;
		var root = midiRoot ?? 60;
		var unity = (int)Math.Floor(root);
		w.Write("smpl"u8);
		w.Write(60);
		w.Write(0); // manufacturer
		w.Write(0); // product
		w.Write(1_000_000_000 / rate);
		w.Write(unity);
		w.Write((uint)Math.Min(uint.MaxValue, Math.Round((root - unity) * 4294967296.0)));
		w.Write(0); // SMPTE format
		w.Write(0); // SMPTE offset
		w.Write(1); // loops
		w.Write(0); // sampler data
		w.Write(0); // cue id
		w.Write(0); // forward
		w.Write(loopStart);
		w.Write(samples.Length - 1);
		w.Write(0); // fraction
		w.Write(0); // play count: forever
	}

	private static void Header(BinaryWriter w, int bytes, int channels, int rate, int after)
	{
		w.Write("RIFF"u8);
		w.Write(36 + bytes + after);
		w.Write("WAVEfmt "u8);
		w.Write(16);
		w.Write((short)1);
		w.Write((short)channels);
		w.Write(rate);
		w.Write(rate * 2 * channels);
		w.Write((short)(2 * channels));
		w.Write((short)16);
		w.Write("data"u8);
		w.Write(bytes);
	}
}
