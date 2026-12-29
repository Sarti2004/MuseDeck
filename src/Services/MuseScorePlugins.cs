using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace MuseDeck.Services;

internal sealed class MuseScorePlugins(Func<string> extensionsDirectory, Func<string> pluginsDirectory)
{
	internal static readonly IReadOnlyList<MuseScorePlugin> Bundled =
	[
		new("Color Notes", "action://extensions/colornotes?action=0"),
		new("Courtesy Accidentals: Add", "action://extensions/courtesy_accidentals?action=add"),
		new("Courtesy Accidentals: Configure", "action://extensions/courtesy_accidentals?action=configure"),
		new("Courtesy Accidentals: Remove", "action://extensions/courtesy_accidentals?action=remove"),
		new("Lilypond Lyrics", "action://extensions/v1/lilyrics/lilyrics.qml?action=main"),
		new("Mirror Intervals", "action://extensions/v1/intervals/mirror-intervals-3.qml?action=main"),
		new("Note Names", "action://extensions/v1/note_names/notenames.qml?action=main"),
		new("Retrograde", "action://extensions/v1/new_retrograde/newretrograde.qml?action=main"),
		new("Tuning and temperaments", "action://extensions/v1/tuning/tuning.qml?action=main"),
	];

	private static readonly EnumerationOptions Recursive = new() { RecurseSubdirectories = true, MaxRecursionDepth = 8 };

	public MuseScorePlugins()
		: this(() => Path.Combine(MuseScorePaths.DataDirectory, "extensions"), () => MuseScorePaths.PluginsDirectory)
	{
	}

	public IReadOnlyList<MuseScorePlugin> ReadEnabled()
	{
		var enabled = ParseEnabled(ReadText(Path.Combine(extensionsDirectory(), "config.json")));
		return [.. Read().Where(plugin => enabled.Contains(UriPath(plugin.Action)!))];
	}

	public IReadOnlyList<MuseScorePlugin> Read()
	{
		var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
		return [.. Bundled
			.Concat(ReadFolders(extensionsDirectory(), pluginsDirectory()))
			.Where(plugin => plugin.Action != BridgeInstaller.ShortcutAction
				&& !plugin.Action.StartsWith(BridgeInstaller.StarterUri + "?", StringComparison.Ordinal))
			.DistinctBy(plugin => plugin.Action, StringComparer.Ordinal)
			.Select(plugin => names.Add(plugin.Name) ? plugin : plugin with { Name = $"{plugin.Name} ({Location(plugin.Action)})" })
			.OrderBy(plugin => plugin.Name, StringComparer.OrdinalIgnoreCase)];
	}

	public MuseScorePlugin? Find(string name)
	{
		var plugins = Read();
		return plugins.FirstOrDefault(plugin => plugin.Name == name)
			?? plugins.FirstOrDefault(plugin => string.Equals(plugin.Name, name, StringComparison.OrdinalIgnoreCase));
	}

	internal static IEnumerable<MuseScorePlugin> ReadFolders(string extensions, string plugins) =>
		ReadFiles(extensions, "manifest.json", (_, text) => ParseManifest(text)).Concat(ReadFiles(plugins, "*.qml", ParseQml));

	internal static IReadOnlySet<string> ParseEnabled(string? configJson)
	{
		try
		{
			var entries = string.IsNullOrWhiteSpace(configJson) ? null : JsonNode.Parse(configJson) as JsonArray;
			return (entries ?? [])
				.OfType<JsonObject>()
				.Where(entry => entry["actions"] is JsonArray actions
					&& actions.OfType<JsonObject>().Any(action => Text(action, "exec_point") is { Length: > 0 } and not "disabled"))
				.Select(entry => UriPath(Text(entry, "uri")))
				.OfType<string>()
				.ToHashSet(StringComparer.Ordinal);
		}
		catch (JsonException)
		{
			return new HashSet<string>();
		}
	}

	internal static IReadOnlyList<MuseScorePlugin> ParseManifest(string json)
	{
		JsonObject? manifest;
		try
		{
			manifest = JsonNode.Parse(json) as JsonObject;
		}
		catch (JsonException)
		{
			return [];
		}

		if (UriPath(Text(manifest, "uri")) is not { Length: > 0 } path
			|| path.StartsWith("extensions/dev/", StringComparison.Ordinal)
			|| Text(manifest, "title") is not { Length: > 0 } title
			|| manifest!["actions"] is not JsonArray actions)
		{
			return [];
		}

		var plugins = new List<MuseScorePlugin>();
		for (var i = 0; i < actions.Count; i++)
		{
			var action = actions[i] as JsonObject;
			if (action?["show_on_appmenu"] is JsonValue shown && shown.TryGetValue<bool>(out var isShown) && !isShown)
			{
				continue;
			}

			var code = Text(action, "code") ?? i.ToString(CultureInfo.InvariantCulture);
			var name = actions.Count == 1 ? title : $"{title}: {(Text(action, "title") is { Length: > 0 } actionTitle ? actionTitle : code)}";
			plugins.Add(new MuseScorePlugin(name, $"action://{path}?action={code}"));
		}

		return plugins;
	}

	internal static IReadOnlyList<MuseScorePlugin> ParseQml(string relativePath, string qml)
	{
		if (!qml.Contains('{') || !qml.Contains("MuseScore", StringComparison.Ordinal) || relativePath.Contains("dev_test_", StringComparison.Ordinal))
		{
			return [];
		}

		var title = ReadTitle(qml);
		return
		[
			new MuseScorePlugin(
				string.IsNullOrEmpty(title) ? Path.GetFileNameWithoutExtension(relativePath) : title,
				$"action://extensions/v1/{relativePath.ToLowerInvariant()}?action=main"),
		];
	}

	// Like MuseScore, only looks at the properties before the root item's first nested block.
	private static string? ReadTitle(string qml)
	{
		const string CompatibilityPrefix = "//4.4 ";
		const string Property = "title:";

		var insideRoot = false;
		foreach (var rawLine in qml.Split('\n'))
		{
			var line = rawLine.Trim();
			if (line.StartsWith(CompatibilityPrefix, StringComparison.Ordinal))
			{
				line = line[CompatibilityPrefix.Length..];
			}

			if (line.StartsWith('/'))
			{
				continue;
			}

			if (line.EndsWith('{'))
			{
				if (insideRoot)
				{
					return null;
				}

				insideRoot = true;
			}
			else if (line.StartsWith(Property, StringComparison.Ordinal))
			{
				return Unquote(line[Property.Length..].Trim().TrimEnd(';'));
			}
		}

		return null;
	}

	private static string Unquote(string value)
	{
		if (value.StartsWith("qsTr(\"", StringComparison.Ordinal) && value.EndsWith("\")", StringComparison.Ordinal) && value.Length >= 8)
		{
			return value[6..^2];
		}

		return value.Length >= 2 && value.StartsWith('"') && value.EndsWith('"') ? value[1..^1] : value;
	}

	private static List<MuseScorePlugin> ReadFiles(string directory, string pattern, Func<string, string, IReadOnlyList<MuseScorePlugin>> parse)
	{
		var plugins = new List<MuseScorePlugin>();
		try
		{
			if (!Directory.Exists(directory))
			{
				return plugins;
			}

			foreach (var file in Directory.EnumerateFiles(directory, pattern, Recursive).Order(StringComparer.Ordinal))
			{
				try
				{
					plugins.AddRange(parse(Path.GetRelativePath(directory, file).Replace('\\', '/'), File.ReadAllText(file)));
				}
				catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
				{
					// One unreadable plugin doesn't hide the others.
				}
			}
		}
		catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
		{
		}

		return plugins;
	}

	private static string Location(string action)
	{
		var path = UriPath(action)!;
		foreach (var prefix in new[] { "extensions/v1/", "extensions/" })
		{
			if (path.StartsWith(prefix, StringComparison.Ordinal))
			{
				return path[prefix.Length..];
			}
		}

		return path;
	}

	private static string? UriPath(string? uri) => uri?.Split("://", 2) is [_, var path] ? path.Split('?')[0] : null;

	private static string? ReadText(string path)
	{
		try
		{
			return File.Exists(path) ? File.ReadAllText(path) : null;
		}
		catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
		{
			return null;
		}
	}

	private static string? Text(JsonObject? parent, string name) =>
		parent?[name] is JsonValue value && value.TryGetValue<string>(out var text) ? text : null;
}

internal sealed record MuseScorePlugin(string Name, string Action);
