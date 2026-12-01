using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;

using BinaryVibrance.Lunelle.Chip;

namespace BinaryVibrance.Lunelle.Music;

/// <summary>
/// A song as a file, <c>lunelle-song/3</c> (format 2): everything a <see cref="Song"/> is, its patches, kits, cues and
/// macros named, written a part to a line. In a project, a song's id is its path (<c>Songs/open-road.song.json</c> is
/// <c>open-road</c>), and the project's resolver (<see cref="Format.Resolver"/>) writes in its patterns, finds its
/// sounds and gives it its id as its <c>"name"</c> before this reads it. Lunelle's music generator turns the same file into the C# a person would have written; at run
/// time <see cref="Load"/> builds it with the names bound by a <see cref="SongBindings"/>.
/// <code>
/// {
///   "format": "lunelle-song/3",
///   "tempo": 108,
///   "scale": "G major",
///   "groups": [{ "name": "wide", "effects": [{ "fx": "chorus", "mix": 0.4 }] }],
///   "variations": [{ "name": "fill", "options": 3, "pick": "shuffle" }],
///   "tracks": [
///     { "name": "drums", "kit": "general", "level": -9, "humanise": { "ms": 6, "velocity": 0.1 } },
///     { "name": "keys", "patch": "electric-piano", "group": "wide", "level": -5 }
///   ],
///   "sections": [
///     {
///       "name": "cruise", "bars": 8, "chords": "I | I | IV | I",
///       "parts": [
///         { "track": "keys", "line": "eighths", "notes": "5 - 3 5 6 - 5 3", "onPhrase": true, "name": "the tune" },
///         { "track": "drums", "beat": "eighths", "rows": { "kick": "x... x.x.", "snare": "..x. ..xo" }, "when": "intensity > 0.25" }
///       ],
///       "exits": [{ "when": "intensity > 0.7", "then": "open" }, { "then": "cruise" }]
///     }
///   ]
/// }
/// </code>
/// A track's defaults (octave 4, level 0, no pan, no looseness, straight time) and a song's (4/4, 32 voices) are left
/// out. A part is a line (<c>"line": "eighths", "notes"</c>, <c>"overChords"</c>, <c>"octave"</c>), a beat
/// (<c>"beat"</c>, <c>"rows"</c>), a strum (<c>"strum"</c>, <c>"notes"</c>, <c>"voicing"</c>, <c>"spread"</c>) or code
/// (<c>"part": { "code": "Name" }</c>); a whole placement can be code (<c>"code": "Name"</c>). Conditions are
/// <see cref="ConditionText"/>'s. As a section ends the song goes where the first of its <c>"exits"</c> whose condition
/// holds says, the last of them with no <c>"when"</c> where it has one, or plays it again where none holds
/// (<see cref="Section.Exits"/>). <c>"variations"</c> are the song's own picks between options (<see cref="Song.Variation"/>),
/// picked afresh as a section that names them starts and named in conditions as choices are (<c>"fill is 2"</c>), each
/// <c>{ "name", "options", "pick" }</c> (<c>"random"</c>, the default, <c>"cycle"</c> or <c>"shuffle"</c>) with
/// <c>"weights"</c>, one an option, for picking at random; <c>"hooks": ["OnBuilt"]</c> hands the built song to code of the game's own. A
/// </summary>
public static class SongFile
{
	/// <summary>The format this writes and reads.</summary>
	public const string Format = "lunelle-song/3";

	private static readonly (string Name, Func<Note, Scale> Make)[] Scales =
	[
		("major", Scale.Major), ("minor", Scale.Minor), ("dorian", Scale.Dorian), ("phrygian", Scale.Phrygian),
		("lydian", Scale.Lydian), ("mixolydian", Scale.Mixolydian), ("harmonic minor", Scale.HarmonicMinor),
		("pentatonic major", Scale.PentatonicMajor), ("pentatonic minor", Scale.PentatonicMinor), ("blues", Scale.Blues),
	];

	private static readonly string[] NoteNames = ["C", "C#", "D", "D#", "E", "F", "F#", "G", "G#", "A", "A#", "B"];

	/// <summary>The roots a file's <c>"scale"</c> may start with, C to B in sharps: "C", "C#", … "B".</summary>
	public static IReadOnlyList<string> ScaleRoots => NoteNames;

	/// <summary>The scales a file's <c>"scale"</c> may name after its root: "major", "minor", "dorian", … "blues".</summary>
	public static IReadOnlyList<string> ScaleNames { get; } = [.. Scales.Select(s => s.Name)];

	/// <summary>The file for <paramref name="song"/>, its references named by <paramref name="names"/>.</summary>
	/// <exception cref="NotSupportedException">The song holds something a file can't say: a patch the catalog doesn't name.</exception>
	public static string Write(Song song, SongNames? names = null) => Write(ToJson(song, names));

	/// <summary>A file's JSON as the music files are written: a part to a line.</summary>
	public static string Write(JsonObject file)
	{
		ArgumentNullException.ThrowIfNull(file);
		return JsonText.Write(file);
	}

	/// <summary>The file for <paramref name="song"/> as JSON, to add to before it is written: hooks.</summary>
	/// <exception cref="NotSupportedException">The song holds something a file can't say.</exception>
	public static JsonObject ToJson(Song song, SongNames? names = null)
	{
		ArgumentNullException.ThrowIfNull(song);
		names ??= new SongNames();
		var file = new JsonObject
		{
			["format"] = Format,
			["tempo"] = song.Tempo,
		};
		if (song.Meter != Meter.FourFour)
			file["meter"] = song.Meter.ToString();
		file["scale"] = ScaleJson(song.Scale);
		if (song.Voices != 32)
			file["voices"] = song.Voices;
		if (song.Groups.Count > 0)
			file["groups"] = new JsonArray([.. song.Groups.Select(g => new JsonObject { ["name"] = g.Name, ["effects"] = names.GroupEffects(g) ?? [] })]);
		if (song.Variations.Count > 0)
			file["variations"] = new JsonArray([.. song.Variations.Select(VariationJson)]);
		file["tracks"] = new JsonArray([.. song.Tracks.Select(t => TrackJson(t, names))]);
		file["sections"] = new JsonArray([.. song.Sections.Select(s => SectionJson(s, names))]);
		return file;
	}

	private static JsonNode ScaleJson(Scale scale) =>
		Array.Exists(Scales, s => s.Name == scale.Name && s.Make(scale.Root).Steps.SequenceEqual(scale.Steps))
			? $"{NoteNames[(int)scale.Root]} {scale.Name}"
			: new JsonObject { ["root"] = NoteNames[(int)scale.Root], ["name"] = scale.Name, ["steps"] = new JsonArray([.. scale.Steps.Select(s => (JsonNode)s)]) };

	// A variation as a song file writes it: its pick and weights left out where they are the defaults
	private static JsonObject VariationJson(Variation variation)
	{
		var json = new JsonObject { ["name"] = variation.Name, ["options"] = variation.Options };
		if (variation.Pick != VariationPick.Random)
			json["pick"] = variation.Pick.ToString().ToLowerInvariant();
		if (variation.Weights.Count > 0)
			json["weights"] = new JsonArray([.. variation.Weights.Select(w => (JsonNode)w)]);
		return json;
	}

	private static JsonObject TrackJson(SongTrack track, SongNames names)
	{
		var json = new JsonObject { ["name"] = track.Name };
		if (track.Patch is { } patch)
			json["patch"] = names.Patch(patch) ?? throw new NotSupportedException($"Track '{track.Name}' plays a patch ('{patch.Name}') the catalog doesn't name.");
		else
			json["kit"] = names.Kit(track.Kit!) ?? throw new NotSupportedException($"Track '{track.Name}' plays a kit ('{track.Kit!.Name}') the catalog doesn't name.");
		if (track.Group is { } group)
			json["group"] = group.Name;
		if (track.OctaveValue != 4)
			json["octave"] = track.OctaveValue;
		if (track.GainDb != 0f)
			json["level"] = track.GainDb;
		if (track.PanValue != 0f)
			json["pan"] = track.PanValue;
		// Its looseness where it comes first among the note effects (as it always has); else in its place among them
		var loose = track.HumaniseMs != 0f || track.HumaniseVelocity != 0f;
		var effects = track.NoteEffects.Where(e => e is NoteDouble || loose).ToList();
		if (loose && (effects.Count == 0 || effects[0] is NoteHumanise))
		{
			json["humanise"] = new JsonObject { ["ms"] = track.HumaniseMs, ["velocity"] = track.HumaniseVelocity };
			effects.Remove(NoteHumanise.Instance);
		}
		if (track.SwingRatio != 0.5f || track.SwingStep != Ticks.Eighth)
			json["swing"] = new JsonObject { ["ratio"] = track.SwingRatio, ["step"] = StepName(track.SwingStep) };
		if (track.Macros.Count > 0)
			json["macros"] = new JsonArray([.. track.Macros.Select(m =>
			{
				var macro = new JsonObject { ["macro"] = MacroJson(m.Macro, names) };
				if (m.Cue is { } cue)
				{
					macro["follow"] = cue.Name;
					macro["from"] = m.From;
					macro["to"] = m.To;
				}
				else
					macro["set"] = m.From;
				return macro;
			})]);
		if (effects.Count > 0)
			json["noteEffects"] = new JsonArray([.. effects.Select(e => e is NoteDouble d
				? DoubleJson(d)
				: new JsonObject { ["fx"] = "humanise", ["ms"] = track.HumaniseMs, ["velocity"] = track.HumaniseVelocity })]);
		return json;
	}

	// A double as a file writes it: the shorthand it was written as (repeats a time apart, fading, panned in turn), or
	// its copies, each setting left out where it's the note's own
	private static JsonObject DoubleJson(NoteDouble d)
	{
		var json = new JsonObject { ["fx"] = "double" };
		if (d.Repeats > 0)
		{
			json["time"] = d.Every.ToString();
			json["repeats"] = d.Repeats;
			json["fade"] = d.FadeDb;
			if (d.Pans.Count > 0)
				json["pan"] = new JsonArray([.. d.Pans.Select(p => (JsonNode)p)]);
			return json;
		}
		json["copies"] = new JsonArray([.. d.Copies.Select(c =>
		{
			var copy = new JsonObject { ["time"] = c.Time.ToString() };
			if (c.LevelDb != default)
				copy["level"] = ValueJson(c.LevelDb);
			if (c.VelocityScale != 1f)
				copy["velocity"] = c.VelocityScale;
			if (c.CentsValue != default)
				copy["cents"] = ValueJson(c.CentsValue);
			if (c.Semitones != 0)
				copy["transpose"] = c.Semitones;
			if (c.PanValue is { } pan)
				copy["pan"] = ValueJson(pan);
			if (c.Target is { } to)
			{
				copy["to"] = to.Name;
				if (!c.WarnOnTarget)
					copy["warn"] = false;
			}
			return (JsonNode)copy;
		})]);
		return json;
	}

	private static JsonNode ValueJson(CopyValue value) =>
		value.Cue is { } cue ? new JsonObject { ["follow"] = cue.Name, ["from"] = value.From, ["to"] = value.To } : value.From;

	private static JsonNode MacroJson(Macro macro, SongNames names) => names.Macro(macro) is { } name ? name : macro.Id;

	private static JsonObject SectionJson(Section section, SongNames names)
	{
		var json = new JsonObject
		{
			["name"] = section.Name,
			["bars"] = section.Bars,
			["chords"] = section.ChordText,
			["parts"] = new JsonArray([.. section.Placements.Select(ToJson)]),
		};
		if (section.Sweeps.Count > 0)
			json["sweeps"] = new JsonArray([.. section.Sweeps.Select(s => new JsonObject
			{
				["track"] = s.Track.Name,
				["macro"] = MacroJson(s.Macro, names),
				["from"] = s.From,
				["to"] = s.To,
			})]);
		if (section.Exits.Count > 0)
			json["exits"] = new JsonArray([.. section.Exits.Select(ExitJson)]);
		return json;
	}

	/// <summary>A section's way out as a file writes it: <c>{ "when": "intensity &gt; 0.7", "then": "open" }</c>.</summary>
	public static JsonObject ExitJson(SectionExit exit)
	{
		ArgumentNullException.ThrowIfNull(exit);
		var json = new JsonObject();
		if (exit.When is { } when)
			json["when"] = ConditionText.Write(when);
		json["then"] = exit.To.Name;
		return json;
	}

	/// <summary>
	/// A placement as a file writes it among a section's parts: its track, name, part, condition,
	/// level, phrase and fill.
	/// </summary>
	public static JsonObject ToJson(Placement placement)
	{
		var json = new JsonObject { ["track"] = placement.Track.Name };
		if (placement.Name != placement.Track.Name)
			json["name"] = placement.Name;
		foreach (var (key, value) in ToJson(placement.Part))
			json[key] = value?.DeepClone();
		if (placement.Condition is { } condition)
			json["when"] = ConditionText.Write(condition);
		if (placement.LevelCue is { } level)
			json["level"] = level.Name;
		if (placement.IsOnPhrase)
			json["onPhrase"] = true;
		if (placement.FillPart is { } fill)
			json["endWith"] = ToJson(fill);
		if (placement.LeadInPart is { } leadIn)
			json["leadIn"] = ToJson(leadIn);
		return json;
	}

	/// <summary>
	/// A part as a file writes it: a line's, a beat's or a strum's keys, for a part brought back from
	/// code to data.
	/// </summary>
	public static JsonObject ToJson(Part part)
	{
		switch (part)
		{
			case Line line:
				var lineJson = new JsonObject { ["line"] = StepName(line.Step), ["notes"] = line.Text };
				if (line.IsOverChords)
					lineJson["overChords"] = true;
				if (line.OctaveShift != 0)
					lineJson["octave"] = line.OctaveShift;
				return lineJson;
			case Beat beat:
				var rows = new JsonObject();
				foreach (var (piece, pattern) in beat.Rows)
					if (!rows.TryAdd(piece.Id, pattern))
						throw new NotSupportedException($"A beat with two rows for '{piece.Id}', which a file can't say.");
				return new JsonObject { ["beat"] = StepName(beat.Step), ["rows"] = rows };
			case Strum strum:
				var strumJson = new JsonObject { ["strum"] = StepName(strum.Step), ["notes"] = strum.Text };
				if (strum.ChordVoicing != Voicing.Open)
					strumJson["voicing"] = EffectText.Camel(strum.ChordVoicing.ToString());
				if (strum.SpreadMs != 12f)
					strumJson["spread"] = strum.SpreadMs;
				return strumJson;
			case PartVelocity velocity:
				var scaled = ToJson(velocity.Inner);
				scaled["velocity"] = velocity.Scale * (scaled["velocity"]?.GetValue<float>() ?? 1f);
				return scaled;
			case PartSequence sequence:
				return new JsonObject
				{
					["sequence"] = new JsonArray([.. sequence.Items.Select(item =>
					{
						var json = ToJson(item.Part);
						if (item.Times != 1)
							json["times"] = item.Times;
						return (JsonNode)json;
					})]),
				};
			case PartChoice choice:
				return new JsonObject
				{
					["variation"] = choice.Variation.Name,
					["options"] = new JsonArray([.. choice.Options.Select(option => (JsonNode)ToJson(option))]),
				};
			default:
				throw new NotSupportedException($"A part a file can't say: {part.GetType().Name}.");
		}
	}

	private static string StepName(int step) => step switch
	{
		Ticks.Quarter => "quarters",
		Ticks.Eighth => "eighths",
		Ticks.Sixteenth => "sixteenths",
		Ticks.ThirtySecond => "thirty-seconds",
		Ticks.Triplet => "triplets",
		_ => throw new NotSupportedException($"A step of {step} ticks, which a file can't say."),
	};

	private static int Step(string? name, string song) => name switch
	{
		"quarters" => Ticks.Quarter,
		"eighths" => Ticks.Eighth,
		"sixteenths" => Ticks.Sixteenth,
		"thirty-seconds" => Ticks.ThirtySecond,
		"triplets" => Ticks.Triplet,
		_ => throw new FormatException($"Song '{song}': \"{name}\" isn't a step (quarters, eighths, sixteenths, thirty-seconds or triplets)."),
	};

	/// <summary>The song a file holds, built with its names bound by <paramref name="bindings"/>.</summary>
	/// <exception cref="FormatException">It isn't a <c>lunelle-song/3</c> file, or names something the bindings don't have.</exception>
	/// <exception cref="NotationException">A part's notation has a mistake.</exception>
	public static Song Load(string json, SongBindings bindings)
	{
		ArgumentNullException.ThrowIfNull(json);
		ArgumentNullException.ThrowIfNull(bindings);
		// Read alone, a song's own patterns and "play" lists are written in here, as a project's resolver writes them
		if (json.Contains("\"patterns\"", StringComparison.Ordinal) || json.Contains("\"play\"", StringComparison.Ordinal)
			|| json.Contains("\"leadIn\"", StringComparison.Ordinal) || json.Contains("\"endWith\"", StringComparison.Ordinal))
			json = OwnPatterns(json);
		using var document = PatchFile.Parse(json);
		var root = document.RootElement;
		var format = PatchFile.String(root, "format");
		if (format != Format)
			throw new FormatException($"A song file says \"format\": \"{format}\"; this reads \"{Format}\".");
		// A project's resolver gives a song its id as its name; a file read alone is "song"
		var name = PatchFile.String(root, "name") ?? "song";
		FormatException Error(string why) => new($"Song '{name}': {why}.");

		var song = new Song(name);
		if (PatchFile.Float(root, "tempo") is { } tempo)
			song.Tempo = tempo;
		if (PatchFile.String(root, "meter") is { } meter)
			song.Meter = ParseMeter(meter) ?? throw Error($"\"{meter}\" isn't a meter (\"3/4\")");
		if (root.TryGetProperty("scale", out var scale))
			song.Scale = ParseScale(scale) ?? throw Error($"{scale} isn't a scale (\"G major\")");
		if (root.TryGetProperty("voices", out var voices))
			song.Voices = voices.GetInt32();
		if (PatchFile.Object(root, "effects") is { } effects)
		{
			if (effects.TryGetProperty("space", out _))
				song.SpaceEffects = [.. PatchFile.Array(effects, "space").Select(e => EffectText.Make(e, name))];
			if (effects.TryGetProperty("echo", out _))
				song.EchoEffects = [.. PatchFile.Array(effects, "echo").Select(e => EffectText.Make(e, name))];
			if (effects.TryGetProperty("master", out _))
				song.MasterEffects = [.. PatchFile.Array(effects, "master").Select(e => EffectText.Make(e, name))];
		}

		var groups = new Dictionary<string, SongGroup>(StringComparer.Ordinal);
		foreach (var group in PatchFile.Array(root, "groups"))
		{
			var groupName = PatchFile.String(group, "name") ?? throw Error("a group has a \"name\"");
			groups[groupName] = song.Group(groupName, [.. PatchFile.Array(group, "effects").Select(e => EffectText.Make(e, name))]);
		}

		if (root.TryGetProperty("rolls", out _))
			throw Error("\"rolls\" are \"variations\" now: { \"name\": \"fill\", \"options\": 3 } each, chosen in conditions with \"fill is 2\"");
		var variations = new Dictionary<string, Variation>(StringComparer.Ordinal);
		foreach (var element in PatchFile.Array(root, "variations"))
		{
			var variationName = PatchFile.String(element, "name") ?? throw Error("a variation has a \"name\"");
			if (bindings.Cue(variationName) is not null)
				throw Error($"the variation '{variationName}' has a cue's name: name it apart, so a condition says which it means");
			if (variations.ContainsKey(variationName))
				throw Error($"two variations are named '{variationName}'");
			var options = PatchFile.Float(element, "options") is { } count && count == MathF.Floor(count)
				? (int)count
				: throw Error($"the variation '{variationName}' has a whole number of \"options\" (\"options\": 3)");
			var pick = PatchFile.String(element, "pick") switch
			{
				null or "random" => VariationPick.Random,
				"cycle" => VariationPick.Cycle,
				"shuffle" => VariationPick.Shuffle,
				var other => throw Error($"the variation '{variationName}' picks \"{other}\": \"random\", \"cycle\" or \"shuffle\""),
			};
			float[] weights = [.. PatchFile.Array(element, "weights").Select(w => w.ValueKind == JsonValueKind.Number
				? w.GetSingle()
				: throw Error($"the variation '{variationName}' has a weight that isn't a number"))];
			try
			{
				variations[variationName] = song.Variation(variationName, options, pick, weights);
			}
			catch (ArgumentException e)
			{
				throw Error(e.Message.Split(" (Parameter")[0]);
			}
		}
		CueBase? Named(string cueName) => variations.TryGetValue(cueName, out var variation) ? variation : bindings.Cue(cueName);
		CueBase Cue(string cueName) => Named(cueName) ?? throw Error($"no cue or variation is named \"{cueName}\"");
		string NotALevel(string cueName) => Named(cueName) is Variation
			? $"'{cueName}' is a variation, which chooses parts: nothing follows it"
			: $"'{cueName}' isn't a level";
		Macro MacroOf(JsonElement element) => element.ValueKind == JsonValueKind.Number
			? new Macro(element.GetInt32())
			: bindings.Macro(element.GetString() ?? "") ?? throw Error($"no macro is named \"{element}\"");
		var tracks = new Dictionary<string, SongTrack>(StringComparer.Ordinal);
		foreach (var element in PatchFile.Array(root, "tracks"))
		{
			var trackName = PatchFile.String(element, "name") ?? throw Error("a track has a \"name\"");
			SongGroup? group = PatchFile.String(element, "group") is { } groupName
				? groups.GetValueOrDefault(groupName) ?? throw Error($"track '{trackName}' is in group '{groupName}', which isn't one")
				: null;
			var track = PatchFile.String(element, "patch") is { } patchName
				? song.Track(trackName, bindings.Patch(patchName) ?? throw Error($"track '{trackName}' plays patch '{patchName}', which isn't one"), group)
				: PatchFile.String(element, "kit") is { } kitName
					? song.Track(trackName, bindings.Kit(kitName) ?? throw Error($"track '{trackName}' plays kit '{kitName}', which isn't one"), group)
					: throw Error($"track '{trackName}' plays a \"patch\" or a \"kit\"");
			if (!tracks.TryAdd(trackName, track))
				throw Error($"two tracks are named '{trackName}'");
			if (element.TryGetProperty("octave", out var octave))
				track.Octave(octave.GetInt32());
			if (PatchFile.Float(element, "level") is { } level)
				track.Level(level);
			if (PatchFile.Float(element, "pan") is { } pan)
				track.Pan(pan);
			if (PatchFile.Object(element, "humanise") is { } humanise)
				track.Humanise(PatchFile.Float(humanise, "ms") ?? 0f, PatchFile.Float(humanise, "velocity") ?? 0f);
			if (PatchFile.Object(element, "swing") is { } swing)
				track.Swing(PatchFile.Float(swing, "ratio") ?? 0.5f, PatchFile.String(swing, "step") is { } step ? Step(step, name) : Ticks.Eighth);
			foreach (var macro in PatchFile.Array(element, "macros"))
			{
				var made = track.Macro(MacroOf(macro.GetProperty("macro")));
				if (PatchFile.String(macro, "follow") is { } follow)
					made.Follow(Cue(follow) as Cue ?? throw Error($"track '{trackName}': a macro follows {NotALevel(follow)}"),
						PatchFile.Float(macro, "from") ?? 0f, PatchFile.Float(macro, "to") ?? 1f);
				else
					made.Set(PatchFile.Float(macro, "set") ?? throw Error($"track '{trackName}': a macro follows a cue or is \"set\""));
			}
		}
		// Note effects once every track is made, as a copy can go to one later in the file
		foreach (var element in PatchFile.Array(root, "tracks"))
		{
			var trackName = PatchFile.String(element, "name")!;
			var track = tracks[trackName];
			foreach (var effect in PatchFile.Array(element, "noteEffects"))
				try
				{
					switch (PatchFile.String(effect, "fx"))
					{
						case "humanise":
							track.Humanise(PatchFile.Float(effect, "ms") ?? 0f, PatchFile.Float(effect, "velocity") ?? 0f);
							break;
						case "double" when effect.TryGetProperty("repeats", out var repeats):
							track.Repeats(TimeOf(effect, trackName), repeats.GetInt32(), PatchFile.Float(effect, "fade") ?? -6f,
								[.. PatchFile.Array(effect, "pan").Select(p => p.GetSingle())]);
							break;
						case "double":
							track.Double([.. PatchFile.Array(effect, "copies").Select(c => CopyOf(c, trackName))]);
							break;
						case var other:
							throw Error($"track '{trackName}' has a note effect \"{other}\": \"double\" or \"humanise\"");
					}
				}
				catch (ArgumentException e)
				{
					throw Error($"track '{trackName}': {e.Message.Split(" (Parameter")[0]}");
				}
		}
		NoteTime TimeOf(JsonElement element, string trackName)
		{
			var time = PatchFile.String(element, "time") ?? throw Error($"track '{trackName}': a copy has a \"time\" (\"1/16\", \"25ms\")");
			try
			{
				return NoteTime.Parse(time);
			}
			catch (FormatException e)
			{
				throw Error($"track '{trackName}': {e.Message.TrimEnd('.')}");
			}
		}
		NoteCopy CopyOf(JsonElement element, string trackName)
		{
			var copy = NoteCopy.At(TimeOf(element, trackName));
			Cue Follows(JsonElement value) => PatchFile.String(value, "follow") is { } follow
				? Cue(follow) as Cue ?? throw Error($"track '{trackName}': a copy follows {NotALevel(follow)}")
				: throw Error($"track '{trackName}': a copy's setting is a number or follows a cue ({{ \"follow\": \"intensity\", \"from\": -12, \"to\": 0 }})");
			if (element.TryGetProperty("level", out var level))
				copy = level.ValueKind == JsonValueKind.Number ? copy.Level(level.GetSingle())
					: copy.Level(Follows(level), PatchFile.Float(level, "from") ?? 0f, PatchFile.Float(level, "to") ?? 0f);
			if (PatchFile.Float(element, "velocity") is { } velocity)
				copy = copy.Velocity(velocity);
			if (element.TryGetProperty("cents", out var cents))
				copy = cents.ValueKind == JsonValueKind.Number ? copy.Cents(cents.GetSingle())
					: copy.Cents(Follows(cents), PatchFile.Float(cents, "from") ?? 0f, PatchFile.Float(cents, "to") ?? 0f);
			if (element.TryGetProperty("transpose", out var transpose))
				copy = copy.Transpose(transpose.GetInt32());
			if (element.TryGetProperty("pan", out var pan))
				copy = pan.ValueKind == JsonValueKind.Number ? copy.Pan(pan.GetSingle())
					: copy.Pan(Follows(pan), PatchFile.Float(pan, "from") ?? 0f, PatchFile.Float(pan, "to") ?? 0f);
			if (PatchFile.String(element, "to") is { } to)
				copy = copy.To(tracks.TryGetValue(to, out var target) ? target : throw Error($"track '{trackName}': a copy goes to track '{to}', which isn't one"),
					!element.TryGetProperty("warn", out var warn) || warn.ValueKind != JsonValueKind.False);
			return copy;
		}
		SongTrack Track(JsonElement element, string where) =>
			PatchFile.String(element, "track") is { } trackName && tracks.TryGetValue(trackName, out var track)
				? track
				: throw Error($"{where} is played by a track that isn't one ({element})");

		// A part's content, then played harder or softer by its "velocity"
		Part PartOf(JsonElement element, string where)
		{
			var part = ContentOf(element, where);
			if (element.TryGetProperty("velocity", out var velocity))
			{
				var scale = velocity.ValueKind == JsonValueKind.Number ? velocity.GetSingle() : -1f;
				if (scale is < 0f or > 2f)
					throw Error($"{where}: \"velocity\" scales its velocities, from 0 to 2");
				part = part.Velocity(scale);
			}
			return part;
		}

		// A line, a beat, a strum, code, a "sequence" of them played one after another, or the option of them a "variation"
		// picked
		Part ContentOf(JsonElement element, string where)
		{
			if (PatchFile.String(element, "variation") is { } variationName)
			{
				var variation = song.Variations.FirstOrDefault(v => v.Name == variationName)
					?? throw Error($"{where}: no variation is named '{variationName}'");
				if (!element.TryGetProperty("options", out var options) || options.ValueKind != JsonValueKind.Array)
					throw Error($"{where}: the variation '{variationName}' chooses between \"options\"");
				try
				{
					return Part.Choose(variation, [.. options.EnumerateArray().Select(option => PartOf(option, where))]);
				}
				catch (ArgumentException e)
				{
					throw Error($"{where}: {e.Message}");
				}
			}
			if (element.TryGetProperty("sequence", out var sequence))
			{
				var items = new List<(Part, int)>();
				foreach (var item in sequence.EnumerateArray())
				{
					var times = item.TryGetProperty("times", out var t) && t.ValueKind == JsonValueKind.Number ? t.GetInt32() : 1;
					if (times < 1)
						throw Error($"{where}: a sequence's part plays once or more (\"times\")");
					items.Add((PartOf(item, where), times));
				}
				return items.Count > 0 ? Part.Sequence([.. items]) : throw Error($"{where}: a \"sequence\" lists parts");
			}
			if (PatchFile.Object(element, "part") is { } code)
				return bindings.Part(PatchFile.String(code, "code") ?? "") ?? throw Error($"{where}: no part is code named {code}");
			if (PatchFile.String(element, "line") is { } lineStep)
			{
				var notes = PatchFile.String(element, "notes") ?? throw Error($"{where}: a line has \"notes\"");
				var line = Step(lineStep, name) switch
				{
					Ticks.Quarter => Line.Quarters(notes),
					Ticks.Eighth => Line.Eighths(notes),
					Ticks.Sixteenth => Line.Sixteenths(notes),
					Ticks.ThirtySecond => Line.ThirtySeconds(notes),
					_ => Line.Triplets(notes),
				};
				if (PatchFile.Bool(element, "overChords"))
					line = line.OverChords();
				if (element.TryGetProperty("octave", out var shift))
					line = line.Octave(shift.GetInt32());
				return line;
			}
			if (PatchFile.String(element, "beat") is { } beatStep)
			{
				var rows = PatchFile.Object(element, "rows") is { } r
					? r.EnumerateObject().Select(p => (new DrumPiece(p.Name), p.Value.GetString() ?? "")).ToArray()
					: throw Error($"{where}: a beat has \"rows\"");
				return Step(beatStep, name) switch
				{
					Ticks.Eighth => Beat.Eighths(rows),
					Ticks.Sixteenth => Beat.Sixteenths(rows),
					Ticks.ThirtySecond => Beat.ThirtySeconds(rows),
					Ticks.Triplet => Beat.Triplets(rows),
					_ => throw Error($"{where}: a beat is in eighths, sixteenths, thirty-seconds or triplets"),
				};
			}
			if (PatchFile.String(element, "strum") is { } strumStep)
			{
				var notes = PatchFile.String(element, "notes") ?? throw Error($"{where}: a strum has \"notes\"");
				var strum = Step(strumStep, name) switch
				{
					Ticks.Quarter => Strum.Quarters(notes),
					Ticks.Eighth => Strum.Eighths(notes),
					Ticks.Sixteenth => Strum.Sixteenths(notes),
					Ticks.ThirtySecond => Strum.ThirtySeconds(notes),
					_ => throw Error($"{where}: a strum is in quarters, eighths, sixteenths or thirty-seconds"),
				};
				if (PatchFile.String(element, "voicing") is { } voicing)
					strum = strum.Voicing(Enum.TryParse<Voicing>(voicing, ignoreCase: true, out var v) ? v : throw Error($"{where}: \"{voicing}\" isn't a voicing"));
				if (PatchFile.Float(element, "spread") is { } spread)
					strum = strum.Spread(spread);
				return strum;
			}
			throw Error($"{where}: a part is a \"line\", a \"beat\", a \"strum\" or code");
		}

		var sections = new List<Section>();
		var byName = new Dictionary<string, Section>(StringComparer.Ordinal);
		foreach (var element in PatchFile.Array(root, "sections"))
		{
			var sectionName = PatchFile.String(element, "name") ?? throw Error("a section has a \"name\"");
			var bars = element.TryGetProperty("bars", out var b) ? b.GetInt32() : throw Error($"section '{sectionName}' has \"bars\"");
			var section = song.Section(sectionName, bars, PatchFile.String(element, "chords") ?? "I");
			if (!byName.TryAdd(sectionName, section))
				throw Error($"two sections are named '{sectionName}'");
			sections.Add(section);
			foreach (var part in PatchFile.Array(element, "parts"))
			{
				var where = $"in '{sectionName}', a part";
				var track = Track(part, where);
				if (PatchFile.String(part, "code") is { } code)
				{
					_ = bindings.Placement(code, section, track) ?? throw Error($"{where}: no placement is code named '{code}'");
					continue;
				}
				var placement = section.Play(track, PartOf(part, where));
				if (PatchFile.String(part, "when") is { } when)
					placement.When(ConditionText.Parse(when, Named));
				if (PatchFile.String(part, "level") is { } levelCue)
					placement.Level(Cue(levelCue) as Cue ?? throw Error($"{where}: its level follows {NotALevel(levelCue)}"));
				if (PatchFile.Bool(part, "onPhrase"))
					placement.OnPhrase();
				if (PatchFile.Object(part, "endWith") is { } fill)
					placement.EndWith(PartOf(fill, where + "'s fill"));
				if (PatchFile.Object(part, "leadIn") is { } leadIn)
				{
					try
					{
						placement.LeadIn(PartOf(leadIn, where + "'s lead-in"));
					}
					catch (ArgumentException e)
					{
						throw Error($"{where}: {e.Message}");
					}
				}
				if (PatchFile.String(part, "name") is { } partName)
					placement.Named(partName);
			}
			foreach (var sweep in PatchFile.Array(element, "sweeps"))
				section.Sweep(Track(sweep, $"a sweep in '{sectionName}'"), MacroOf(sweep.GetProperty("macro")),
					PatchFile.Float(sweep, "from") ?? 0f, PatchFile.Float(sweep, "to") ?? 1f);
		}
		Section SectionNamed(string? sectionName) =>
			sectionName is not null && byName.TryGetValue(sectionName, out var section) ? section : throw Error($"no section is named '{sectionName}'");

		var sectionAt = 0;
		foreach (var element in PatchFile.Array(root, "sections"))
		{
			var section = sections[sectionAt++];
			foreach (var exit in PatchFile.Array(element, "exits"))
			{
				var to = SectionNamed(PatchFile.String(exit, "then") ?? throw Error($"an exit of '{section.Name}' has no \"then\""));
				if (PatchFile.String(exit, "when") is { } when)
					section.Exit(to, ConditionText.Parse(when, Named));
				else
					section.Then(to);
			}
		}
		foreach (var hook in PatchFile.Array(root, "hooks"))
		{
			var hookName = hook.GetString() ?? "";
			if (bindings.Hook is null)
				throw Error($"it has a hook, {hookName}, and nothing to run it");
			bindings.Hook(hookName, song, sections);
		}
		return song;
	}

	// A song file with its own patterns written into the parts that play them; the text unchanged where it can't be read so
	// (Load then says what is wrong)
	private static string OwnPatterns(string json)
	{
		Lunelle.Format.JNode node;
		try
		{
			node = Lunelle.Format.JReader.Parse(json);
		}
		catch (Lunelle.Format.FormatError)
		{
			return json;
		}
		if (node is not Lunelle.Format.JObject root)
			return json;
		var name = root["name"]?.Str ?? "song";
		if (Lunelle.Format.Resolver.OwnPatterns(root, name).FirstOrDefault(p => !p.IsWarning) is { } problem)
			throw new FormatException($"Song '{name}': {problem.Message}.");
		return Lunelle.Format.JWriter.Write(root);
	}

	private static Meter? ParseMeter(string text)
	{
		var parts = text.Split('/');
		return parts.Length == 2 && int.TryParse(parts[0], CultureInfo.InvariantCulture, out var beats) && int.TryParse(parts[1], CultureInfo.InvariantCulture, out var unit)
			? new Meter(beats, unit)
			: null;
	}

	// A scale as a song file writes it ("G major"), for what names one outside a song's file: an export's "scale"
	internal static Scale? ParseScaleText(string text)
	{
		var quoted = new System.Text.StringBuilder();
		BinaryVibrance.Lunelle.Format.JWriter.Quote(quoted, text);
		using var document = JsonDocument.Parse(quoted.ToString());
		return ParseScale(document.RootElement);
	}

	private static Scale? ParseScale(JsonElement element)
	{
		if (element.ValueKind == JsonValueKind.String)
		{
			var text = element.GetString() ?? "";
			var space = text.IndexOf(' ', StringComparison.Ordinal);
			if (space < 0 || ParseNote(text[..space]) is not { } root)
				return null;
			var kind = Array.Find(Scales, s => s.Name == text[(space + 1)..]);
			return kind.Make?.Invoke(root);
		}
		return element.ValueKind == JsonValueKind.Object && ParseNote(PatchFile.String(element, "root") ?? "") is { } custom
			? Scale.Of(custom, PatchFile.String(element, "name") ?? "custom", [.. PatchFile.Array(element, "steps").Select(s => s.GetInt32())])
			: null;
	}

	private static Note? ParseNote(string text)
	{
		var at = Array.IndexOf(NoteNames, text);
		return at >= 0 ? (Note)at : null;
	}
}
