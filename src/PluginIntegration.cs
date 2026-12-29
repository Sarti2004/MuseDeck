using System.Globalization;
using MacroDeck.Localization;
using MacroDeck.Plugin.Hosting.Integrations.HostApis;
using MacroDeck.Sdk;
using MacroDeck.Sdk.Actions;
using MacroDeck.Sdk.ConfigFlow;
using MacroDeck.Sdk.Profiles;
using MuseDeck.Actions;
using MuseDeck.Integration;
using MuseDeck.Palettes;
using MuseDeck.Services;
using Serilog;

namespace MuseDeck;

internal sealed class PluginIntegration : IPluginIntegration, IConfigFlowProvider, IProfileProvider, IDisposable
{
	private readonly ILogger _logger;
	private readonly BridgeServer _bridge;
	private readonly BridgeLauncher _launcher;
	private readonly PaletteDeck _palettes;
	private readonly DeckSwitcher _switcher;
	private readonly IPluginCatalogNotifier _catalogNotifier;

	private volatile IIntegrationContext? _context;
	private volatile PluginSettings _settings = PluginSettings.Default;

	public PluginIntegration(
		BridgeServer bridge,
		BridgeLauncher launcher,
		ShortcutCatalog shortcuts,
		DeckSwitcher switcher,
		IPluginCatalogNotifier catalogNotifier,
		ILogger logger)
	{
		_logger = logger.ForContext<PluginIntegration>();
		_bridge = bridge;
		_launcher = launcher;
		_catalogNotifier = catalogNotifier;
		_palettes = new PaletteDeck(bridge, new PaletteIcons(() => _context?.UiResources, logger), PaletteLabels, logger);
		_palettes.Changed += OnPalettesChanged;
		_switcher = switcher;
		_switcher.Opening += _palettes.Show;
		Actions =
		[
			new RunCommandAction(bridge, shortcuts, () => _context, logger),
			new RunPluginAction(bridge, new MuseScorePlugins(), () => _context, logger),
			new OpenRecentFileAction(),
			new ShowPalettesAction(_palettes, _switcher),
		];
	}

	public IReadOnlyList<IActionDefinition> Actions { get; }

	public string ProviderName => "MuseScore";

	public bool AllowsMultipleConfigurations => false;

	public bool RequiresConfiguration => false;

	public async Task InitializeAsync(IIntegrationContext context)
	{
		_context = context;
		_switcher.Attach(context.Deck);
		_settings = await ReadSettingsAsync(context).ConfigureAwait(false);
		await _bridge.StartAsync(_settings.Port).ConfigureAwait(false);
		BridgeInstaller.Install(_settings.Port, _logger);
		_launcher.Start();
		_logger.Information("Initialized with bridge port {Port}.", _settings.Port);
	}

	public Task ShutdownAsync()
	{
		_switcher.Detach();
		_context = null;
		return Task.CompletedTask;
	}

	public void Dispose()
	{
		_palettes.Changed -= OnPalettesChanged;
		_switcher.Opening -= _palettes.Show;
		_switcher.Detach();
		_palettes.Dispose();
	}

	public IReadOnlyList<VirtualProfileDescriptor> GetProfiles() => _palettes.Profiles;

	public async Task HandleWidgetInteractionAsync(string profileId, string folderId, string widgetId, WidgetInteraction interaction)
	{
		if (await _palettes.PressAsync(widgetId, interaction).ConfigureAwait(false)
			&& await _switcher.LeaveAsync().ConfigureAwait(false))
		{
			_palettes.Reset();
		}
	}

	public IConfigFlow CreateConfigFlow() => new SettingsConfigFlow(_settings);

	private void OnPalettesChanged() => _catalogNotifier.CatalogChanged("virtual-profiles", "provider", "Palettes changed");

	private static PaletteDeckLabels PaletteLabels() =>
		new(
			new PalettesProfileLabels(
				Text(Strings.Palettes.ProfileName()),
				Text(Strings.Palettes.Back()),
				Text(Strings.Palettes.More()),
				Text(Strings.Palettes.Exit())),
			Text(Strings.Palettes.NotConnected()),
			Text(Strings.Palettes.Unavailable()),
			Text(Strings.Palettes.NothingSelected()),
			Text(Strings.Palettes.Failed()));

	// Profile descriptors take plain strings, so labels are resolved against the current culture here.
	private static string Text(LocalizedString text)
	{
		var catalog = Strings.LocalizationCatalog;
		return catalog.TryGetTemplate(CultureInfo.CurrentUICulture.Name, text.Key.Name, out var template)
			|| catalog.TryGetTemplate(catalog.DefaultCulture, text.Key.Name, out template)
				? template
				: text.Key.Name;
	}

	private static async Task<PluginSettings> ReadSettingsAsync(IIntegrationContext context)
	{
		var entries = await context.Config.GetEntriesAsync().ConfigureAwait(false);
		var entry = entries.FirstOrDefault(entry => string.Equals(entry.Title, PluginSettings.Keys.EntryTitle, StringComparison.Ordinal))
			?? (entries.Count > 0 ? entries[0] : null);
		if (entry is null)
		{
			return PluginSettings.Default;
		}

		var values = new Dictionary<string, string?>(StringComparer.Ordinal);
		foreach (var key in PluginSettings.Keys.All)
		{
			values[key] = await context.Config.GetStringAsync(entry.Id, key).ConfigureAwait(false);
		}

		return PluginSettings.FromStrings(key => values.GetValueOrDefault(key));
	}
}
