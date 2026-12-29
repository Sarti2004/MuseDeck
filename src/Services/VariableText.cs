using System.Text.RegularExpressions;
using MacroDeck.Plugin.Hosting.Integrations.HostApis;
using MacroDeck.Sdk;
using Serilog;

namespace MuseDeck.Services;

internal static partial class VariableText
{
	private static readonly TimeSpan LookupTimeout = TimeSpan.FromSeconds(2);

	public static async Task<string> ResolveAsync(string content, IIntegrationContext? context, ILogger logger)
	{
		var matches = Placeholder().Matches(content);
		if (context is null || matches.Count == 0)
		{
			return content;
		}

		var values = new Dictionary<string, string>(StringComparer.Ordinal);
		foreach (var name in matches.Select(match => match.Groups["name"].Value).Distinct(StringComparer.Ordinal))
		{
			try
			{
				var handle = await context.Variables.GetByNameAsync(name).WaitAsync(LookupTimeout).ConfigureAwait(false);
				if (handle?.Value?.ToString() is { } value)
				{
					values[name] = value;
				}
			}
			catch (TimeoutException)
			{
				logger.Warning("Timed out resolving Macro Deck variable {Variable}.", name);
			}
		}

		return Placeholder().Replace(content, match => values.GetValueOrDefault(match.Groups["name"].Value, match.Value));
	}

	[GeneratedRegex(@"\$\{(?<name>[a-zA-Z0-9_.\-]+)\}")]
	private static partial Regex Placeholder();
}
