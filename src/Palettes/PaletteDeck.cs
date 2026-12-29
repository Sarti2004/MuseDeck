using MacroDeck.Sdk.Profiles;
using MuseDeck.Services;
using Serilog;

namespace MuseDeck.Palettes;

internal sealed record PaletteDeckLabels(
	PalettesProfileLabels Profile,
	string NotConnected,
	string Unavailable,
	string NothingSelected,
	string Failed);


internal sealed class PaletteDeck : IDisposable
{
	private const string ShortPress = "onShortPress";
	private const string LongPress = "onLongPress";

	private readonly BridgeServer _bridge;
	private readonly PaletteIcons _icons;
	private readonly Func<PaletteDeckLabels> _labels;
	private readonly ILogger _logger;
	private readonly Lock _sync = new();
	private readonly CancellationTokenSource _disposing = new();

	private PalettesProfile _profile;
	private string _content = string.Empty;
	private string _page = PalettesProfile.RootPageId;
	private (string Widget, string Text)? _hint;
	private int _hintNumber;
	private int _refreshRequests;
	private string? _reportedError;

	public PaletteDeck(BridgeServer bridge, PaletteIcons icons, Func<PaletteDeckLabels> labels, ILogger logger)
	{
		_bridge = bridge;
		_icons = icons;
		_labels = labels;
		_logger = logger.ForContext<PaletteDeck>();
		_profile = PalettesProfile.Message(labels().NotConnected, labels().Profile);
		_bridge.BridgesChanged += Refresh;
		_bridge.PalettesChanged += Refresh;
	}

	public event Action? Changed;

	internal TimeSpan HintDuration { get; init; } = TimeSpan.FromSeconds(2);


	internal TimeSpan IconWait { get; init; } = TimeSpan.FromMilliseconds(400);

	public IReadOnlyList<VirtualProfileDescriptor> Profiles
	{
		get
		{
			lock (_sync)
			{
				return [_profile.Describe(_page, _icons.Find, _hint)];
			}
		}
	}

	public IReadOnlyList<string> PaletteNames
	{
		get
		{
			lock (_sync)
			{
				return _profile.PaletteNames;
			}
		}
	}

	private string OpenPage
	{
		get
		{
			lock (_sync)
			{
				return _page;
			}
		}
	}

	public void Dispose()
	{
		_bridge.BridgesChanged -= Refresh;
		_bridge.PalettesChanged -= Refresh;
		_disposing.Cancel();
	}

	public async Task<bool> PressAsync(string widgetId, WidgetInteraction interaction)
	{
		if (interaction.TriggerType is not (ShortPress or LongPress))
		{
			return false;
		}

		PaletteTap? tap;
		lock (_sync)
		{
			tap = _profile.Tap(_page, widgetId);
		}

		if (tap?.Open is { } page)
		{
			await PrepareAsync(page).ConfigureAwait(false);
			Show(page);
		}
		else if (tap?.Apply is { } item)
		{
			await ApplyAsync(widgetId, item).ConfigureAwait(false);
		}

		return tap?.Exit ?? false;
	}

	public string? FindPage(string paletteName)
	{
		lock (_sync)
		{
			return _profile.FindPage(paletteName);
		}
	}

	public Task PrepareAsync(string page) => Task.WhenAny(LoadIconsAsync(page), Task.Delay(IconWait));

	public void Reset() => Show(PalettesProfile.RootPageId);

	public void Refresh()
	{
		if (Interlocked.Increment(ref _refreshRequests) == 1)
		{
			_ = RefreshAsync();
		}
	}

	private async Task LoadIconsAsync(string page)
	{
		string[] keys;
		lock (_sync)
		{
			keys = [.. _profile.IconKeys(page)];
		}

		try
		{
			if (await _icons.LoadAsync(keys, _disposing.Token).ConfigureAwait(false))
			{
				Changed?.Invoke();
			}
		}
		catch (OperationCanceledException)
		{
		}
	}

	public void Show(string page)
	{
		lock (_sync)
		{
			_page = _profile.PageName(page) is null ? PalettesProfile.RootPageId : page;
			_hint = null;
		}

		Changed?.Invoke();
	}

	private async Task ApplyAsync(string widgetId, PaletteItem item)
	{
		string? problem;
		try
		{
			var response = await _bridge.ApplyPaletteItemAsync(item, _disposing.Token).ConfigureAwait(false);
			problem = response switch
			{
				{ Ok: true } => null,
				{ Error: BridgeResponse.NothingSelected } => _labels().NothingSelected,
				_ => _labels().Failed,
			};

			if (response.Error == BridgeResponse.PalettesChanged)
			{
				Refresh();
			}
			else if (!response.Ok && response.Error != BridgeResponse.NothingSelected)
			{
				_logger.Warning("Palette item {Item} was not applied: {Error}", item.Name, response.Error);
			}
		}
		catch (BridgeUnavailableException)
		{
			problem = _labels().NotConnected;
		}
		catch (OperationCanceledException)
		{
			return;
		}

		if (problem is not null)
		{
			ShowHint(widgetId, problem);
		}
	}

	private void ShowHint(string widgetId, string text)
	{
		int number;
		lock (_sync)
		{
			_hint = (widgetId, text);
			number = ++_hintNumber;
		}

		Changed?.Invoke();
		_ = Task.Delay(HintDuration, _disposing.Token).ContinueWith(
			_ =>
			{
				lock (_sync)
				{
					if (number != _hintNumber || _hint is null)
					{
						return;
					}

					_hint = null;
				}

				Changed?.Invoke();
			},
			CancellationToken.None,
			TaskContinuationOptions.OnlyOnRanToCompletion,
			TaskScheduler.Default);
	}


	private async Task RefreshAsync()
	{
		int handled;
		do
		{
			handled = Volatile.Read(ref _refreshRequests);
			try
			{
				await ReadPalettesAsync().ConfigureAwait(false);
			}
			catch (OperationCanceledException)
			{
				return;
			}
			catch (Exception ex)
			{
				_logger.Warning(ex, "Reading MuseScore's palettes failed.");
			}
		}
		while (Interlocked.Add(ref _refreshRequests, -handled) > 0);
	}

	private async Task ReadPalettesAsync()
	{
		var labels = _labels();
		BridgeResponse response;
		try
		{
			response = await _bridge.GetPalettesAsync(_disposing.Token).ConfigureAwait(false);
		}
		catch (BridgeUnavailableException)
		{
			if (!_bridge.IsConnected)
			{
				Update(labels.NotConnected, () => PalettesProfile.Message(labels.NotConnected, labels.Profile));
			}

			return;
		}

		if (response is { Ok: true, Palettes: { Count: > 0 } palettes })
		{
			_reportedError = null;
			Update(ContentOf(palettes), () => PalettesProfile.Build(palettes, labels.Profile));
			await LoadIconsAsync(OpenPage).ConfigureAwait(false);
			return;
		}

		var error = response.Error ?? "MuseScore has no palettes";
		if (_reportedError != error)
		{
			_reportedError = error;
			_logger.Warning("MuseScore's palettes can't be shown: {Error}", error);
		}

		Update(labels.Unavailable, () => PalettesProfile.Message(labels.Unavailable, labels.Profile));
	}

	private void Update(string content, Func<PalettesProfile> build)
	{
		lock (_sync)
		{
			if (content == _content)
			{
				return;
			}

			var pageName = _profile.PageName(_page);
			_content = content;
			_profile = build();
			_hint = null;


			if (_profile.PageName(_page) is not { } name || name != pageName)
			{
				_page = PalettesProfile.RootPageId;
			}
		}

		Changed?.Invoke();
	}

	private static string ContentOf(IReadOnlyList<BridgePalette> palettes) =>
		string.Join('\n', palettes.Select(palette => $"{palette.Name}\t{string.Join('\t', palette.Items)}\t{string.Join('\t', palette.Keys ?? [])}"));
}
