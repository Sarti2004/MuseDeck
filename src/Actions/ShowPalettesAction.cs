using MacroDeck.Localization;
using MacroDeck.Sdk;
using MacroDeck.Sdk.Actions;
using MuseDeck.Palettes;

namespace MuseDeck.Actions;

internal sealed class ShowPalettesAction(PaletteDeck palettes, DeckSwitcher switcher) : IActionDefinition, IDynamicOptionsActionDefinition
{
	internal const string PaletteParameter = "palette";

	public string Id => "show-palettes";

	public LocalizedText Name => Strings.Actions.ShowPalettes.Name();

	public LocalizedText Description => Strings.Actions.ShowPalettes.Description();

	public MacroDeckPlatform Platforms => MacroDeckPlatform.Windows | MacroDeckPlatform.MacOs | MacroDeckPlatform.Linux;

	public IReadOnlyList<ActionParameter> Parameters { get; } =
	[
		ActionParameter.Autocomplete(
			PaletteParameter,
			label: Strings.Actions.ShowPalettes.Palette.Label(),
			description: Strings.Actions.ShowPalettes.Palette.Description(),
			placeholder: Strings.Actions.ShowPalettes.Palette.Placeholder()),
	];

	public Task<DynamicOptionsResult> GetDynamicOptionsAsync(DynamicOptionsContext context, CancellationToken cancellationToken)
	{
		if (context.ParameterName != PaletteParameter)
		{
			return Task.FromResult(new DynamicOptionsResult { Options = [] });
		}

		var entered = context.Filter?.Trim() ?? string.Empty;
		return Task.FromResult(new DynamicOptionsResult
		{
			Options =
			[
				.. palettes.PaletteNames
					.Where(name => name.Contains(entered, StringComparison.OrdinalIgnoreCase))
					.Distinct()
					.Select(name => new ActionParameterOption { Value = name, Label = LocalizedText.FromLiteral(name) }),
			],
			AllowsCustomValue = true,
		});
	}

	public IActionExecutor CreateExecutor() => new Executor(palettes, switcher);

	private sealed class Executor(PaletteDeck palettes, DeckSwitcher switcher) : IActionExecutor
	{
		public async Task<ActionResult> ExecuteAsync(ActionExecutionContext context)
		{
			var name = (context.Parameters.TryGetValue(PaletteParameter, out var value) ? value?.ToString()?.Trim() : null) ?? string.Empty;
			var page = PalettesProfile.RootPageId;

			if (name.Length > 0 && palettes.PaletteNames.Count > 0)
			{
				if (palettes.FindPage(name) is not { } found)
				{
					return ActionResult.Failed(ActionErrorCodes.Unavailable, Strings.Actions.ShowPalettes.NotFound(name));
				}

				page = found;
				await palettes.PrepareAsync(page).ConfigureAwait(false);
			}

			return await switcher.OpenAsync(context.OriginClientId, page).ConfigureAwait(false)
				? ActionResult.Success()
				: ActionResult.Failed(ActionErrorCodes.Unavailable, Strings.Actions.ShowPalettes.Unavailable());
		}
	}
}
