using System.Text.Json;

namespace MuseDeck.Services;

internal static class RecentFiles
{
	public static IReadOnlyList<string> Read() => Parse(ReadText(MuseScorePaths.RecentFilesPath));

	internal static IReadOnlyList<string> Parse(string? json)
	{
		if (string.IsNullOrWhiteSpace(json))
		{
			return [];
		}

		try
		{
			return [.. (JsonSerializer.Deserialize<string?[]>(json) ?? [])
				.Where(path => !string.IsNullOrWhiteSpace(path))
				.Select(path => Path.GetFullPath(path!))];
		}
		catch (Exception ex) when (ex is JsonException or ArgumentException or NotSupportedException)
		{
			return [];
		}
	}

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
}
