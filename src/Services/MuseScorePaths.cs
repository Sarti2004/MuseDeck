using System.Diagnostics;

namespace MuseDeck.Services;

internal static class MuseScorePaths
{
	public static string ProcessName { get; } = OperatingSystem.IsMacOS() ? "mscore" : "MuseScore4";

	public static bool IsMuseScoreRunning()
	{
		if (OperatingSystem.IsLinux())
		{
			return LinuxMuseScore.RunningProcesses().Any();
		}

		var processes = Process.GetProcessesByName(ProcessName);
		foreach (var process in processes)
		{
			process.Dispose();
		}

		return processes.Length > 0;
	}

	public static string DataDirectory { get; } = OperatingSystem.IsMacOS()
		? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Library", "Application Support", "MuseScore", "MuseScore4")
		: Path.Combine(
			OperatingSystem.IsLinux()
				? LinuxMuseScore.UsesFlatpak ? Path.Combine(LinuxMuseScore.FlatpakDirectory, "data") : LinuxMuseScore.DataHome
				: Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
			"MuseScore",
			"MuseScore4");

	public static string RecentFilesPath => Path.Combine(DataDirectory, "recent_files.json");

	public static string ShortcutsPath => Path.Combine(DataDirectory, "shortcuts.xml");

	public static string DocumentsDirectory { get; } = Path.Combine(
		OperatingSystem.IsMacOS()
			? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Documents")
			: Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments),
		"MuseScore4");

	public static string PluginsDirectory => ReadPluginsPathSetting() ?? Path.Combine(DocumentsDirectory, "Plugins");

	// MuseScore stores a changed plugins folder as `paths\myPlugins=` in MuseScore4.ini (not on macOS).
	private static string? ReadPluginsPathSetting()
	{
		if (OperatingSystem.IsMacOS())
		{
			return null;
		}

		var configDirectory = OperatingSystem.IsLinux()
			? LinuxMuseScore.UsesFlatpak ? Path.Combine(LinuxMuseScore.FlatpakDirectory, "config") : LinuxMuseScore.ConfigHome
			: Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
		var iniPath = Path.Combine(configDirectory, "MuseScore", "MuseScore4.ini");
		try
		{
			const string Prefix = @"paths\myPlugins=";
			var line = File.Exists(iniPath)
				? File.ReadLines(iniPath).FirstOrDefault(line => line.StartsWith(Prefix, StringComparison.Ordinal))
				: null;
			var value = line?[Prefix.Length..].Trim().Trim('"');
			return string.IsNullOrEmpty(value) ? null : Path.GetFullPath(value);
		}
		catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
		{
			return null;
		}
	}
}
