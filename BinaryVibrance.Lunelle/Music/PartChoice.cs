namespace BinaryVibrance.Lunelle.Music;

/// <summary>
/// One of several parts, the one a <see cref="Music.Variation"/> picked as the section started
/// (<see cref="Part.Choose"/>): a bar that ends one way the first time round and another the second. Every option is the
/// same length, and its notes are all made; the sequencer plays only the picked option's.
/// </summary>
public sealed class PartChoice : Part
{
	private readonly Part[] _options;

	internal PartChoice(Variation variation, Part[] options)
	{
		Variation = variation;
		_options = options;
	}

	/// <summary>The variation whose pick chooses.</summary>
	public Variation Variation { get; }

	/// <summary>Its options, in order: the first is option 1.</summary>
	public IReadOnlyList<Part> Options => _options;

	internal override IEnumerable<Variation> Variations => [Variation, .. _options.SelectMany(o => o.Variations)];

	internal override bool HasChoice => true;

	internal override void Check(SongTrack track)
	{
		foreach (var option in _options)
			option.Check(track);
	}

	internal override ParsedPart Parse(Meter meter)
	{
		var parsed = new ParsedPart[_options.Length];
		for (var o = 0; o < parsed.Length; o++)
		{
			parsed[o] = _options[o].Parse(meter);
			if (parsed[o].LengthTicks != parsed[0].LengthTicks)
				throw new NotationException(
					$"The variation '{Variation.Name}': option {o + 1} is {parsed[o].LengthTicks} ticks long and option 1 {parsed[0].LengthTicks}; its options are all the same length.",
					Variation.Name, 0, 0);
		}
		return new Parsed(Variation, parsed);
	}

	private sealed class Parsed(Variation variation, ParsedPart[] options) : ParsedPart(options[0].LengthTicks)
	{
		public override void Emit(PartContext context, int offset, int limit, List<SongEvent> into)
		{
			var slot = context.VariationSlot(variation);
			if (slot < 0)
				throw new InvalidOperationException($"The variation '{variation.Name}' a part chooses by isn't its song's.");
			for (var o = 0; o < options.Length; o++)
			{
				var from = into.Count;
				options[o].Emit(context, offset, limit, into);
				var events = System.Runtime.InteropServices.CollectionsMarshal.AsSpan(into);
				for (var i = from; i < events.Length; i++)
				{
					events[i].Choice = slot + 1;
					events[i].Option = (byte)(o + 1);
				}
			}
		}
	}
}
