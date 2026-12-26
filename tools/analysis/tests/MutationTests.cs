using Analysis.Fit;

namespace Analysis.Tests;

/// <summary>A changed structure starts as near its parent's sound as it can, or no new shape would outlive the first ones.</summary>
public class MutationTests
{
	[Test]
	public void Operators_kept_keep_their_own_numbers_when_one_is_put_in_or_taken_out()
	{
		var g = Genome.Algorithm(5, [1, 2, 3, 4]) with { StructureLocked = false, Pivot = 60 };
		// Each operator's level, the first's feedback, and what follows the keyboard
		var parent = new Candidate(g, [0.41, 0.52, 0.63, 0.74, 0.85, 0.2, 0.9], 1);
		var rng = new Random(1);
		var (more, fewer) = (0, 0);
		for (var i = 0; i < 2000; i++)
		{
			var child = Mutations.Mutate(g, rng, null, true)!;
			if (child.Ops.Length == g.Ops.Length)
				continue;
			_ = child.Ops.Length > g.Ops.Length ? more++ : fewer++;
			var u = Mutations.Inherit(parent, child);
			for (var k = 0; k < child.Ops.Length; k++)
				u[k].ShouldBe(Array.FindIndex(g.Ops, o => ReferenceEquals(o, child.Ops[k])) is >= 0 and var from ? parent.Unit[from] : Mutations.NewLevel);
			if (child.Ops.Any(o => ReferenceEquals(o, g.Ops[0])))
				u[child.Ops.Length + child.Ops.TakeWhile(o => !ReferenceEquals(o, g.Ops[0])).Count(o => o.Feedback)].ShouldBe(0.85);
			u[^2..].ShouldBe([0.2, 0.9]);
		}
		more.ShouldBeGreaterThan(50);
		fewer.ShouldBeGreaterThan(50);
	}
}
