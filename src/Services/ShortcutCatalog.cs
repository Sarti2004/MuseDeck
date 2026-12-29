using System.Xml;
using System.Xml.Linq;

namespace MuseDeck.Services;

internal sealed class ShortcutCatalog
{
	private static readonly IReadOnlyList<Shortcut> Defaults = LoadDefaults();

	private readonly Lock _lock = new();
	private readonly string _path;
	private DateTime _loadedWriteTime;
	private IReadOnlyList<Shortcut> _shortcuts = Defaults;

	public ShortcutCatalog()
		: this(MuseScorePaths.ShortcutsPath)
	{
	}

	internal ShortcutCatalog(string path) => _path = path;

	public IReadOnlyList<Shortcut> Shortcuts
	{
		get
		{
			lock (_lock)
			{
				var writeTime = File.Exists(_path) ? File.GetLastWriteTimeUtc(_path) : DateTime.MinValue;
				if (writeTime != _loadedWriteTime)
				{
					_shortcuts = WithDefaults(Load(_path));
					_loadedWriteTime = writeTime;
				}

				return _shortcuts;
			}
		}
	}

	private static IReadOnlyList<Shortcut> WithDefaults(IReadOnlyList<Shortcut> shortcuts) =>
		[.. shortcuts
			.Where(shortcut => shortcut.Action != BridgeInstaller.ShortcutAction)
			.Concat(Defaults)
			.DistinctBy(shortcut => shortcut.Action, StringComparer.Ordinal)
			.OrderBy(shortcut => shortcut.Action, StringComparer.Ordinal)];

	private static IReadOnlyList<Shortcut> LoadDefaults()
	{
		using var stream = typeof(ShortcutCatalog).Assembly.GetManifestResourceStream("DefaultCommands.txt")!;
		using var reader = new StreamReader(stream);
		return [.. reader.ReadToEnd()
			.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
			.Select(action => new Shortcut(action, string.Empty))];
	}

	internal static IReadOnlyList<Shortcut> Load(string path)
	{
		try
		{
			return File.Exists(path) ? Parse(XDocument.Load(path)) : [];
		}
		catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or XmlException)
		{
			return [];
		}
	}

	internal static IReadOnlyList<Shortcut> Parse(XDocument document) =>
		[.. document.Descendants("SC")
			.Select(element => new Shortcut(
				element.Element("key")?.Value.Trim() ?? string.Empty,
				string.Join(", ", element.Elements("seq").Select(seq => seq.Value.Trim()).Where(seq => seq.Length > 0))))
			.Where(shortcut => shortcut.Action.Length > 0)
			.DistinctBy(shortcut => shortcut.Action, StringComparer.Ordinal)
			.OrderBy(shortcut => shortcut.Action, StringComparer.Ordinal)];
}

internal sealed record Shortcut(string Action, string Sequence);
