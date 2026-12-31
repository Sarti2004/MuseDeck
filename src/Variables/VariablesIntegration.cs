using MacroDeck.Localization;
using MacroDeck.Plugin.Hosting.Integrations.HostApis;
using MacroDeck.Sdk;
using MacroDeck.Sdk.Actions;
using MacroDeck.Sdk.Variables;
using MuseDeck.Services;
using Serilog;

namespace MuseDeck.Variables;

internal sealed class VariablesIntegration(ScorePosition position, ILogger logger) : IPluginIntegration, IVariableProvider
{
	private static readonly TimeSpan FallbackRefresh = TimeSpan.FromSeconds(5);

	private static readonly IReadOnlyList<ScoreVariable> ScoreVariables =
	[
		new("staff", VariableType.Text, Strings.Variables.Staff.Name(), Strings.Variables.Staff.Description(), p => Range(p.Staff, p.LastStaff)),
		new("measure", VariableType.Text, Strings.Variables.Measure.Name(), Strings.Variables.Measure.Description(), p => Range(p.Measure, p.LastMeasure)),
		new("beat", VariableType.Numeric, Strings.Variables.Beat.Name(), Strings.Variables.Beat.Description(), p => Round(p.Beat)),
		new("voice", VariableType.Numeric, Strings.Variables.Voice.Name(), Strings.Variables.Voice.Description(), p => p.Voice),
		new("tempo", VariableType.Numeric, Strings.Variables.Tempo.Name(), Strings.Variables.Tempo.Description(), p => Round(p.Tempo)),
		new("part-name", VariableType.Text, Strings.Variables.PartName.Name(), Strings.Variables.PartName.Description(), p => p.Part),
		new("selected-duration", VariableType.Text, Strings.Variables.SelectedDuration.Name(), Strings.Variables.SelectedDuration.Description(), p => DurationName.Of(p.SelectedDuration)),
		new("selected-dots", VariableType.Numeric, Strings.Variables.SelectedDots.Name(), Strings.Variables.SelectedDots.Description(), p => DurationName.Dots(p.SelectedDuration)),
	];

	private readonly ILogger _logger = logger.ForContext<VariablesIntegration>();
	private volatile IIntegrationContext? _context;

	public IReadOnlyList<IActionDefinition> Actions { get; } = [];

	public IReadOnlyList<VariableDefinition> Variables { get; } = [.. ScoreVariables.Select(variable => variable.Definition)];

	public Task InitializeAsync(IIntegrationContext context)
	{
		_context = context;
		position.Changed += OnPositionChanged;
		position.Start();
		return Task.CompletedTask;
	}

	public Task ShutdownAsync()
	{
		position.Changed -= OnPositionChanged;
		position.Stop();
		_context = null;
		return Task.CompletedTask;
	}

	public ValueTask<VariableReading> ReadAsync(string localId, CancellationToken cancellationToken = default) =>
		ValueTask.FromResult(Read(position.Current, localId));

	internal static VariableReading Read(BridgePosition? position, string localId) =>
		position is not null && ScoreVariables.FirstOrDefault(variable => variable.Id == localId)?.Value(position) is { } value
			? VariableReading.Of(value)
			: VariableReading.Unavailable;

	internal static IReadOnlyList<string> ChangedIds(BridgePosition? previous, BridgePosition? current) =>
		[.. ScoreVariables.Select(variable => variable.Id).Where(id => Read(previous, id) != Read(current, id))];

	private static string? Range(int? first, int? last) =>
		first is null ? null
		: last is null || last == first ? $"{first}"
		: $"{first}–{last}";

	private static double? Round(double? value) => value is { } number ? Math.Round(number, 2) : null;

	private void OnPositionChanged(BridgePosition? previous, BridgePosition? current)
	{
		if (_context is { } context && ChangedIds(previous, current) is { Count: > 0 } changed)
		{
			_ = RefreshAsync(context, changed);
		}
	}

	private async Task RefreshAsync(IIntegrationContext context, IReadOnlyList<string> ids)
	{
		try
		{
			await context.Variables.RequestDefinitionRefreshAsync(ids).ConfigureAwait(false);
		}
		catch (Exception ex)
		{
			_logger.Debug(ex, "Refreshing the score variables failed.");
		}
	}

	private sealed record ScoreVariable(
		string Id,
		VariableType Type,
		LocalizedText Name,
		LocalizedText Description,
		Func<BridgePosition, object?> Value)
	{
		public VariableDefinition Definition =>
			VariableDefinition.Eager($"musescore_{Id.Replace('-', '_')}", Type, refreshInterval: FallbackRefresh) with
			{
				Id = Id,
				DisplayName = Name,
				Description = Description,
			};
	}
}
