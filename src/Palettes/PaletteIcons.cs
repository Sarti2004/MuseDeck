using System.Collections.Concurrent;
using System.Text.Json;
using MacroDeck.Sdk.Ui;
using Serilog;

namespace MuseDeck.Palettes;


internal sealed class PaletteIcons(Func<IUiResourceRegistry?> resources, ILogger logger)
{
	private const string PackKey = "musescore-palettes";

	private const int ParallelLookups = 6;

	private static readonly Dictionary<string, string> Names = LoadNames();

	private readonly ILogger _logger = logger.ForContext<PaletteIcons>();
	private readonly ConcurrentDictionary<string, Guid> _ids = new(StringComparer.Ordinal);
	private int _failureReported;

	public Guid? Find(string key) => Names.TryGetValue(key, out var name) && _ids.TryGetValue(name, out var id) ? id : null;

	public async Task<bool> LoadAsync(IEnumerable<string> keys, CancellationToken cancellationToken)
	{
		var missing = keys.Select(key => Names.GetValueOrDefault(key)).OfType<string>().Distinct().Where(name => !_ids.ContainsKey(name)).ToList();
		if (missing.Count == 0 || resources() is not { } registry)
		{
			return false;
		}

		var found = 0;
		await Parallel.ForEachAsync(
			missing,
			new ParallelOptions { MaxDegreeOfParallelism = ParallelLookups, CancellationToken = cancellationToken },
			async (name, token) =>
			{
				try
				{
					var resource = await registry.GetPluginIconAsync(PackKey, name, token).ConfigureAwait(false);
					if (ReadId(resource.ResourceId) is { } id)
					{
						_ids[name] = id;
						Interlocked.Increment(ref found);
					}
				}
				catch (Exception ex) when (ex is not OperationCanceledException)
				{

					if (Interlocked.Exchange(ref _failureReported, 1) == 0)
					{
						_logger.Warning(ex, "Palette icon {Name} was not found; showing text instead.", name);
					}
				}
			}).ConfigureAwait(false);
		return found > 0;
	}

	// Buttons take icons only by id,  perhaps followed by ".a".
	internal static Guid? ReadId(string resourceId)
	{
		foreach (var part in resourceId.Split('.'))
		{
			if (Guid.TryParseExact(part, "D", out var id))
			{
				return id;
			}
		}

		return null;
	}

	private static Dictionary<string, string> LoadNames()
	{
		using var stream = typeof(PaletteIcons).Assembly.GetManifestResourceStream("PaletteIcons.json")!;
		return JsonSerializer.Deserialize<Dictionary<string, string>>(stream)!;
	}
}
