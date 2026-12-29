using MacroDeck.Localization;
using MacroDeck.Sdk.Actions;
using MacroDeck.Sdk.ConfigFlow;
using MuseDeck.Actions;

namespace MuseDeck.Integration;

internal sealed class SettingsConfigFlow(PluginSettings current) : IConfigFlow
{
	private const string SettingsStepId = "settings";

	public Task<ConfigFlowResult> StartAsync(IConfigFlowContext context, CancellationToken cancellationToken) =>
		Task.FromResult(ConfigFlowResult.Step(BuildSettingsStep(current)));

	public Task<ConfigFlowResult> SubmitAsync(
		string stepId,
		IReadOnlyDictionary<string, object?> input,
		IConfigFlowContext context,
		CancellationToken cancellationToken)
	{
		var port = ActionParameters.ReadNumber(input, PluginSettings.Keys.Port, 0, 65535, 0);
		if (!PluginSettings.IsValidPort(port))
		{
			var message = Strings.ConfigFlow.Errors.InvalidPort();
			return Task.FromResult(ConfigFlowResult.Error(
				BuildSettingsStep(current),
				message,
				new Dictionary<string, LocalizedText> { [PluginSettings.Keys.Port] = message }));
		}

		var settings = current with { Port = port };
		return Task.FromResult(ConfigFlowResult.Complete(
			PluginSettings.Keys.EntryTitle,
			settings.ToStrings().ToDictionary(pair => pair.Key, pair => ConfigFlowValue.Plain(pair.Value))));
	}

	private static ConfigFlowStep BuildSettingsStep(PluginSettings settings) => new()
	{
		StepId = SettingsStepId,
		Title = Strings.ConfigFlow.StepTitle(),
		Description = Strings.ConfigFlow.StepDescription(),
		Fields =
		[
			ActionParameter.Number(
				PluginSettings.Keys.Port,
				label: Strings.ConfigFlow.Port.Label(),
				description: Strings.ConfigFlow.Port.Description(),
				min: 1024,
				max: 65535,
				step: 1,
				defaultValue: settings.Port),
		],
	};
}
