namespace Analysis;

/// <summary>
/// Where a tool reads and writes its text files: the disk, or memory (for tests, and for a pipeline that hands one
/// step's output to the next without writing it). Text is read with its line endings as "\n".
/// </summary>
public interface IFiles
{
	bool Exists(string path);

	string ReadText(string path);

	/// <summary>Writes the text as it is (its line endings included), making the folders it needs.</summary>
	void WriteText(string path, string text);
}

public sealed class DiskFiles : IFiles
{
	public static readonly DiskFiles Instance = new();

	public bool Exists(string path) => File.Exists(path);

	public string ReadText(string path) => TextLines.Normal(File.ReadAllText(path));

	public void WriteText(string path, string text)
	{
		var dir = Path.GetDirectoryName(Path.GetFullPath(path));
		if (dir is not null)
			Directory.CreateDirectory(dir);
		File.WriteAllText(path, text);
	}
}

/// <summary>Files in memory, by path (either slash).</summary>
public sealed class MemoryFiles : IFiles
{
	public SortedDictionary<string, string> Files { get; } = new(StringComparer.Ordinal);

	public static string Key(string path) => path.Replace('\\', '/');

	public bool Exists(string path) => Files.ContainsKey(Key(path));

	public string ReadText(string path) =>
		Files.TryGetValue(Key(path), out var t) ? TextLines.Normal(t) : throw new FileNotFoundException(path);

	public void WriteText(string path, string text) => Files[Key(path)] = text;

	public string this[string path]
	{
		get => Files[Key(path)];
		set => Files[Key(path)] = value;
	}
}

public static class TextLines
{
	/// <summary>Line endings as "\n", as Python's text mode reads them.</summary>
	public static string Normal(string text) => text.Replace("\r\n", "\n").Replace('\r', '\n');

	/// <summary>Line endings as the platform writes them, as Python's text mode writes them.</summary>
	public static string Platform(string text) => Environment.NewLine == "\n" ? text : Normal(text).Replace("\n", Environment.NewLine);
}
