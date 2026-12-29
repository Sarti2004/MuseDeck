using MacroDeck.Localization;
using MacroDeck.Plugin.Hosting.Integrations.HostApis;
using MacroDeck.Sdk;
using MacroDeck.Sdk.Actions;
using MuseDeck.Services;
using Serilog;

namespace MuseDeck.Actions;

internal sealed class RunPluginAction(BridgeServer bridge, MuseScorePlugins plugins, Func<IIntegrationContext?> integrationContext, ILogger logger) :
	IActionDefinition,
	IDynamicOptionsActionDefinition
{
	internal const string PluginParameter = "plugin";

	public string Id => "run-plugin";

	public LocalizedText Name => Strings.Actions.RunPlugin.Name();

	public LocalizedText Description => Strings.Actions.RunPlugin.Description();

	public IReadOnlyList<ActionParameter> Parameters { get; } =
	[
		ActionParameter.Autocomplete(
			PluginParameter,
			label: Strings.Actions.RunPlugin.Plugin.Label(),
			description: Strings.Actions.RunPlugin.Plugin.Description(),
			placeholder: Strings.Actions.RunPlugin.Plugin.Placeholder(),
			required: true),
	];

	public MacroDeckPlatform Platforms => MacroDeckPlatform.Windows | MacroDeckPlatform.MacOs | MacroDeckPlatform.Linux;

	public Task<DynamicOptionsResult> GetDynamicOptionsAsync(DynamicOptionsContext context, CancellationToken cancellationToken)
	{
		if (context.ParameterName != PluginParameter)
		{
			return Task.FromResult(new DynamicOptionsResult { Options = [] });
		}

		var entered = context.Filter?.Trim() ?? string.Empty;
		return Task.FromResult(new DynamicOptionsResult
		{
			Options =
			[
				.. plugins.ReadEnabled()
					.Where(plugin => plugin.Name.Contains(entered, StringComparison.OrdinalIgnoreCase))
					.Select(plugin => new ActionParameterOption { Value = plugin.Name, Label = LocalizedText.FromLiteral(plugin.Name) }),
			],
			AllowsCustomValue = true,
		});
	}

	public IActionExecutor CreateExecutor() => new Executor(bridge, plugins, integrationContext, logger);

	private sealed class Executor(BridgeServer bridge, MuseScorePlugins plugins, Func<IIntegrationContext?> integrationContext, ILogger logger) : IActionExecutor
	{
		public async Task<ActionResult> ExecuteAsync(ActionExecutionContext context)
		{
			var entered = context.Parameters.TryGetValue(PluginParameter, out var value) ? value?.ToString() : null;
			if (string.IsNullOrWhiteSpace(entered))
			{
				return ActionResult.Failed(
					ActionErrorCodes.InvalidParameter,
					MacroDeckStrings.Validation.Required(Strings.Actions.RunPlugin.Plugin.Label()));
			}

			var name = (await VariableText.ResolveAsync(entered, integrationContext(), logger).ConfigureAwait(false)).Trim();
			if (plugins.Find(name) is not { } plugin)
			{
				return ActionResult.Failed(ActionErrorCodes.Unavailable, Strings.Actions.RunPlugin.NotFound(name));
			}

			BridgeResponse response;
			try
			{
				response = await bridge.RunPluginAsync(plugin.Action, context.CancellationToken).ConfigureAwait(false);
			}
			catch (BridgeUnavailableException)
			{
				return ActionResult.Failed(ActionErrorCodes.Unavailable, Strings.Actions.BridgeUnavailable());
			}

			return response.Ok
				? ActionResult.Success()
				: ActionResult.Failed(ActionErrorCodes.Unavailable, LocalizedText.FromLiteral(response.Error ?? name));
		}
	}
}
