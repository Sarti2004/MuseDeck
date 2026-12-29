using System.Text.Json;
using MacroDeck.Plugin.Hosting.Integrations.HostApis;
using MacroDeck.Sdk;
using MacroDeck.Sdk.Actions;
using MacroDeck.Sdk.Ui;
using MacroDeck.Sdk.Widgets;
using MacroDeck.Ui.Model.Resources;
using MacroDeck.Ui.Model.Surfaces;
using MacroDeck.Ui.Runtime;
using MuseDeck.Actions;
using MuseDeck.Palettes;
using MuseDeck.Services;
using Serilog;

namespace MuseDeck.ScoreWidget;

internal sealed class ScoreWidgetIntegration(BridgeServer bridge, MuseScoreState state, DeckSwitcher switcher, ILogger logger) :
	IPluginIntegration,
	IWidgetTypeProvider,
	IUiProvider
{
	public const string WidgetTypeId = "score-info";

	private const string PreviewResourceName = "score-preview";
	private const string PreviewMediaType = "image/png";

	private readonly ILogger _logger = logger.ForContext<ScoreWidgetIntegration>();
	private readonly Lock _previewLock = new();
	private string? _qualifiedWidgetTypeId;
	private IUiResourceRegistry? _resources;
	private (string Path, DateTime WriteTime)? _previewSource;
	private UiResource? _preview;
	private string _recentFile = string.Empty;

	private event Action? DisplayChanged;

	private static WidgetTypeDescriptor Descriptor { get; } = new(
		WidgetTypeId,
		Strings.WidgetTypes.ScoreInfo.Name(),
		Strings.WidgetTypes.ScoreInfo.Description());

	public IReadOnlyList<IActionDefinition> Actions { get; } = [];

	public IReadOnlyList<UiSurfaceDeclaration> Surfaces { get; } =
	[
		new UiSurfaceDeclaration { Kind = UiSurfaceKinds.Widget, SessionMode = UiSessionModes.Shared },
		new UiSurfaceDeclaration { Kind = UiSurfaceKinds.Preview, SessionMode = UiSessionModes.Shared },
	];

	public IReadOnlyList<WidgetTypeDescriptor> GetWidgetTypes() => [Descriptor];

	public Task InitializeAsync(IIntegrationContext context)
	{
		_resources = context.UiResources;
		state.Changed += OnStateChanged;
		return Task.CompletedTask;
	}

	public async Task InitializeAsync(IWidgetTypeProviderContext context, CancellationToken cancellationToken = default)
	{
		var registration = await context.RegisterWidgetTypeAsync(Descriptor, cancellationToken).ConfigureAwait(false);
		_qualifiedWidgetTypeId = registration.WidgetTypeId;
	}

	public Task ShutdownAsync()
	{
		state.Changed -= OnStateChanged;
		return Task.CompletedTask;
	}

	public Task<IUiSession?> CreateSessionAsync(UiSessionRequest request, CancellationToken cancellationToken)
	{
		var surface = request.Surface;
		if (surface.Kind != UiSurfaceKinds.Widget && surface.Kind != UiSurfaceKinds.Preview)
		{
			return Task.FromResult<IUiSession?>(null);
		}

		var widgetType = ReadString(surface, UiWidgetSurfaceAttributes.WidgetType);
		if (widgetType is not null && widgetType != WidgetTypeId && widgetType != _qualifiedWidgetTypeId)
		{
			return Task.FromResult<IUiSession?>(null);
		}

		if (ReadBool(surface, UiWidgetSurfaceAttributes.Sample))
		{
			return Task.FromResult<IUiSession?>(new UiViewSession(new UiView(surface, ScoreWidgetView.Build(ScoreWidgetViewModel.Sample()))));
		}

		var model = new ScoreWidgetViewModel
		{
			Play = ct => RunAsync("play", ct),
			Stop = ct => RunAsync("stop", ct),
			NoteInput = ct => RunAsync("note-input", ct),
			ShowPalettes = ShowPalettesAsync,
			OpenRecent = () => OpenRecentFileAction.Open(1).Status != ActionResultStatus.Failed,
		};
		void OnDisplayChanged() => model.Update(state, _preview, _recentFile);
		DisplayChanged += OnDisplayChanged;
		var subscription = state.Subscribe();
		OnStateChanged();

		var view = new UiView(surface, ScoreWidgetView.Build(model));
		return Task.FromResult<IUiSession?>(new UiViewSession(
			view,
			onDispose: () =>
			{
				DisplayChanged -= OnDisplayChanged;
				subscription.Dispose();
				model.Dispose();
			}));
	}

	private async Task RunAsync(string action, CancellationToken cancellationToken)
	{
		try
		{
			await bridge.RunActionAsync(action, cancellationToken).ConfigureAwait(false);
		}
		catch (BridgeUnavailableException)
		{
		}
	}

	private Task ShowPalettesAsync(CancellationToken cancellationToken)
	{
		var origin = UiViewSession.CurrentOrigin;
		return Task.Run(
			async () =>
			{
				if (!await switcher.OpenAsync(origin?.ClientId).ConfigureAwait(false) && origin is not null)
				{
					await origin.ReportFailureAsync(Strings.Actions.ShowPalettes.Unavailable(), cancellationToken).ConfigureAwait(false);
				}
			},
			cancellationToken);
	}

	private void OnStateChanged()
	{
		var recentFiles = RecentFiles.Read();
		_recentFile = recentFiles.Count > 0 ? Path.GetFileNameWithoutExtension(recentFiles[0]) : string.Empty;

		var path = ScoreThumbnail.FindScoreFile(state.Score?.Name, recentFiles);
		(string, DateTime)? source = path is null ? null : (path, File.GetLastWriteTimeUtc(path));
		lock (_previewLock)
		{
			if (source == _previewSource)
			{
				DisplayChanged?.Invoke();
				return;
			}

			_previewSource = source;
		}

		_ = RegisterPreviewAsync(source);
	}

	private async Task RegisterPreviewAsync((string Path, DateTime WriteTime)? source)
	{
		UiResource? preview = null;
		if (source is { } file && _resources is not null && ScoreThumbnail.Read(file.Path) is { } png)
		{
			try
			{
				preview = await _resources.RegisterAsync(PreviewResourceName, png, PreviewMediaType, CancellationToken.None).ConfigureAwait(false);
			}
			catch (Exception ex)
			{
				_logger.Warning(ex, "Failed to register the score preview; showing the placeholder.");
			}
		}

		lock (_previewLock)
		{
			if (source != _previewSource)
			{
				return;
			}

			_preview = preview;
		}

		DisplayChanged?.Invoke();
	}

	private static string? ReadString(UiSurface surface, string attribute) =>
		surface.Attributes.TryGetValue(attribute, out var value) && value.ValueKind == JsonValueKind.String
			? value.GetString()
			: null;

	private static bool ReadBool(UiSurface surface, string attribute) =>
		surface.Attributes.TryGetValue(attribute, out var value) && value.ValueKind == JsonValueKind.True;
}
