using System.Diagnostics;
using System.Globalization;

namespace MuseDeck.Services;

internal static class LinuxMuseScore
{
	public const string FlatpakId = "org.musescore.MuseScore";

	// Surrounds the arguments that `flatpak run --file-forwarding` makes readable inside the sandbox.
	private const string ForwardedFiles = "@@";

	private static readonly string[] ExecutableNames = ["mscore4portable", "mscore", "musescore", "mscore4", "musescore4"];

	private static string Home => Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);

	public static string DataHome => XdgDirectory("XDG_DATA_HOME", Path.Combine(".local", "share"));

	public static string ConfigHome => XdgDirectory("XDG_CONFIG_HOME", ".config");

	public static string FlatpakDirectory => Path.Combine(Home, ".var", "app", FlatpakId);

	// True when the Flatpak is the MuseScore this user runs, going by which one started last.
	public static bool UsesFlatpak { get; } = PrefersFlatpak(
		Path.Combine(DataHome, "MuseScore", "MuseScore4"),
		Path.Combine(FlatpakDirectory, "data", "MuseScore", "MuseScore4"));

	internal static bool PrefersFlatpak(string nativeData, string flatpakData) =>
		Directory.Exists(flatpakData) && (!Directory.Exists(nativeData) || LastStarted(flatpakData) > LastStarted(nativeData));


	public static IEnumerable<int> RunningProcesses()
	{
		foreach (var directory in Directory.EnumerateDirectories("/proc"))
		{
			if (int.TryParse(Path.GetFileName(directory), NumberStyles.None, CultureInfo.InvariantCulture, out var processId)
				&& ExecutablePath(processId) is { } path
				&& IsExecutableName(Path.GetFileName(path)))
			{
				yield return processId;
			}
		}
	}

	internal static bool IsExecutableName(string name) => ExecutableNames.Contains(name, StringComparer.Ordinal);


	public static void Open(string scorePath)
	{
		var command = FindCommand() ?? ["xdg-open"];
		string[] closing = command[^1] == ForwardedFiles ? [ForwardedFiles] : [];

		var start = new ProcessStartInfo("/bin/sh") { UseShellExecute = false };
		foreach (var argument in (string[])["-c", "\"$@\" </dev/null >/dev/null 2>&1 &", "sh", .. command, scorePath, .. closing])
		{
			start.ArgumentList.Add(argument);
		}

		using var process = Process.Start(start);
		process?.WaitForExit(TimeSpan.FromSeconds(5));
	}

	private static string[]? FindCommand()
	{
		foreach (var processId in RunningProcesses())
		{
			if (RunningCommand(processId) is { } running)
			{
				return running;
			}
		}

		var flatpak = FlatpakCommand();
		if (UsesFlatpak && flatpak is not null)
		{
			return flatpak;
		}

		return ExecutableNames.Select(FindOnPath).FirstOrDefault(path => path is not null) is { } installed
			? [installed]
			: FindAppImage() is { } appImage ? [appImage] : flatpak;
	}

	private static string[]? RunningCommand(int processId)
	{
		if (EnvironmentVariable(processId, "APPIMAGE") is { } appImage && File.Exists(appImage))
		{
			return [appImage];
		}

		var path = ExecutablePath(processId);
		return path is null || path.StartsWith("/app/", StringComparison.Ordinal) ? FlatpakCommand()
			: File.Exists(path) ? [path]
			: null;
	}

	private static string[]? FlatpakCommand() =>
		Directory.Exists(FlatpakDirectory) && FindOnPath("flatpak") is { } flatpak
			? [flatpak, "run", "--file-forwarding", FlatpakId, ForwardedFiles]
			: null;

	private static string? FindAppImage() =>
		LatestAppImage(
		[
			Path.Combine(Home, "Applications"),
			Path.Combine(Home, ".local", "bin"),
			Path.Combine(Home, "Downloads"),
			"/opt",
		]);

	internal static string? LatestAppImage(IEnumerable<string> directories)
	{
		foreach (var directory in directories)
		{
			try
			{
				var latest = Directory.Exists(directory)
					? Directory.EnumerateFiles(directory, "MuseScore*4*.AppImage")
						.Where(IsExecutable)
						.OrderByDescending(File.GetLastWriteTimeUtc)
						.FirstOrDefault()
					: null;
				if (latest is not null)
				{
					return latest;
				}
			}
			catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
			{
			}
		}

		return null;
	}

	private static string? FindOnPath(string name) =>
		(Environment.GetEnvironmentVariable("PATH") ?? string.Empty)
			.Split(':', StringSplitOptions.RemoveEmptyEntries)
			.Append(Path.Combine(Home, ".local", "bin"))
			.Select(directory => Path.Combine(directory, name))
			.FirstOrDefault(path => File.Exists(path) && IsExecutable(path));

	private static bool IsExecutable(string path) =>
		!OperatingSystem.IsWindows()
		&& (File.GetUnixFileMode(path) & (UnixFileMode.UserExecute | UnixFileMode.GroupExecute | UnixFileMode.OtherExecute)) != 0;

	private static string? ExecutablePath(int processId)
	{
		try
		{
			if (new FileInfo($"/proc/{processId}/exe").LinkTarget is { Length: > 0 } target)
			{
				return target;
			}
		}
		catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
		{
		}

		// Sandboxed processes may hide the link but still show their command line.
		return ReadEntries(processId, "cmdline").FirstOrDefault(argument => argument.Length > 0);
	}

	private static string? EnvironmentVariable(int processId, string name) =>
		ReadEntries(processId, "environ")
			.FirstOrDefault(entry => entry.StartsWith(name + "=", StringComparison.Ordinal))?[(name.Length + 1)..];

	private static string[] ReadEntries(int processId, string file)
	{
		try
		{
			return File.ReadAllText($"/proc/{processId}/{file}").Split('\0');
		}
		catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
		{
			return [];
		}
	}

    // I don't think someone would read it anyway, and its time to sleep
	private static DateTime LastStarted(string dataDirectory) =>
		Directory.GetLastWriteTimeUtc(Path.Combine(dataDirectory, "logs"));

	private static string XdgDirectory(string variable, string fallback) =>
		Environment.GetEnvironmentVariable(variable) is { Length: > 0 } path && Path.IsPathRooted(path) ? path : Path.Combine(Home, fallback);
}
