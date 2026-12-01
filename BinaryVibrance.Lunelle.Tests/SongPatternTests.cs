using BinaryVibrance.Lunelle.Music;

namespace BinaryVibrance.Lunelle.Tests;

/// <summary>
/// A song's own patterns, named in its file and played by name: "play" lists of them, a "variation" choosing between
/// some, and a fill or a lead-in by name (patterns.md §8).
/// </summary>
public class SongPatternTests
{
	private const string Riff = """{ "format": "lunelle-pattern/1", "kind": "line", "step": "quarters", "notes": "5 5 5 5" }""";

	private static string Song(string patterns, string part) => $$"""
		{
		  "format": "lunelle-song/3",
		  "tempo": 120,
		  "tracks": [{ "name": "lead", "patch": "click" }],
		  "variations": [{ "name": "end", "options": 2, "pick": "cycle" }],
		  "patterns": { {{patterns}} },
		  "sections": [{ "name": "verse", "bars": 4, "parts": [{{part}}], "exits": [{ "then": "verse" }] }]
		}
		""";

	private const string Patterns = """
		"a": { "line": "quarters", "notes": "1 1 1 1" },
		"end-1": { "line": "quarters", "notes": "1 1 1 3" },
		"end-2": { "line": "quarters", "notes": "1 1 1 5" },
		"pickup": { "line": "quarters", "notes": ". . . 6" },
		"verse": { "play": ["a", "riff"] }
		""";

	private const string Part = """
		{ "track": "lead", "play": ["verse", { "pattern": "a" }, { "variation": "end", "options": ["end-1", "end-2"] }],
		  "leadIn": "pickup", "endWith": "a" }
		""";

	private static MusicFolder Folder(string song)
	{
		var files = MusicFolderTests.Files();
		files["Songs/tune.song.json"] = song;
		files["Patterns/riff.pattern.json"] = Riff;
		return MusicFolderTests.Folder(files);
	}

	[Test]
	public void A_play_list_names_the_song_s_own_patterns_and_the_project_s()
	{
		var folder = Folder(Song(Patterns, Part));
		folder.Problems.ShouldBeEmpty();
		var placement = folder.Songs.Single(s => s.Name == "tune").Build().Sections[0].Placements[0];

		// verse (a, then the project's riff), a, then the end the variation picks
		var play = placement.Part.ShouldBeOfType<PartSequence>();
		play.Items.Count.ShouldBe(3);
		var verse = play.Items[0].Part.ShouldBeOfType<PartSequence>();
		verse.Items.Select(i => ((Line)i.Part).Text).ShouldBe(["1 1 1 1", "5 5 5 5"]);
		((Line)play.Items[1].Part).Text.ShouldBe("1 1 1 1");
		var end = play.Items[2].Part.ShouldBeOfType<PartChoice>();
		end.Variation.Name.ShouldBe("end");
		end.Options.Select(o => ((Line)o).Text).ShouldBe(["1 1 1 3", "1 1 1 5"]);

		((Line)placement.LeadInPart!).Text.ShouldBe(". . . 6");
		((Line)placement.FillPart!).Text.ShouldBe("1 1 1 1");

		// Written back, the names are gone: the content is the part's
		var json = SongFile.ToJson(placement);
		json["leadIn"]!["notes"]!.GetValue<string>().ShouldBe(". . . 6");
		json["sequence"]![2]!["variation"]!.GetValue<string>().ShouldBe("end");
		json["sequence"]![2]!["options"]!.AsArray().Count.ShouldBe(2);
	}

	[Test]
	public void A_name_no_pattern_has_or_patterns_in_a_circle_are_said()
	{
		var missing = Folder(Song(Patterns, """{ "track": "lead", "play": ["a", "nope"] }"""));
		missing.Problems.ShouldContain(p => p.Contains("nope"));

		var circle = Folder(Song("""
			"x": { "play": ["y"] },
			"y": { "play": ["x"] }
			""", """{ "track": "lead", "play": ["x"] }"""));
		circle.Problems.ShouldContain(p => p.Contains("circle"));
	}

	[Test]
	public void A_song_file_read_alone_plays_its_own_patterns()
	{
		// Without its project: the song's own patterns are found, and a project's is said
		var alone = Song(Patterns.Replace("\"verse\": { \"play\": [\"a\", \"riff\"] }", "\"verse\": { \"play\": [\"a\", \"a\"] }"), Part);
		var bindings = new SongBindings { Patch = _ => MusicRig.Click };
		var placement = SongFile.Load(alone, bindings).Sections[0].Placements[0];
		placement.Part.ShouldBeOfType<PartSequence>().Items[2].Part.ShouldBeOfType<PartChoice>();
		((Line)placement.LeadInPart!).Text.ShouldBe(". . . 6");

		Should.Throw<FormatException>(() => SongFile.Load(Song(Patterns, Part), bindings)).Message.ShouldContain("riff");
	}
}
