using System.IO.Compression;

namespace MuseDeck.Services;

internal static class ScoreThumbnail
{
	private const string EntryName = "Thumbnails/thumbnail.png";

	public static string? FindScoreFile(string? scoreName, IReadOnlyList<string> recentFiles) =>
		string.IsNullOrEmpty(scoreName)
			? null
			: recentFiles.FirstOrDefault(path => string.Equals(Path.GetFileNameWithoutExtension(path), scoreName, StringComparison.OrdinalIgnoreCase));

	public static byte[]? Read(string path)
	{
		try
		{
			using var archive = ZipFile.OpenRead(path);
			if (archive.GetEntry(EntryName) is not { } entry)
			{
				return null;
			}

			using var stream = entry.Open();
			using var buffer = new MemoryStream();
			stream.CopyTo(buffer);
			return buffer.ToArray();
		}
		catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException)
		{
			return null;
		}
	}
}
