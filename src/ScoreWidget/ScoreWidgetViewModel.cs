using System.Globalization;
using MacroDeck.Ui.Model.Resources;
using MacroDeck.Ui.Runtime;
using MuseDeck.Services;

namespace MuseDeck.ScoreWidget;

internal sealed class ScoreWidgetViewModel : IDisposable
{
	private static readonly Func<CancellationToken, Task> NoOp = _ => Task.CompletedTask;

	private static readonly TimeSpan OpeningTimeout = TimeSpan.FromSeconds(90);

	private CancellationTokenSource? _openingTimeout;

	public UiState<bool> IsConnected { get; } = new(false);

	public UiState<BridgeStatus> Status { get; } = new(BridgeStatus.MuseScoreClosed);

	public UiState<bool> HasScore { get; } = new(false);

	public UiState<string> Title { get; } = new(string.Empty);

	public UiState<string> Composer { get; } = new(string.Empty);

	public UiState<string> Duration { get; } = new(string.Empty);

	public UiState<string> Pages { get; } = new(string.Empty);

	public UiState<string> Measures { get; } = new(string.Empty);

	public UiState<UiResource?> Preview { get; } = new(null);

	public UiState<string> RecentFile { get; } = new(string.Empty);

	public UiState<bool> IsOpening { get; } = new(false);

	public Func<CancellationToken, Task> Play { get; init; } = NoOp;

	public Func<CancellationToken, Task> Stop { get; init; } = NoOp;

	public Func<CancellationToken, Task> NoteInput { get; init; } = NoOp;

	public Func<CancellationToken, Task> ShowPalettes { get; init; } = NoOp;

	public Func<bool> OpenRecent { get; init; } = () => false;

	public Task OpenScoreAsync(CancellationToken cancellationToken)
	{
		if (IsOpening.Value)
		{
			return Task.CompletedTask;
		}

		IsOpening.Value = true;
		var timeout = new CancellationTokenSource(OpeningTimeout);
		timeout.Token.Register(() => IsOpening.Value = false);
		Interlocked.Exchange(ref _openingTimeout, timeout)?.Dispose();

		if (!OpenRecent())
		{
			StopOpening();
		}

		return Task.CompletedTask;
	}

	public void Dispose() => StopOpening();

	public void Update(MuseScoreState state, UiResource? preview, string recentFile)
	{
		var score = state.Score;
		if (score is not null)
		{
			StopOpening();
		}

		IsConnected.Value = state.IsConnected;
		Status.Value = state.Status;
		HasScore.Value = score is not null;
		Title.Value = FirstNonEmpty(score?.Title, score?.Name);
		Composer.Value = score?.Composer?.Trim() ?? string.Empty;
		Duration.Value = score is null ? string.Empty : FormatDuration(score.Duration);
		Pages.Value = score is { Pages: > 0 } ? $"{score.Pages} pp" : string.Empty;
		Measures.Value = score is { Measures: > 0 } ? $"{score.Measures} bars" : string.Empty;
		Preview.Value = score is null ? null : preview;
		RecentFile.Value = recentFile;
	}

	internal static string FormatDuration(double seconds)
	{
		if (!double.IsFinite(seconds) || seconds <= 0)
		{
			return string.Empty;
		}

		var total = (int)Math.Round(seconds);
		return string.Create(CultureInfo.InvariantCulture, $"{total / 60}′ {total % 60:00}″");
	}

	public static ScoreWidgetViewModel Sample()
	{
		var model = new ScoreWidgetViewModel();
		model.IsConnected.Value = true;
		model.HasScore.Value = true;
		model.Title.Value = "Liebesträume";
		model.Composer.Value = "Franz Liszt";
		model.Duration.Value = "4′ 20″";
		model.Pages.Value = "6 pp";
		model.Measures.Value = "84 bars";
		return model;
	}

	public static ScoreWidgetViewModel SampleNoScore()
	{
		var model = new ScoreWidgetViewModel();
		model.IsConnected.Value = true;
		model.Status.Value = BridgeStatus.Connected;
		model.RecentFile.Value = "Liebesträume";
		return model;
	}

	public static ScoreWidgetViewModel SampleBridgeNotStarted()
	{
		var model = new ScoreWidgetViewModel();
		model.Status.Value = BridgeStatus.NotStarted;
		model.RecentFile.Value = "Liebesträume";
		return model;
	}

	private static string FirstNonEmpty(params string?[] values) =>
		values.Select(value => value?.Trim()).FirstOrDefault(value => !string.IsNullOrEmpty(value)) ?? string.Empty;

	private void StopOpening()
	{
		if (Interlocked.Exchange(ref _openingTimeout, null) is { } timeout)
		{
			timeout.Cancel();
			timeout.Dispose();
		}

		IsOpening.Value = false;
	}
}
