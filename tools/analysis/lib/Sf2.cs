using System.Buffers.Binary;
using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace Analysis;

/// <summary>A SoundFont 2's presets, instruments and samples: listed, taken out as WAVs, or an instrument read as zones to fit.</summary>
public static class Sf2
{
	private static readonly Encoding Latin1 = Encoding.Latin1;

	private static IEnumerable<(string Id, int Offset, int Size)> Chunks(byte[] data, int off, int end)
	{
		while (off < end)
		{
			var id = Latin1.GetString(data, off, 4);
			var size = (int)BinaryPrimitives.ReadUInt32LittleEndian(data.AsSpan(off + 4));
			yield return (id, off + 8, size);
			off += 8 + size + (size & 1);
		}
	}

	private static string Name(ReadOnlySpan<byte> b)
	{
		var z = b.IndexOf((byte)0);
		return Latin1.GetString(z >= 0 ? b[..z] : b);
	}

	/// <summary>A string as Python's repr shows it: quoted, its control characters escaped.</summary>
	private static string Repr(string s)
	{
		var q = s.Contains('\'') && !s.Contains('"') ? '"' : '\'';
		var b = new StringBuilder().Append(q);
		foreach (var c in s)
			b.Append(c switch
			{
				'\\' => "\\\\",
				'\t' => "\\t",
				'\n' => "\\n",
				'\r' => "\\r",
				_ when c == q => "\\" + c,
				_ when c < ' ' || c is >= '\x7f' and <= '\xa0' || c == '\xad' => $"\\x{(int)c:x2}",
				_ => c.ToString(),
			});
		return b.Append(q).ToString();
	}

	private sealed record Sample(string Name, int Start, int End, int LoopStart, int LoopEnd, int Rate, int Pitch, int Correction, int Type);

	/// <summary>
	/// The listing (its INFO, then each preset and its instruments; with mode "inst" each instrument's zones, with
	/// "samples" each sample), and with mode "extract" each sample whose name matches <paramref name="pattern"/>, as a
	/// 16-bit WAV.
	/// </summary>
	public static (List<string> Lines, List<(string Name, byte[] Wav)> Extracted) Dump(byte[] data, string mode = "", string? pattern = null)
	{
		var bank = Read(data);
		var (lists, phdr, pbag, pgen, inst, ibag, igen, shdr) = bank;
		var lines = new List<string>();

		var info = new List<string>();
		foreach (var (id, o, s) in Chunks(data, lists["INFO"].Item1, lists["INFO"].Item2))
			info.Add($"{Repr(id)}: {Repr(Latin1.GetString(data, o, s).TrimEnd('\0'))}");
		lines.Add("INFO {" + string.Join(", ", info) + "}");

		lines.Add($"presets {phdr.Count - 1} instruments {inst.Count - 1} samples {shdr.Count - 1}");
		for (var i = 0; i < phdr.Count - 1; i++)
		{
			var insts = new List<string>();
			for (var b = phdr[i].Bag; b < phdr[i + 1].Bag; b++)
				for (var g = pbag[b]; g < pbag[b + 1]; g++)
					if (pgen[g].Op == 41)
						insts.Add(Repr(inst[pgen[g].Amount].Name));
			lines.Add($"P {phdr[i].Bank,3}:{phdr[i].Prog,3} {phdr[i].Name,-20} -> [{string.Join(", ", insts)}]");
		}
		if (mode == "inst")
		{
			for (var i = 0; i < inst.Count - 1; i++)
			{
				var zones = new List<string>();
				for (var b = inst[i].Bag; b < inst[i + 1].Bag; b++)
				{
					var z = new List<string>();
					for (var g = ibag[b]; g < ibag[b + 1]; g++)
					{
						var (op, amt) = igen[g];
						z.Add(op switch
						{
							53 => $"'s': {Repr(shdr[(ushort)amt].Name)}",
							43 => $"'key': ({amt & 0xff}, {(amt >> 8) & 0xff})",
							58 => $"'root': {amt}",
							54 => $"'loop': {amt}",
							_ => $"{op}: {amt}",
						});
					}
					zones.Add("{" + string.Join(", ", z) + "}");
				}
				lines.Add($"I {inst[i].Name} [{string.Join(", ", zones)}]");
			}
		}
		if (mode == "samples")
			foreach (var s in shdr.SkipLast(1))
				lines.Add($"S {s.Name,-22} len={s.End - s.Start,7} loop={s.LoopStart - s.Start}-{s.LoopEnd - s.Start} rate={s.Rate} root={s.Pitch} corr={s.Correction} type={s.Type}");
		var extracted = new List<(string, byte[])>();
		if (mode == "extract")
		{
			var re = new Regex(pattern ?? "");
			var so = SampleData(data, lists);
			foreach (var s in shdr.SkipLast(1))
			{
				if (!re.IsMatch(s.Name))
					continue;
				var pcm = data.AsSpan(so + s.Start * 2, (s.End - s.Start) * 2);
				var samples = new double[pcm.Length / 2];
				for (var i = 0; i < samples.Length; i++)
					samples[i] = BinaryPrimitives.ReadInt16LittleEndian(pcm[(2 * i)..]) / 32767.0;
				var wav = Wav.Encode(samples, s.Rate);
				pcm.CopyTo(wav.AsSpan(44));
				extracted.Add((s.Name, wav));
				lines.Add($"wrote {s.Name} {s.End - s.Start} {s.Rate} root {s.Pitch}");
			}
		}
		return (lines, extracted);
	}
	private sealed record Bank(
		Dictionary<string, (int, int)> Lists,
		List<(string Name, ushort Prog, ushort Bank, ushort Bag)> Presets, List<ushort> PresetBags, List<(ushort Op, ushort Amount)> PresetGenerators,
		List<(string Name, ushort Bag)> Instruments, List<ushort> InstrumentBags, List<(ushort Op, short Amount)> InstrumentGenerators,
		List<Sample> Samples);

	private static Bank Read(byte[] data)
	{
		if (Latin1.GetString(data, 0, 4) != "RIFF" || Latin1.GetString(data, 8, 4) != "sfbk")
			throw new InvalidDataException("not a SoundFont 2");
		var lists = new Dictionary<string, (int, int)>();
		foreach (var (id, o, s) in Chunks(data, 12, data.Length))
			if (id == "LIST")
				lists[Latin1.GetString(data, o, 4)] = (o + 4, o + s);
		var pdta = new Dictionary<string, byte[]>();
		foreach (var (id, o, s) in Chunks(data, lists["pdta"].Item1, lists["pdta"].Item2))
			pdta[id] = data.AsSpan(o, s).ToArray();

		List<T> Recs<T>(string name, int size, Func<ReadOnlySpan<byte>, T> read)
		{
			var b = pdta[name];
			var list = new List<T>();
			for (var i = 0; i + size <= b.Length; i += size)
				list.Add(read(b.AsSpan(i, size)));
			return list;
		}
		static ushort U16(ReadOnlySpan<byte> b, int at) => BinaryPrimitives.ReadUInt16LittleEndian(b[at..]);
		static int U32(ReadOnlySpan<byte> b, int at) => (int)BinaryPrimitives.ReadUInt32LittleEndian(b[at..]);

		return new(lists,
			Recs("phdr", 38, b => (Name(b[..20]), U16(b, 20), U16(b, 22), U16(b, 24))),
			Recs("pbag", 4, b => U16(b, 0)),
			Recs("pgen", 4, b => (U16(b, 0), U16(b, 2))),
			Recs("inst", 22, b => (Name(b[..20]), U16(b, 20))),
			Recs("ibag", 4, b => U16(b, 0)),
			Recs("igen", 4, b => (U16(b, 0), BinaryPrimitives.ReadInt16LittleEndian(b[2..]))),
			Recs("shdr", 46, b => new Sample(Name(b[..20]), U32(b, 20), U32(b, 24), U32(b, 28), U32(b, 32), U32(b, 36), b[40], (sbyte)b[41], U16(b, 44))));
	}

	private static int SampleData(byte[] data, Dictionary<string, (int, int)> lists)
	{
		foreach (var (id, o, _) in Chunks(data, lists["sdta"].Item1, lists["sdta"].Item2))
			if (id == "smpl")
				return o;
		throw new InvalidDataException("the SoundFont has no sample data");
	}

	/// <summary>
	/// An instrument (or, where none has the name, a sample) as zones to fit, with its volume envelope as Lunelle writes one:
	/// the first zone's, its attack, hold and decay, sustain and release. What a preset adds, the filter and the
	/// modulation aren't read.
	/// </summary>
	public static (IReadOnlyList<Fit.SampleZone> Zones, string Envelope) Instrument(byte[] data, string name)
	{
		var bank = Read(data);
		var so = SampleData(data, bank.Lists);

		Fit.SampleZone Zone(Sample s, Dictionary<int, short> g)
		{
			int G(int op, int fallback) => g.TryGetValue(op, out var v) ? v : fallback;
			var pcm = data.AsSpan(so + s.Start * 2, (s.End - s.Start) * 2);
			var samples = new double[pcm.Length / 2];
			for (var i = 0; i < samples.Length; i++)
				samples[i] = BinaryPrimitives.ReadInt16LittleEndian(pcm[(2 * i)..]) / 32768.0;
			// 58 the root key, 51 and 52 the coarse and fine tuning, 54 the loop's mode, 43 the keys
			var root = G(58, -1) is >= 0 and var r ? r : s.Pitch <= 127 ? s.Pitch : 60;
			var tuned = root - s.Correction / 100.0 - G(51, 0) - G(52, 0) / 100.0;
			var looped = (G(54, 0) & 1) != 0;
			var keys = (ushort)G(43, 0x7F00);
			return new(s.Name, samples, s.Rate, tuned, looped ? s.LoopStart - s.Start : -1, looped ? s.LoopEnd - s.Start : -1, keys & 0xFF, keys >> 8);
		}

		var at = bank.Instruments.FindIndex(i => i.Name == name);
		if (at < 0 || at >= bank.Instruments.Count - 1)
		{
			// A sample on its own is looped where its header gives a loop
			if (bank.Samples.SkipLast(1).FirstOrDefault(s => s.Name == name) is not { } lone)
				throw new ArgumentException($"the SoundFont has no instrument or sample named \"{name}\" (fit sf2 lists them)");
			var hasLoop = lone.LoopEnd - lone.LoopStart > 8;
			return ([Zone(lone, new() { [54] = (short)(hasLoop ? 1 : 0) })], "adsr 0.002 0 1 0.02");
		}
		var zones = new List<Fit.SampleZone>();
		Dictionary<int, short> global = [], envelope = [];
		for (var b = bank.Instruments[at].Bag; b < bank.Instruments[at + 1].Bag; b++)
		{
			var g = new Dictionary<int, short>(global);
			for (var i = bank.InstrumentBags[b]; i < bank.InstrumentBags[b + 1]; i++)
				g[bank.InstrumentGenerators[i].Op] = bank.InstrumentGenerators[i].Amount;
			// A first zone with no sample holds what the others start from
			if (!g.TryGetValue(53, out var sample))
			{
				if (zones.Count == 0)
					global = g;
				continue;
			}
			if (zones.Count == 0)
				envelope = g;
			zones.Add(Zone(bank.Samples[(ushort)sample], g));
		}
		if (zones.Count == 0)
			throw new InvalidDataException($"the instrument \"{name}\" plays no sample");
		return (zones, Envelope(envelope));
	}

	// Times are in timecents, the sustain in centibels down, the decay the time to fall 100 dB
	private static string Envelope(Dictionary<int, short> g)
	{
		double Seconds(int op) => Math.Pow(2, (g.TryGetValue(op, out var v) ? v : (short)-12000) / 1200.0);
		static string F(double v) => v.ToString("0.####", CultureInfo.InvariantCulture);
		var down = Math.Clamp((g.TryGetValue(37, out var s) ? s : 0) / 10.0, 0, 100);
		var decay = down == 0 ? 0 : Seconds(35) + Seconds(36) * down / 100;
		return $"adsr {F(Math.Max(0.001, Seconds(34)))} {F(decay)} {F(Math.Pow(10, -down / 20))} {F(Math.Max(0.005, Seconds(38)))}{(decay > 0 ? " steady" : "")}";
	}
}
