using System.Text.Json;
using System.Text.Json.Nodes;

namespace Analysis.Fit;

/// <summary>
/// A style prior: what a set of real voices does (which structures, which ratios heard operators and modulators take),
/// and the voices themselves as genomes with their numbers, to start a search from. Learned from patch files, so a
/// folder of converted Mega Drive voices makes the search start, and wander, where the console's composers worked.
/// </summary>
public sealed class Prior
{
	public required double[] HeardRatios { get; init; }      // weights over Genome.Ratios
	public required double[] ModulatorRatios { get; init; }
	public required Dictionary<string, int> Shapes { get; init; }
	public required List<(string Name, Genome Genome, double[] Unit)> Voices { get; init; }

	public double SampleRatio(Random rng, bool heard)
	{
		var w = heard ? HeardRatios : ModulatorRatios;
		var r = rng.NextDouble() * w.Sum();
		for (var i = 0; i < w.Length; i++)
			if ((r -= w[i]) <= 0)
				return Genome.Ratios[i];
		return 1;
	}

	/// <summary>A voice as a genome: its sine operators, ratios snapped to the genes', edges and feedback, and its numbers.</summary>
	public static (Genome Genome, double[] Unit)? FromPatch(JsonObject patch)
	{
		if (patch["operators"] is not JsonArray ops || ops.Count is 0 or > Genome.MaxOps)
			return null;
		var names = ops.Select(o => o!["name"]?.GetValue<string>() ?? "").ToList();
		var heardNames = (patch["out"] as JsonArray)?.Select(o => o!["op"]!.GetValue<string>()).ToHashSet() ?? [];
		var genes = new List<OpGene>();
		var edges = new List<(int, int)>();
		var levels = new double[ops.Count];
		var feedback = new double[ops.Count];
		for (var i = 0; i < ops.Count; i++)
		{
			var o = ops[i]!.AsObject();
			if ((o["kind"]?.GetValue<string>() ?? "sine") != "sine" || o["fixed"] is not null)
				return null;
			var ratio = o["ratio"]?.GetValue<double>() ?? 1;
			var snapped = Genome.Ratios.MinBy(r => Math.Abs(Math.Log(r / ratio)));
			feedback[i] = o["feedback"]?.GetValue<double>() ?? 0;
			levels[i] = o["level"]?.GetValue<double>() ?? 1;
			genes.Add(new OpGene(snapped, feedback[i] > 0, heardNames.Contains(names[i])));
			if (o["modulatedBy"] is JsonArray mods)
				foreach (var m in mods)
				{
					var from = names.IndexOf(m!["op"]!.GetValue<string>());
					if (from < 0 || from >= i)
						return null;
					edges.Add((from, i));
					// An index other than the genome's is carried by the modulator's level
					var index = m["index"]?.GetValue<double>() ?? Genome.Index;
					if (Math.Abs(index - Genome.Index) > 1e-3)
						levels[from] *= index / Genome.Index;
				}
		}
		var g = new Genome([.. genes], [.. edges]);
		if (!g.Valid)
			return null;
		var u = new double[g.Dims];
		var at = g.Ops.Length;
		for (var i = 0; i < g.Ops.Length; i++)
		{
			u[i] = Genome.LevelToUnit(Math.Min(levels[i], 1));
			if (g.Ops[i].Feedback)
				u[at++] = Genome.FeedbackToUnit(Math.Min(feedback[i], Genome.MaxFeedback));
		}
		return (g, u);
	}

	public static Prior Learn(IEnumerable<string> patchFiles)
	{
		var heard = Enumerable.Repeat(0.5, Genome.Ratios.Length).ToArray();
		var mods = Enumerable.Repeat(0.5, Genome.Ratios.Length).ToArray();
		var shapes = new Dictionary<string, int>();
		var voices = new List<(string, Genome, double[])>();
		foreach (var file in patchFiles)
		{
			var json = JsonNode.Parse(File.ReadAllText(file))?.AsObject();
			if (json is null || FromPatch(json) is not { } v)
				continue;
			foreach (var o in v.Genome.Ops)
				(o.Heard ? heard : mods)[Array.IndexOf(Genome.Ratios, o.Ratio)] += 1;
			shapes[v.Genome.Shape] = shapes.GetValueOrDefault(v.Genome.Shape) + 1;
			var name = $"{Path.GetFileName(Path.GetDirectoryName(file))}/{Path.GetFileName(file).Replace(".patch.json", "")}";
			voices.Add((name, v.Genome with { Name = name }, v.Unit));
		}
		return new Prior { HeardRatios = heard, ModulatorRatios = mods, Shapes = shapes, Voices = voices };
	}

	public JsonObject ToJson() => new()
	{
		["format"] = "fit-prior/1",
		["heardRatios"] = Weights(HeardRatios),
		["modulatorRatios"] = Weights(ModulatorRatios),
		["shapes"] = new JsonObject(Shapes.OrderByDescending(s => s.Value).Select(s => KeyValuePair.Create(s.Key, (JsonNode?)s.Value))),
		["voices"] = new JsonArray(Voices.Select(v => (JsonNode)new JsonObject
		{
			["name"] = v.Name,
			["patch"] = v.Genome.ToPatch(v.Unit, v.Name, "gate", "gate"),
		}).ToArray()),
	};

	private static JsonObject Weights(double[] w) =>
		new(Genome.Ratios.Select((r, i) => KeyValuePair.Create(r.ToString(System.Globalization.CultureInfo.InvariantCulture), (JsonNode?)Math.Round(w[i], 2))));

	public static Prior Load(string path)
	{
		var j = JsonNode.Parse(File.ReadAllText(path))!.AsObject();
		double[] Read(string key) => [.. Genome.Ratios.Select(r => j[key]![r.ToString(System.Globalization.CultureInfo.InvariantCulture)]!.GetValue<double>())];
		var voices = new List<(string, Genome, double[])>();
		foreach (var v in j["voices"]!.AsArray())
			if (FromPatch(v!["patch"]!.AsObject()) is { } g)
				voices.Add((v["name"]!.GetValue<string>(), g.Genome with { Name = v["name"]!.GetValue<string>() }, g.Unit));
		return new Prior
		{
			HeardRatios = Read("heardRatios"),
			ModulatorRatios = Read("modulatorRatios"),
			Shapes = j["shapes"]!.AsObject().ToDictionary(p => p.Key, p => p.Value!.GetValue<int>()),
			Voices = voices,
		};
	}

	public void Save(string path) => File.WriteAllText(path, ToJson().ToJsonString(new JsonSerializerOptions { WriteIndented = true }));
}
