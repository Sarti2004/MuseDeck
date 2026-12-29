using Serilog;

namespace MuseDeck.Services;

internal enum BridgeStatus
{
	Connected,
	MuseScoreClosed,

	Starting,

	NotStarted,
}

internal sealed class MuseScoreState(BridgeServer bridge, ILogger logger) : IDisposable
{
	private static readonly TimeSpan PollInterval = TimeSpan.FromSeconds(1);

	// Covers the launcher's focus delay and a retry or two.
	internal static readonly TimeSpan StartTimeout = TimeSpan.FromSeconds(12);

	private readonly ILogger _logger = logger.ForContext<MuseScoreState>();
	private readonly Lock _lock = new();
	private int _subscribers;
	private CancellationTokenSource? _polling;
	private DateTime? _waitingSince;

	public event Action? Changed;

	public BridgeStatus Status { get; private set; } = BridgeStatus.MuseScoreClosed;

	public bool IsConnected => Status == BridgeStatus.Connected;

	public BridgeScore? Score { get; private set; }

	public IDisposable Subscribe()
	{
		lock (_lock)
		{
			if (_subscribers++ == 0)
			{
				_polling = new CancellationTokenSource();
				_ = PollAsync(_polling.Token);
			}
		}

		return new Subscription(this);
	}

	public void Dispose() => StopPolling();

	private void Unsubscribe()
	{
		lock (_lock)
		{
			if (--_subscribers == 0)
			{
				StopPolling();
			}
		}
	}

	private void StopPolling()
	{
		if (Interlocked.Exchange(ref _polling, null) is { } polling)
		{
			polling.Cancel();
			polling.Dispose();
		}
	}

	private async Task PollAsync(CancellationToken cancellationToken)
	{
		while (!cancellationToken.IsCancellationRequested)
		{

			try
			{
				var response = await bridge.GetStateAsync(cancellationToken).ConfigureAwait(false);
				_waitingSince = null;
				Update(BridgeStatus.Connected, response.Score);
			}
			catch (BridgeUnavailableException)
			{
				var running = MuseScorePaths.IsMuseScoreRunning();
				_waitingSince = running ? _waitingSince ?? DateTime.UtcNow : null;
				Update(StatusWithoutBridge(running, DateTime.UtcNow - _waitingSince ?? TimeSpan.Zero), null);
			}
			catch (OperationCanceledException)
			{
				return;
			}
			catch (Exception ex)
			{
				_logger.Warning(ex, "Reading the MuseScore state failed.");
			}

			try
			{
				await Task.Delay(PollInterval, cancellationToken).ConfigureAwait(false);
			}
			catch (OperationCanceledException)
			{
				return;
			}
		}
	}

	internal static BridgeStatus StatusWithoutBridge(bool museScoreRunning, TimeSpan waiting) =>
		!museScoreRunning ? BridgeStatus.MuseScoreClosed
		: waiting < StartTimeout ? BridgeStatus.Starting
		: BridgeStatus.NotStarted;

	private void Update(BridgeStatus status, BridgeScore? score)
	{
		if (Status == status && Score == score)
		{
			return;
		}

		Status = status;
		Score = score;
		Changed?.Invoke();
	}

	private sealed class Subscription(MuseScoreState state) : IDisposable
	{
		private int _disposed;

		public void Dispose()
		{
			if (Interlocked.Exchange(ref _disposed, 1) == 0)
			{
				state.Unsubscribe();
			}
		}
	}
}
