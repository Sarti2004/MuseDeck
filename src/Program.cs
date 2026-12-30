using MacroDeck.Plugin.Hosting;
using MacroDeck.Plugin.Serilog;
using Microsoft.Extensions.DependencyInjection;
using MuseDeck;
using MuseDeck.Palettes;
using MuseDeck.Services;

// Identity, description and icon are not set here: they come from manifest.json at the content root.
var builder = MacroDeckPlugin.CreatePlugin(args);

builder.Services
	.AddSingleton<BridgeServer>()
	.AddSingleton<BridgeLauncher>()
	.AddSingleton<ShortcutCatalog>()
	.AddSingleton<MuseScoreState>()
	.AddSingleton<ScorePosition>()
	.AddSingleton<DeckSwitcher>();

var plugin = builder
	.UseMacroDeckLogging()
	.UseLocalization(Strings.LocalizationCatalog)
	.RegisterIntegration<PluginIntegration>()
	.RegisterIntegration<MuseDeck.ScoreWidget.ScoreWidgetIntegration>()
	.RegisterIntegration<MuseDeck.Variables.VariablesIntegration>()
	.Build();

await plugin.RunAsync();
