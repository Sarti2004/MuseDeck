using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using System.Xml;
using System.Xml.Linq;
using Serilog;

namespace MuseDeck.Services;

internal static partial class BridgeInstaller
{
	public const string FileName = "MuseDeckBridge.qml";

	internal const string BundledFileName = "MuseDeckBridge.txt";
	internal const string StateFileName = "BridgeState.js";

	internal const string ExtensionUri = "musescore://extensions/v1/musedeckbridge/musedeckbridge.qml";
	internal const string OnProjectOpened = "onpost_project_opened";
	internal const string ShortcutAction = "action://extensions/v1/musedeckbridge/musedeckbridge.qml?action=main";
	internal const string ShortcutSequence = "Ctrl+Alt+Shift+F12";


	internal const string StarterUri = "action://extensions/musedeckstarter";

	internal const string StarterManifest = $$"""
		{
		  "uri": "{{StarterUri}}",
		  "type": "macros",
		  "title": "MuseDeck Bridge starter",
		  "description": "Starts MuseDeck Bridge when a score opens.",
		  "version": "1.0",
		  "apiversion": 1,
		  "ui_context": "Any",
		  "actions": [
		    { "code": "main", "path": "main.js", "func": "main", "show_on_appmenu": false }
		  ]
		}

		""";

	internal const string StarterScript = $$"""
		function main() {
		    cmd("{{ShortcutAction}}")
		}

		""";

	private static string BundledDirectory => Path.Combine(AppContext.BaseDirectory, "Bridge");

	private static string StarterDirectory => Path.Combine(MuseScorePaths.DataDirectory, "extensions", "musedeckstarter");

	private static string ExtensionsConfigPath => Path.Combine(MuseScorePaths.DataDirectory, "extensions", "config.json");

	public static void Install(int port, ILogger logger)
	{
		if (!Directory.Exists(MuseScorePaths.DocumentsDirectory))
		{
			return;
		}

		try
		{
			CopyBridge(port, logger);
			EnableAutoStart(ExtensionUri, logger);
			InstallStarter(logger);
			AddShortcut(logger);
		}
		catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException or XmlException)
		{
			logger.Warning(ex, "The MuseScore bridge could not be installed.");
		}
	}

	public static bool CanLaunchFromShortcut()
	{
		try
		{
			var config = File.Exists(ExtensionsConfigPath) ? File.ReadAllText(ExtensionsConfigPath) : null;
			return !IsDisabled(config)
				&& ShortcutCatalog.Load(MuseScorePaths.ShortcutsPath)
					.Any(shortcut => shortcut.Action == ShortcutAction && shortcut.Sequence == ShortcutSequence);
		}
		catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
		{
			return false;
		}
	}

	internal static bool IsDisabled(string? configJson)
	{
		var entries = string.IsNullOrWhiteSpace(configJson) ? null : JsonNode.Parse(configJson) as JsonArray;
		var entry = entries?.OfType<JsonObject>().FirstOrDefault(entry => (string?)entry["uri"] == ExtensionUri);
		return entry?["actions"] is JsonArray actions && actions.OfType<JsonObject>()
			.Any(action => (string?)action["code"] == "main" && (string?)action["exec_point"] == "disabled");
	}

	internal static string? WithShortcut(string? shortcutsXml)
	{
		var document = string.IsNullOrWhiteSpace(shortcutsXml) ? new XDocument(new XElement("Shortcuts")) : XDocument.Parse(shortcutsXml);
		document.Declaration ??= new XDeclaration("1.0", "UTF-8", null);
		var root = document.Root ?? throw new XmlException("The shortcuts file has no root element.");

		var entry = root.Elements("SC").FirstOrDefault(element => element.Element("key")?.Value.Trim() == ShortcutAction);
		if (entry is null)
		{
			root.Add(new XElement("SC", new XElement("key", ShortcutAction), new XElement("seq", ShortcutSequence)));
		}
		else if (entry.Elements("seq").Any(seq => seq.Value.Trim().Length > 0))
		{
			return null;
		}
		else
		{
			entry.Elements("seq").Remove();
			entry.Add(new XElement("seq", ShortcutSequence));
		}

		return $"{document.Declaration}\n{document}\n";
	}

	internal static string WithPort(string qml, int port) =>
		PortProperty().Replace(qml, "${prefix}" + port.ToString(CultureInfo.InvariantCulture), 1);

	internal static string? WithAutoStart(string? configJson, string uri = ExtensionUri)
	{
		var entries = string.IsNullOrWhiteSpace(configJson) ? [] : JsonNode.Parse(configJson) as JsonArray ?? [];
		var entry = entries.OfType<JsonObject>().FirstOrDefault(entry => (string?)entry["uri"] == uri);
		if (entry is null)
		{
			entry = new JsonObject { ["actions"] = new JsonArray(), ["uri"] = uri };
			entries.Add(entry);
		}

		if (entry["actions"] is not JsonArray actions)
		{
			entry["actions"] = actions = [];
		}

		var main = actions.OfType<JsonObject>().FirstOrDefault(action => (string?)action["code"] == "main");
		if (main is null)
		{
			actions.Add(new JsonObject { ["code"] = "main", ["exec_point"] = OnProjectOpened });
		}
		else if ((string?)main["exec_point"] is OnProjectOpened or "disabled")
		{
			// Already set, or turned off by the user in MuseScore.
			return null;
		}
		else
		{
			main["exec_point"] = OnProjectOpened;
		}

		return entries.ToJsonString(new JsonSerializerOptions { WriteIndented = true });
	}

	private static void CopyBridge(int port, ILogger logger)
	{
		var bridge = Path.Combine(BundledDirectory, BundledFileName);
		var state = Path.Combine(BundledDirectory, StateFileName);
		if (!File.Exists(bridge) || !File.Exists(state))
		{
			return;
		}

		var directory = Path.Combine(MuseScorePaths.PluginsDirectory, "MuseDeckBridge");
		var changed = WriteIfChanged(Path.Combine(directory, StateFileName), File.ReadAllText(state));
		changed |= WriteIfChanged(Path.Combine(directory, FileName), WithPort(File.ReadAllText(bridge), port));
		if (changed)
		{
			logger.Information("Installed the MuseScore bridge to {Path}.", directory);
		}
	}

	private static void InstallStarter(ILogger logger)
	{
		var manifest = Path.Combine(StarterDirectory, "manifest.json");
		if (IsDisabled(File.Exists(ExtensionsConfigPath) ? File.ReadAllText(ExtensionsConfigPath) : null))
		{
			// Running a disabled bridge makes MuseScore ask to enable it, which would happen for every score.
			// Without its manifest the starter doesn't load.
			if (File.Exists(manifest))
			{
				File.Delete(manifest);
			}

			return;
		}

		var changed = WriteIfChanged(Path.Combine(StarterDirectory, "main.js"), StarterScript);
		changed |= WriteIfChanged(manifest, StarterManifest);
		if (changed)
		{
			logger.Information("Installed the MuseScore bridge starter to {Path}.", StarterDirectory);
		}

		EnableAutoStart(StarterUri, logger);
	}

	private static bool WriteIfChanged(string path, string content)
	{
		if (File.Exists(path) && File.ReadAllText(path) == content)
		{
			return false;
		}

		Directory.CreateDirectory(Path.GetDirectoryName(path)!);
		File.WriteAllText(path, content);
		return true;
	}

	private static void EnableAutoStart(string uri, ILogger logger)
	{
		var path = ExtensionsConfigPath;
		var updated = WithAutoStart(File.Exists(path) ? File.ReadAllText(path) : null, uri);
		if (updated is null)
		{
			return;
		}

		Directory.CreateDirectory(Path.GetDirectoryName(path)!);
		File.WriteAllText(path, updated);
		logger.Information("Set {Uri} to run when a score opens in MuseScore.", uri);
	}

	private static void AddShortcut(ILogger logger)
	{
		var path = MuseScorePaths.ShortcutsPath;
		var updated = WithShortcut(File.Exists(path) ? File.ReadAllText(path) : null);
		if (updated is null)
		{
			return;
		}

		Directory.CreateDirectory(Path.GetDirectoryName(path)!);
		File.WriteAllText(path, updated);
		logger.Information("Added the MuseScore bridge shortcut {Sequence}.", ShortcutSequence);
	}

	[GeneratedRegex(@"(?<prefix>readonly property int port:\s*)\d+")]
	private static partial Regex PortProperty();
}
