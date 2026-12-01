using System.Globalization;

namespace BinaryVibrance.Lunelle.Music;

/// <summary>
/// A length of time a note effect waits: absolute (<c>"25ms"</c>, <c>"0.1s"</c>), the same whatever the tempo, or a
/// division of a whole note (<c>"1/16"</c>, <c>"3/16"</c>, <c>"1/8."</c> dotted, <c>"1/8t"</c> a triplet), which follows
/// the tempo.
/// </summary>
public readonly record struct NoteTime
{
	private NoteTime(double ticks, double seconds, string text)
	{
		Ticks = ticks;
		Seconds = seconds;
		Text = text;
	}

	/// <summary>The length in <see cref="Music.Ticks"/>, for a division of a note; 0 for an absolute time.</summary>
	public double Ticks { get; }

	/// <summary>The length in seconds, for an absolute time; 0 for a division of a note.</summary>
	public double Seconds { get; }

	/// <summary>Whether it is absolute: seconds, whatever the tempo.</summary>
	public bool IsAbsolute => Seconds > 0;

	// As it was written, and as a file writes it back
	private string Text { get; }

	/// <summary><paramref name="milliseconds"/> milliseconds, whatever the tempo.</summary>
	/// <exception cref="ArgumentOutOfRangeException">A time of 0 or less.</exception>
	public static NoteTime Ms(double milliseconds) =>
		milliseconds > 0 && double.IsFinite(milliseconds)
			? new(0, milliseconds / 1000, milliseconds.ToString(CultureInfo.InvariantCulture) + "ms")
			: throw new ArgumentOutOfRangeException(nameof(milliseconds), milliseconds, "A note effect's time is more than 0.");

	/// <summary><paramref name="count"/> notes of a <paramref name="division"/>th of a whole note: <c>Note(3, 16)</c> is three sixteenths.</summary>
	/// <exception cref="ArgumentOutOfRangeException">A count or a division of 0 or less.</exception>
	public static NoteTime Note(int count, int division) =>
		count > 0 && division > 0
			? new(count * 4.0 * Music.Ticks.PerBeat / division, 0, $"{count}/{division}")
			: throw new ArgumentOutOfRangeException(nameof(division), division, "A note effect's time is a count of a division of a note, both more than 0.");

	// A length in ticks, for a time worked out rather than written (a repeat's, k of its spacing)
	internal static NoteTime OfTicks(double ticks) =>
		new(ticks, 0, (ticks / (4.0 * Music.Ticks.PerBeat)).ToString("0.######", CultureInfo.InvariantCulture) + " of a note");

	/// <summary>A time as text: <c>"25ms"</c>, <c>"0.1s"</c>, <c>"1/16"</c>, <c>"3/16"</c>, <c>"1/8."</c> (dotted) or <c>"1/8t"</c> (a triplet).</summary>
	/// <exception cref="FormatException">Text that isn't one.</exception>
	public static NoteTime Parse(string text)
	{
		ArgumentNullException.ThrowIfNull(text);
		var s = text.Trim();
		var number = NumberStyles.AllowDecimalPoint;
		if (s.EndsWith("ms", StringComparison.Ordinal)
			&& double.TryParse(s[..^2], number, CultureInfo.InvariantCulture, out var ms) && ms > 0)
			return new(0, ms / 1000, s);
		if (s.EndsWith('s')
			&& double.TryParse(s[..^1], number, CultureInfo.InvariantCulture, out var seconds) && seconds > 0)
			return new(0, seconds, s);
		var body = s;
		var scale = 1.0;
		if (body.EndsWith('.'))
		{
			scale = 1.5;
			body = body[..^1];
		}
		else if (body.EndsWith('t'))
		{
			scale = 2.0 / 3;
			body = body[..^1];
		}
		var slash = body.IndexOf('/');
		if (slash > 0
			&& int.TryParse(body[..slash], NumberStyles.None, CultureInfo.InvariantCulture, out var count) && count > 0
			&& int.TryParse(body[(slash + 1)..], NumberStyles.None, CultureInfo.InvariantCulture, out var division) && division > 0)
			return new(count * 4.0 * Music.Ticks.PerBeat / division * scale, 0, s);
		throw new FormatException($"\"{text}\" isn't a time: \"25ms\", \"0.1s\", or a division of a note, \"1/16\", \"3/16\", \"1/8.\" (dotted) or \"1/8t\" (a triplet).");
	}

	/// <summary>As text, as <see cref="Parse"/> reads it.</summary>
	public override string ToString() => Text ?? "0ms";
}
