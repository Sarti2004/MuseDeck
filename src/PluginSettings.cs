using System.Globalization;

namespace MuseDeck;

internal sealed record PluginSettings(int Port)
{
	public const int DefaultPort = 8094;

	public static PluginSettings Default { get; } = new(DefaultPort);

	public static class Keys
	{
		public const string EntryTitle = "Settings";
		public const string Port = "port";

		public static IReadOnlyList<string> All { get; } = [Port];
	}

	public static bool IsValidPort(int port) => port is >= 1024 and <= 65535;

	public static PluginSettings FromStrings(Func<string, string?> read) =>
		new(int.TryParse(read(Keys.Port), NumberStyles.Integer, CultureInfo.InvariantCulture, out var port) && IsValidPort(port)
			? port
			: DefaultPort);

	public IReadOnlyDictionary<string, string> ToStrings() =>
		new Dictionary<string, string>(StringComparer.Ordinal) { [Keys.Port] = Port.ToString(CultureInfo.InvariantCulture) };
}
