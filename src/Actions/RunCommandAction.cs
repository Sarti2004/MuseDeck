using MacroDeck.Localization;
using MacroDeck.Plugin.Hosting.Integrations.HostApis;
using MacroDeck.Sdk;
using MacroDeck.Sdk.Actions;
using MuseDeck.Services;
using Serilog;

namespace MuseDeck.Actions;

internal sealed class RunCommandAction(BridgeServer bridge, ShortcutCatalog shortcuts, Func<IIntegrationContext?> integrationContext, ILogger logger) :
	IActionDefinition,
	IDynamicOptionsActionDefinition
{
	private const string CommandParameter = "command";

	public string Id => "run-command";

	public LocalizedText Name => Strings.Actions.RunCommand.Name();

	public LocalizedText Description => Strings.Actions.RunCommand.Description();

	public IReadOnlyList<ActionParameter> Parameters { get; } =
	[
		ActionParameter.Autocomplete(
			CommandParameter,
			label: Strings.Actions.RunCommand.Command.Label(),
			description: Strings.Actions.RunCommand.Command.Description(),
			placeholder: Strings.Actions.RunCommand.Command.Placeholder(),
			required: true),
	];

	public MacroDeckPlatform Platforms => MacroDeckPlatform.Windows | MacroDeckPlatform.MacOs | MacroDeckPlatform.Linux;

	public Task<DynamicOptionsResult> GetDynamicOptionsAsync(DynamicOptionsContext context, CancellationToken cancellationToken)
	{
		if (context.ParameterName != CommandParameter)
		{
			return Task.FromResult(new DynamicOptionsResult { Options = [] });
		}

		var entered = context.Filter?.Trim() ?? string.Empty;

		var options = shortcuts.Shortcuts
			.Where(shortcut => entered.Length == 0 || shortcut.Action.Contains(entered, StringComparison.OrdinalIgnoreCase))
			.Select(shortcut => new ActionParameterOption { Value = shortcut.Action, Label = shortcut.Action })
			.ToList();

		if (entered.Length > 0 && !options.Any(option => string.Equals(option.Value, entered, StringComparison.Ordinal)))
		{
			options.Insert(0, new ActionParameterOption { Value = entered, Label = entered });
		}

		return Task.FromResult(new DynamicOptionsResult
		{
			Options = options,
			AllowsCustomValue = true,
			CacheSeconds = 30,
		});
	}

	public IActionExecutor CreateExecutor() => new Executor(bridge, integrationContext, logger);

	private sealed class Executor(BridgeServer bridge, Func<IIntegrationContext?> integrationContext, ILogger logger) : IActionExecutor
	{
		public async Task<ActionResult> ExecuteAsync(ActionExecutionContext context)
		{
			var command = context.Parameters.TryGetValue(CommandParameter, out var value) ? value?.ToString() : null;
			if (string.IsNullOrWhiteSpace(command))
			{
				return ActionResult.Failed(
					ActionErrorCodes.InvalidParameter,
					MacroDeckStrings.Validation.Required(Strings.Actions.RunCommand.Command.Label()));
			}

			var code = (await VariableText.ResolveAsync(command, integrationContext(), logger).ConfigureAwait(false)).Trim();

			BridgeResponse response;
			try
			{
				response = await bridge.RunActionAsync(code, context.CancellationToken).ConfigureAwait(false);
			}
			catch (BridgeUnavailableException)
			{
				return ActionResult.Failed(ActionErrorCodes.Unavailable, Strings.Actions.BridgeUnavailable());
			}

			return response.Ok
				? ActionResult.Success()
				: ActionResult.Failed(ActionErrorCodes.Unavailable, LocalizedText.FromLiteral(response.Error ?? code));
		}
	}
}
