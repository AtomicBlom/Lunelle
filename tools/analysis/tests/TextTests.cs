using System.Text.Json.Nodes;
using Analysis;

namespace Analysis.Tests;

/// <summary>Numbers and JSON written as Python writes them: what keeps the ported tools' output byte for byte the same.</summary>
public class TextTests
{
	[Test]
	[Arguments(2.0, "2.0")]
	[Arguments(1e-05, "1e-05")]
	[Arguments(0.1, "0.1")]
	[Arguments(1.0 / 3, "0.3333333333333333")]
	[Arguments(1e16, "1e+16")]
	[Arguments(123456789012345678.0, "1.2345678901234568e+17")]
	[Arguments(-0.0, "-0.0")]
	[Arguments(5e-324, "5e-324")]
	[Arguments(2.5e-7, "2.5e-07")]
	[Arguments(1234.5, "1234.5")]
	public void Repr_is_Pythons_shortest_round_trip(double x, string expected) => Num.Repr(x).ShouldBe(expected);

	[Test]
	[Arguments(2.675, 2, 2.67)]  // 2.675 is just under, as a double
	[Arguments(0.125, 2, 0.12)]  // exactly half: to even
	[Arguments(0.375, 2, 0.38)]
	[Arguments(1.005, 2, 1.0)]
	[Arguments(-2.5, 0, -2.0)]
	[Arguments(3.5, 0, 4.0)]
	[Arguments(0.5, 0, 0.0)]
	public void Round_is_Pythons_on_the_exact_value(double x, int places, double expected) => Num.Round(x, places).ShouldBe(expected);

	[Test]
	[Arguments(2.5, 0, "2")]
	[Arguments(0.125, 2, "0.12")]
	[Arguments(1.005, 2, "1.00")]
	[Arguments(-0.0004, 3, "-0.000")]
	public void Fixed_is_Pythons_f_format(double x, int places, string expected) => Num.Fixed(x, places).ShouldBe(expected);

	[Test]
	[Arguments(0.000123456, 3, "0.000123")]
	[Arguments(1234567.0, 4, "1.235e+06")]
	[Arguments(0.5, 4, "0.5")]
	[Arguments(100.0, 3, "100")]
	[Arguments(1e-5, 4, "1e-05")]
	[Arguments(0.00012, 2, "0.00012")]
	public void General_is_Pythons_g_format(double x, int precision, string expected) => Num.General(x, precision).ShouldBe(expected);

	private static JsonObject Sample() => new()
	{
		["a"] = 1,
		["b"] = new JsonArray(2.0, "x", new JsonArray()),
		["c"] = new JsonObject(),
		["d"] = "é\"\n",
		["e"] = null,
		["f"] = true,
	};

	[Test]
	public void Json_is_laid_out_as_json_dumps_indent_1()
	{
		JsonText.Write(Sample()).ShouldBe("""
			{
			 "a": 1,
			 "b": [
			  2.0,
			  "x",
			  []
			 ],
			 "c": {},
			 "d": "{e}\"\n",
			 "e": null,
			 "f": true
			}
			""".ReplaceLineEndings("\n").Replace("{e}", "\\u00e9"));
	}

	[Test]
	public void Json_keeps_non_ascii_when_asked_and_takes_the_newline_it_is_given()
	{
		JsonText.Write(new JsonObject { ["d"] = "é" }, asciiOnly: false, newline: "\r\n").ShouldBe("{\r\n \"d\": \"é\"\r\n}");
	}

	[Test]
	public void Parsed_floats_stay_floats()
	{
		JsonText.Write(JsonNode.Parse("""{"x": 1.0, "y": 2, "z": 1e-05}""")).ShouldBe("{\n \"x\": 1.0,\n \"y\": 2,\n \"z\": 1e-05\n}");
	}

	[Test]
	public void Sums_are_numpys_pairwise_sums()
	{
		Stats.Sum(Enumerable.Repeat(0.1, 10).ToArray()).ShouldBe(1.0);
		Stats.Sum(Enumerable.Range(1, 199).Select(i => 0.1 * i).ToArray()).ShouldBe(1990.0);
		Stats.Mean(Enumerable.Range(1, 199).Select(i => 0.1 * i).ToArray()).ShouldBe(10.0);
		Stats.Median([3.0, 1.0, 2.0, 10.0]).ShouldBe(2.5);
		Stats.Std([1.0, 2.0, 4.0, 7.0]).ShouldBe(2.29128784747792);
	}

	[Test]
	public void Memory_files_hold_what_is_written_and_read_it_back_with_newlines()
	{
		var files = new MemoryFiles();
		files.WriteText(@"out\Songs\a.json", "x\r\ny");
		files.Exists("out/Songs/a.json").ShouldBeTrue();
		files["out/Songs/a.json"].ShouldBe("x\r\ny");
		files.ReadText("out/Songs/a.json").ShouldBe("x\ny");
		Should.Throw<FileNotFoundException>(() => files.ReadText("missing"));
	}
}
