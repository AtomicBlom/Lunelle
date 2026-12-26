using System.Globalization;
using System.Numerics;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Analysis;

/// <summary>
/// Numbers as text, and rounded, exactly as the Python tools these replace wrote them: each double rounded from its
/// exact binary value, half to even, so the files they wrote come out the same to the byte.
/// </summary>
public static class Num
{
	private static readonly CultureInfo Inv = CultureInfo.InvariantCulture;

	/// <summary>Python's round(x, places): the double nearest the exactly rounded decimal.</summary>
	public static double Round(double x, int places)
	{
		if (!double.IsFinite(x))
			return x;
		var (digits, scale) = Exact(x);
		var q = RoundTo(digits, scale, places);
		var v = double.Parse($"{q}E{-places}", Inv);
		return double.IsNegative(x) ? -v : v;
	}

	/// <summary>Python's round(x): the nearest integer, half to even.</summary>
	public static int RoundInt(double x) => (int)Math.Round(x, MidpointRounding.ToEven);

	/// <summary>Python's f"{x:.{places}f}".</summary>
	public static string Fixed(double x, int places)
	{
		var (digits, scale) = Exact(x);
		var s = RoundTo(digits, scale, places).ToString(Inv);
		if (places > 0)
		{
			s = s.PadLeft(places + 1, '0');
			s = s[..^places] + "." + s[^places..];
		}
		return (double.IsNegative(x) ? "-" : "") + s;
	}

	/// <summary>Python's f"{x:.{precision}g}".</summary>
	public static string General(double x, int precision)
	{
		var sign = double.IsNegative(x) ? "-" : "";
		if (x == 0)
			return sign + "0";
		var p = Math.Max(precision, 1);
		var (digits, scale) = Exact(x);
		var e = digits.ToString(Inv).Length - 1 - scale;
		var q = RoundTo(digits, scale, p - 1 - e);
		var text = q.ToString(Inv);
		if (text.Length > p)
		{
			// Rounded up a digit (9.9995 to 10.00)
			e++;
			text = text[..p];
		}
		if (e >= -4 && e < p)
		{
			// Fixed: p - 1 - e places, trailing zeros dropped
			var places = p - 1 - e;
			string s;
			if (places <= 0)
				s = text + new string('0', -places);
			else
			{
				var padded = text.PadLeft(places + 1, '0');
				s = (padded[..^places] + "." + padded[^places..]).TrimEnd('0').TrimEnd('.');
			}
			return sign + s;
		}
		var mantissa = text.Length > 1 ? (text[..1] + "." + text[1..]).TrimEnd('0').TrimEnd('.') : text;
		return sign + mantissa + Exponent(e);
	}

	/// <summary>Python's repr of a float: the shortest digits that read back as it, "2.0" for two, "1e-05".</summary>
	public static string Repr(double x)
	{
		if (double.IsNaN(x))
			return "NaN";
		if (double.IsInfinity(x))
			return x > 0 ? "Infinity" : "-Infinity";
		var sign = double.IsNegative(x) ? "-" : "";
		if (x == 0)
			return sign + "0.0";
		// The shortest round-trip digits, and where the point goes
		var r = Math.Abs(x).ToString("R", Inv);
		var exp = 0;
		var at = r.IndexOf('E');
		if (at >= 0)
		{
			exp = int.Parse(r[(at + 1)..], Inv);
			r = r[..at];
		}
		var dot = r.IndexOf('.');
		var intLen = dot < 0 ? r.Length : dot;
		var digits = r.Replace(".", "");
		var lead = digits.Length - digits.TrimStart('0').Length;
		digits = digits.Trim('0');
		if (digits.Length == 0)
			digits = "0";
		// x = 0.digits × 10^point
		var point = intLen + exp - lead;
		var e = point - 1;
		if (e < -4 || e >= 16)
			return sign + (digits.Length > 1 ? digits[..1] + "." + digits[1..] : digits) + Exponent(e);
		if (point <= 0)
			return sign + "0." + new string('0', -point) + digits;
		if (point >= digits.Length)
			return sign + digits + new string('0', point - digits.Length) + ".0";
		return sign + digits[..point] + "." + digits[point..];
	}

	private static string Exponent(int e) => "e" + (e < 0 ? "-" : "+") + Math.Abs(e).ToString("00", Inv);

	// |x| exactly, as digits / 10^scale
	private static (BigInteger Digits, int Scale) Exact(double x)
	{
		var bits = BitConverter.DoubleToInt64Bits(Math.Abs(x));
		var exp = (int)((bits >> 52) & 0x7FF);
		var mant = bits & 0xFFFFFFFFFFFFFL;
		if (exp == 0)
			exp = 1;
		else
			mant |= 1L << 52;
		exp -= 1075;
		return exp >= 0 ? (new BigInteger(mant) << exp, 0) : (mant * BigInteger.Pow(5, -exp), -exp);
	}

	// digits / 10^scale × 10^places, rounded to an integer half to even
	private static BigInteger RoundTo(BigInteger digits, int scale, int places)
	{
		if (places >= scale)
			return digits * BigInteger.Pow(10, places - scale);
		var div = BigInteger.Pow(10, scale - places);
		var q = BigInteger.DivRem(digits, div, out var rem);
		var twice = rem * 2;
		if (twice > div || (twice == div && !q.IsEven))
			q++;
		return q;
	}
}

/// <summary>
/// JSON as Python's json.dumps(obj, indent=1) writes it: one space a level, ", " never (a newline instead), ": "
/// after keys, floats as Python's repr ("2.0", not "2") and integers as they are. A value read from text keeps its
/// kind: "1.0" stays a float.
/// </summary>
public static class JsonText
{
	/// <param name="asciiOnly">Escape everything outside ASCII as \uXXXX (Python's ensure_ascii, its default).</param>
	/// <param name="newline">The line ending: Python's text files on Windows write "\r\n".</param>
	public static string Write(JsonNode? node, bool asciiOnly = true, string newline = "\n")
	{
		var sb = new StringBuilder();
		Value(sb, node, 0, asciiOnly, newline);
		return sb.ToString();
	}

	/// <summary>A file as Python's open(path, 'w').write(json.dumps(obj, indent=1)) left it: the platform's line ending.</summary>
	public static string ForFile(JsonNode? node) => Write(node, true, Environment.NewLine);

	private static void Value(StringBuilder sb, JsonNode? node, int depth, bool ascii, string nl)
	{
		switch (node)
		{
			case null:
				sb.Append("null");
				break;
			case JsonObject o:
				if (o.Count == 0)
				{
					sb.Append("{}");
					break;
				}
				sb.Append('{');
				var first = true;
				foreach (var (k, v) in o)
				{
					sb.Append(first ? "" : ",").Append(nl).Append(' ', depth + 1);
					first = false;
					String(sb, k, ascii);
					sb.Append(": ");
					Value(sb, v, depth + 1, ascii, nl);
				}
				sb.Append(nl).Append(' ', depth).Append('}');
				break;
			case JsonArray a:
				if (a.Count == 0)
				{
					sb.Append("[]");
					break;
				}
				sb.Append('[');
				for (var i = 0; i < a.Count; i++)
				{
					sb.Append(i > 0 ? "," : "").Append(nl).Append(' ', depth + 1);
					Value(sb, a[i], depth + 1, ascii, nl);
				}
				sb.Append(nl).Append(' ', depth).Append(']');
				break;
			case JsonValue v:
				Scalar(sb, v, ascii);
				break;
		}
	}

	private static void Scalar(StringBuilder sb, JsonValue v, bool ascii)
	{
		v.TryGetValue<object>(out var o);
		switch (o)
		{
			case string s:
				String(sb, s, ascii);
				break;
			case bool b:
				sb.Append(b ? "true" : "false");
				break;
			case int or long or short or byte:
				sb.Append(Convert.ToInt64(o, CultureInfo.InvariantCulture).ToString(CultureInfo.InvariantCulture));
				break;
			case double d:
				sb.Append(Num.Repr(d));
				break;
			case float f:
				sb.Append(Num.Repr(f));
				break;
			case JsonElement e:
				switch (e.ValueKind)
				{
					case JsonValueKind.String:
						String(sb, e.GetString()!, ascii);
						break;
					case JsonValueKind.Number:
						var raw = e.GetRawText();
						sb.Append(raw.IndexOfAny(['.', 'e', 'E']) >= 0 ? Num.Repr(e.GetDouble()) : raw);
						break;
					case JsonValueKind.True:
						sb.Append("true");
						break;
					case JsonValueKind.False:
						sb.Append("false");
						break;
					default:
						sb.Append("null");
						break;
				}
				break;
			default:
				throw new InvalidOperationException($"Can't write a {o?.GetType().Name ?? "null"} as JSON");
		}
	}

	private static void String(StringBuilder sb, string s, bool ascii)
	{
		sb.Append('"');
		foreach (var c in s)
		{
			switch (c)
			{
				case '"':
					sb.Append("\\\"");
					break;
				case '\\':
					sb.Append("\\\\");
					break;
				case '\n':
					sb.Append("\\n");
					break;
				case '\r':
					sb.Append("\\r");
					break;
				case '\t':
					sb.Append("\\t");
					break;
				case '\b':
					sb.Append("\\b");
					break;
				case '\f':
					sb.Append("\\f");
					break;
				default:
					if (c < 0x20 || (ascii && c > 0x7E))
						sb.Append("\\u").Append(((int)c).ToString("x4", CultureInfo.InvariantCulture));
					else
						sb.Append(c);
					break;
			}
		}
		sb.Append('"');
	}
}
