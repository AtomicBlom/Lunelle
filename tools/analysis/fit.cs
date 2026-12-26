#!/usr/bin/env dotnet
#:project lib/Analysis.csproj

// Fits Lunelle patches to sounds, and measures the fits. A voice is fitted two ways at once, as operators (a genome: their
// wiring and ratios searched along with their numbers) and as one harmonic wave, and the operators win unless they're far
// off; a drum is fitted by templates. docs/fitter.md has the design. Run from the repository root:
//
//   dotnet run tools/analysis/fit.cs -c Release -- <command> ...
//
// A reference is a WAV, a SoundFont's instrument or sample (file.sf2#name), a target file another tool wrote (.json), or a
// drum in a folder of references (refsDir/piece, beside its refs.json).
//
//   sound <reference> <outDir> [--kind auto|pitched|drum]
//       Fits it. A voice: [--notes 48,60,72] [--open] [--prior p.json] [--rounds n] [--searches n] [--seed n] [--harmonic-only]
//       [--harmonic-penalty x] [--stage snes [--sample-rate hz]] writes outDir/index.html (the listening page), chosen.patch.json, patches/ and wav/.
//       A drum: [--template kick|tom|snare|snare-thud|timpani] [--modes 117,174,...] [--gens n] [--pop n] [--seed n] writes
//       <piece>.patch.json, .fit.json, .wav and its score vs-<piece>.*. Without a template, the one its name says, or
//       the best of them all.
//   judge <reference> <patch.json> ... [--stage snes]
//       Scores patches as a fit of the voice would, without fitting it.
//   score <reference> <candidate.wav | patch.json> <outPrefix>
//       Scores a candidate drum: outPrefix.json (with the picture's data), .console.wav and .clean.wav.
//   rescore <analysisDir> <set>
//       Scores again every candidate a set has scored (drum-scores/<set>/vs-*.json), as they now are.
//   page <analysisDir> <set[=label]> ...
//       The drums' listening page: analysisDir/drum-refs/listen.html.
//   prior <out.json> <patchDir> ...
//       A style prior from a set of voices: their structures, the ratios their operators take, and the voices themselves.
//   sf2 <file.sf2> [inst | samples | extract <regex> <outDir>]
//       A SoundFont's presets (and instruments or samples), or its matching samples taken out as WAVs.
//   play <projectDir> <song> <out.wav> [--export name] [--compare reference.wav]   or   play <projectDir> --all <outDir>
//       Renders a song's export through Lunelle, and compares it with a recording; or every song a project has.
//   check [--midi n] [--patch file.patch.json]
//       The search's fast path against Lunelle, harmonic by harmonic.

using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using Analysis;
using Analysis.Fit;
using BinaryVibrance.Lunelle.Chip;
using BinaryVibrance.Lunelle.Music;
using Pitch = Analysis.Fit.Pitch;

CultureInfo.DefaultThreadCurrentCulture = CultureInfo.CurrentCulture = CultureInfo.InvariantCulture;
var indented = new JsonSerializerOptions { WriteIndented = true };
var rest = args.ToList();

string? Option(string name)
{
	var i = rest.IndexOf(name);
	if (i < 0)
		return null;
	if (i + 1 >= rest.Count)
		throw new ArgumentException($"{name} needs a value");
	var v = rest[i + 1];
	rest.RemoveRange(i, 2);
	return v;
}

bool Flag(string name) => rest.Remove(name);
bool Stage() => Option("--stage") is { } s && (s == "snes" ? true : throw new ArgumentException($"--stage is snes, not {s}"));
static string Line(Heard h, VoiceFitOptions options) =>
	$"{h.Label,-14} weighed {VoiceFit.Weighed(h, options):0.000}  Lunelle {h.FullCost:0.000}  envelope {h.EnvelopeErrorDb:0.0} dB  bright {h.BrightnessOff:+0.00;-0.00}  noise +{h.Noise.Over:0} dB  loud {h.LoudnessOffDb:0} dB  worst note {h.Costs.Max():0.0}";
double[]? Numbers(string? list) => list?.Split(',').Select(double.Parse).ToArray();
void WriteJson(string path, JsonNode node) => File.WriteAllText(path, node.ToJsonString(indented));

try
{
	switch (rest.FirstOrDefault())
	{
		case "sound":
			{
				var kind = Option("--kind") ?? "auto";
				var notes = Numbers(Option("--notes"));
				var seed = int.Parse(Option("--seed") ?? "1");
				var templateName = Option("--template");
				var modes = Numbers(Option("--modes"));
				var gens = int.Parse(Option("--gens") ?? "40");
				var pop = int.Parse(Option("--pop") ?? "8");
				var stage = Stage();
				var sampleRate = Numbers(Option("--sample-rate"))?.Single();
				var options = new VoiceFitOptions
				{
					Seed = seed,
					Rounds = int.Parse(Option("--rounds") ?? "12"),
					Searches = int.Parse(Option("--searches") ?? "3"),
					Open = Flag("--open"),
					SnesStage = stage,
					HarmonicOnly = Flag("--harmonic-only"),
					Prior = Option("--prior") is { } p ? Prior.Load(p) : null,
				};
				if (Option("--harmonic-penalty") is { } penalty)
					options = options with { HarmonicPenalty = double.Parse(penalty) };
				if (rest.Count != 3)
					break;
				var source = Sources.Open(rest[1], templateName is not null || modes is not null ? "drum" : kind, notes, options.SnesStage, sampleRate);
				var outDir = rest[2];
				Directory.CreateDirectory(outDir);
				if (source.Struck is { } struck)
				{
					if (options.SnesStage)
						throw new ArgumentException("--stage is for a voice, and this is fitted as a drum (--kind pitched says it isn't)");
					FitDrum(struck, templateName, modes, outDir, gens, pop, seed);
					return 0;
				}
				var target = source.Pitched!;
				Console.WriteLine(target.Describe());
				var result = VoiceFit.Run(target, options, Console.Out);
				foreach (var h in result.Finalists)
					Console.WriteLine($"  {(h == result.Chosen ? "*" : " ")} {Line(h, options)}  {h.Structure}");
				VoiceFit.Write(outDir, target, result, options);
				Console.WriteLine($"{result.Summary} {Path.GetFullPath(Path.Combine(outDir, "index.html"))}");
				return 0;
			}
		case "judge" when rest.Count >= 3:
			{
				var options = new VoiceFitOptions { SnesStage = Stage() };
				var target = Sources.Open(rest[1], "pitched", null, options.SnesStage).Pitched!;
				foreach (var path in rest.Skip(2))
				{
					var patch = JsonNode.Parse(File.ReadAllText(path))!.AsObject();
					var half = patch["operators"]!.AsArray().Any(o => ((double?)o!["ratio"] ?? 1) % 1 != 0);
					Console.WriteLine($"{Line(Listen.Hear(Path.GetFileName(path), patch, "", double.NaN, half ? 2 : 1, target, options.SnesStage), options)}");
				}
				return 0;
			}
		case "score" when rest.Count == 4:
			{
				var reference = Sources.Open(rest[1], "drum").Struck!;
				var (samples, name) = Candidate(rest[2]);
				Score(reference, samples, name, rest[3]);
				return 0;
			}
		case "rescore" when rest.Count == 3:
			{
				var setDir = Path.Combine(rest[1], "drum-scores", rest[2]);
				foreach (var json in Directory.GetFiles(setDir, "vs-*.json").Order())
				{
					var old = JsonNode.Parse(File.ReadAllText(json))!;
					var (samples, name) = Candidate(Path.Combine(setDir, (string)old["candidate"]!));
					Score(new Reference(Path.Combine(rest[1], "drum-refs"), (string)old["piece"]!), samples, name, json[..^".json".Length]);
				}
				return 0;
			}
		case "page" when rest.Count >= 3:
			Console.WriteLine(DrumPage.Write(rest[1], [.. rest.Skip(2).Select(s => s.Split('=', 2) is [var k, var l] ? (k, l) : (s, s))]));
			return 0;
		case "prior" when rest.Count >= 3:
			{
				var files = rest.Skip(2).SelectMany(d => Directory.EnumerateFiles(d, "*.patch.json", SearchOption.AllDirectories)).ToList();
				var prior = Prior.Learn(files);
				prior.Save(rest[1]);
				Console.WriteLine($"{prior.Voices.Count} voices of {files.Count} files, {prior.Shapes.Count} structures:");
				foreach (var (shape, count) in prior.Shapes.OrderByDescending(s => s.Value).Take(10))
					Console.WriteLine($"  {count,3}  {shape}");
				return 0;
			}
		case "sf2" when rest.Count >= 2:
			{
				var mode = rest.ElementAtOrDefault(2) ?? "";
				if (mode == "extract" && rest.Count != 5)
					break;
				var (lines, extracted) = Sf2.Dump(File.ReadAllBytes(rest[1]), mode, rest.ElementAtOrDefault(3));
				lines.ForEach(Console.WriteLine);
				if (mode == "extract")
					Directory.CreateDirectory(rest[4]);
				foreach (var (name, wav) in extracted)
					File.WriteAllBytes(Path.Combine(rest[4], string.Concat(name.Select(c => Path.GetInvalidFileNameChars().Contains(c) ? '_' : c)) + ".wav"), wav);
				return 0;
			}
		case "play":
			{
				var export = Option("--export") ?? "reference";
				var compare = Option("--compare");
				var all = Flag("--all");
				if (rest.Count != (all ? 3 : 4))
					break;
				return Play(rest[1], all ? null : rest[2], rest[^1], export, compare);
			}
		case "check":
			Check(double.Parse(Option("--midi") ?? "64"), Option("--patch"));
			return 0;
	}
}
catch (Exception e) when (e is ArgumentException or InvalidDataException or IOException or FormatException)
{
	Console.Error.WriteLine(e.Message);
	return 1;
}

Console.Error.WriteLine("""
	fit sound <file.wav | file.sf2#name | target.json | refsDir/piece> <outDir> [--kind auto|pitched|drum] [options]
	fit judge <reference> <patch.json> ...
	fit score <reference> <candidate.wav | patch.json> <outPrefix>
	fit rescore <analysisDir> <set>
	fit page <analysisDir> <set[=label]> ...
	fit prior <out.json> <patchDir> ...
	fit sf2 <file.sf2> [inst | samples | extract <regex> <outDir>]
	fit play <projectDir> <song> <out.wav> [--export name] [--compare reference.wav]  |  fit play <projectDir> --all <outDir>
	fit check [--midi n] [--patch file.patch.json]
	(the head of tools/analysis/fit.cs says what each does)
	""");
return 2;

// A drum by one template, or by each, keeping the one that comes nearest
void FitDrum(Reference reference, string? templateName, double[]? modes, string outDir, int gens, int pop, int seed)
{
	IReadOnlyList<Template> templates;
	if (modes is not null)
		templates = [Templates.Modal(modes)]; // the partials' frequencies, measured, strongest first
	else if (templateName is not null)
		templates = [Templates.All.GetValueOrDefault(templateName) ?? throw new ArgumentException($"--template is one of {string.Join(", ", Templates.All.Keys)}, not {templateName}")];
	else
	{
		templates = [.. Templates.All.Values.Where(t => reference.Piece.Contains(t.Name.Split('-')[0], StringComparison.OrdinalIgnoreCase))];
		if (templates.Count == 0)
			templates = [.. Templates.All.Values];
	}
	var fits = templates.Select(t =>
	{
		Console.WriteLine($"{reference.Piece} as {t.Name}:");
		return (Template: t, Fit: DrumFit.Fit(reference, t, gens, pop, seed, Console.Out));
	}).ToList();
	var (template, (patch, cost, parts, values)) = fits.MinBy(f => f.Fit.Cost);
	var patchPath = Path.Combine(outDir, $"{reference.Piece}.patch.json");
	WriteJson(patchPath, patch);
	WriteJson(Path.Combine(outDir, $"{reference.Piece}.fit.json"), new JsonObject
	{
		["template"] = template.Name,
		["cost"] = cost,
		["parts"] = new JsonObject(parts.Select(p => KeyValuePair.Create<string, JsonNode?>(p.Key, p.Value))),
		["values"] = new JsonObject(values.Select(p => KeyValuePair.Create<string, JsonNode?>(p.Key, p.Value))),
	});
	Console.WriteLine($"{template.Name}, cost {cost:0.00}: {patchPath}");
	var (samples, name) = Candidate(patchPath);
	Score(reference, samples, name, Path.Combine(outDir, $"vs-{reference.Piece}"));
}

// Scores a candidate (its samples at 48 kHz) and writes outPrefix.json, .console.wav and .clean.wav
void Score(Reference reference, double[] cand, string name, string outPrefix)
{
	var report = DrumScore.Compare(reference, cand, name);
	Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(outPrefix))!);
	WriteJson(outPrefix + ".json", DrumScore.ToJson(report));
	Wav.Write(outPrefix + ".console.wav", report.ConsoleCand);
	Wav.Write(outPrefix + ".clean.wav", report.CleanCand);
	var c = report.Console;
	Console.WriteLine($"{reference.Piece} vs {name}: console spectral {c.Spectral:F2} bands {c.Bands:F2} attack {c.Attack:F2} wave {c.Wave:F3}"
		+ (report.Clean.Pitch is { } p ? $" pitch {p:F2} st" : "") + $", level off {report.LevelOffDb:+0.0;-0.0} dB");
}

// A candidate's samples at 48 kHz: a WAV resampled, or a patch rendered (and its render written beside it)
static (double[] Samples, string Name) Candidate(string path)
{
	if (path.EndsWith(".json", StringComparison.OrdinalIgnoreCase))
	{
		var samples = DrumRender.Render(JsonNode.Parse(File.ReadAllText(path))!.AsObject(), 0.8);
		var wav = path.EndsWith(".patch.json", StringComparison.OrdinalIgnoreCase) ? path[..^".patch.json".Length] + ".wav" : Path.ChangeExtension(path, ".wav");
		Wav.Write(wav, samples);
		return (samples, Path.GetFileName(wav));
	}
	var (x, rate) = Wav.Read(path);
	return (Dsp.Resample(x, rate, Dsp.Fs), Path.GetFileName(path));
}

// One song to a file, or every song the project has into a folder
static int Play(string project, string? only, string output, string export, string? compare)
{
	var folder = MusicFolder.FromDirectory(project);
	foreach (var problem in folder.Problems)
		Console.WriteLine($"  problem: {problem}");
	var songs = only is not null ? [(only, output)] : folder.Songs.Select(s => (s.Name, Path.Combine(output, $"{s.Name.Replace('/', '-')}.wav"))).ToList();
	if (only is null)
		Directory.CreateDirectory(output);
	var failed = 0;
	foreach (var (song, outPath) in songs)
	{
		var clock = System.Diagnostics.Stopwatch.StartNew();
		float[] samples;
		ExportResult result;
		try
		{
			samples = SongExport.Render(folder, song, export, null, out result);
		}
		catch (Exception e) when (only is null)
		{
			Console.WriteLine($"{song,-36} failed: {e.Message}");
			failed++;
			continue;
		}
		var frames = (int)result.Frames;
		var left = new double[frames];
		var right = new double[frames];
		for (var i = 0; i < frames; i++)
			(left[i], right[i]) = (samples[2 * i], samples[2 * i + 1]);
		var peak = Math.Max(left.Max(Math.Abs), right.Max(Math.Abs));
		Console.WriteLine($"{song,-36} {frames / (double)result.SampleRate,6:0.0} s rendered in {clock.Elapsed.TotalSeconds:0.0} s, peak {20 * Math.Log10(peak + 1e-12):0.0} dBFS");
		static short[] Pcm(double[] x) => [.. x.Select(v => (short)Math.Clamp(Math.Round(v * 32767), -32768, 32767))];
		Wav.WriteStereo(outPath, Pcm(left), Pcm(right), result.SampleRate);
		if (compare is null || only is null)
			continue;
		var (reference, rate) = Wav.Read(compare);
		// Ours at the reference's rate, by linear interpolation: enough for levels and bands
		var mono = new double[(int)((long)frames * rate / result.SampleRate)];
		for (var i = 0; i < mono.Length; i++)
		{
			var x = i * (double)result.SampleRate / rate;
			var j = Math.Min((int)x, frames - 2);
			var f = x - j;
			mono[i] = ((left[j] + right[j]) * (1 - f) + (left[j + 1] + right[j + 1]) * f) / 2;
		}
		Console.WriteLine(RenderCompare.Compare(mono, reference, rate));
	}
	return failed == 0 ? 0 : 1;
}

// The fast path against Lunelle, harmonic by harmonic, on patches of growing difficulty
static void Check(double midi, string? patchPath)
{
	var cases = new (string Name, Genome G, double[] U)[]
	{
		("sine", new Genome([new OpGene(1, false, true)], []), [1]),
		("2-op", new Genome([new OpGene(2, false, false), new OpGene(1, false, true)], [(0, 1)]), [0.7, 1]),
		("feedback", new Genome([new OpGene(1, true, true)], []), [1, 0.5]),
		("2 carriers", new Genome([new OpGene(3, false, true), new OpGene(1, false, true)], []), [0.8, 1]),
		("alg5", Genome.Algorithm(5, [2, 1, 2, 4]), [0.7, 1, 0.9, 0.8, 0.4]),
		("saw", new Genome([new OpGene(1, false, true, OpKind.Saw)], []), [1]),
		("pulse", new Genome([new OpGene(1, false, true, OpKind.Pulse)], []), [1, 0.5]),
		("saw, low-pass", new Genome([new OpGene(1, false, true, OpKind.Saw)], []) { Filter = FilterKind.LowPass }, [1, 0.5, 0.6]),
		("high ratio", new Genome([new OpGene(15, false, false), new OpGene(1, false, true)], [(0, 1)]), [0.6, 1]),
	};
	if (patchPath is not null && Prior.FromPatch(JsonNode.Parse(File.ReadAllText(patchPath))!.AsObject()) is { } fromFile)
		cases = [(Path.GetFileName(patchPath), fromFile.Genome, fromFile.Unit)];
	foreach (var (name, g, u) in cases)
	{
		var (levels, fb) = g.Numbers(u);
		var (snapped, period) = FastPath.Snap(Pitch.Hz(midi));
		var fast = FastPath.Tone(g, levels, fb, period, 12, 20000);
		if (g.FilterFor(Pitch.Midi(snapped), u) is { } filter)
			fast = filter.Through(fast, snapped, FastPath.Rate);
		var audio = Listen.Render(g.ToPatch(u, name, "gate", "gate"), Pitch.Midi(snapped), 0.6, 0.8);
		var full = Harmonics.FromAudio(audio, Listen.Rate, snapped, Listen.Rate / 10, 12, 20000);
		var fs = fast.Power.Skip(1).Sum();
		var ls = full.Power.Skip(1).Sum();
		Console.WriteLine($"{name,-11} dB by harmonic (fast | Lunelle):");
		Console.WriteLine("   " + string.Join(" ", Enumerable.Range(1, Math.Min(fast.Power.Length, full.Power.Length) - 1)
			.Select(k => $"{10 * Math.Log10(fast.Power[k] / fs + 1e-12),5:0.0}|{10 * Math.Log10(full.Power[k] / ls + 1e-12),5:0.0}")));
	}
}
