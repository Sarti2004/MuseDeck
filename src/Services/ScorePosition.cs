using Serilog;

namespace MuseDeck.Services;

internal sealed class ScorePosition(BridgeServer bridge, ILogger logger) : IDisposable
{
	private static readonly TimeSpan ActiveInterval = TimeSpan.FromMilliseconds(500);
	private static readonly TimeSpan IdleInterval = TimeSpan.FromSeconds(1);

	private readonly ILogger _logger = logger.ForContext<ScorePosition>();
	private CancellationTokenSource? _polling;
	private volatile BridgePosition? _current;
	private bool _warned;

	public event Action<BridgePosition?, BridgePosition?>? Changed;

	public BridgePosition? Current => _current;

	public void Start()
	{
		var polling = new CancellationTokenSource();
		if (Interlocked.CompareExchange(ref _polling, polling, null) is not null)
		{
			polling.Dispose();
			return;
		}

		_ = PollAsync(polling.Token);
	}

	public void Stop()
	{
		if (Interlocked.Exchange(ref _polling, null) is { } polling)
		{
			polling.Cancel();
			polling.Dispose();
		}
	}

	public void Dispose() => Stop();

	private async Task PollAsync(CancellationToken cancellationToken)
	{
		try
		{
			while (true)
			{
				try
				{
					Update(bridge.IsConnected ? await ReadAsync(cancellationToken).ConfigureAwait(false) : null);
				}
				catch (Exception ex) when (ex is not OperationCanceledException)
				{
					_logger.Warning(ex, "Reading the position in the score failed.");
				}

				await Task.Delay(bridge.HasActiveBridge ? ActiveInterval : IdleInterval, cancellationToken).ConfigureAwait(false);
			}
		}
		catch (OperationCanceledException)
		{
		}
	}

	private async Task<BridgePosition?> ReadAsync(CancellationToken cancellationToken)
	{
		BridgeResponse response;
		try
		{
			response = await bridge.GetPositionAsync(cancellationToken).ConfigureAwait(false);
		}
		catch (BridgeUnavailableException)
		{
			return null;
		}

		if (!response.Ok && !_warned)
		{
			_warned = true;
			_logger.Warning("No position in the score: {Error}. Restart MuseScore, it might help.", response.Error);
		}

		return response.Position;
	}

	private void Update(BridgePosition? position)
	{
		var previous = _current;
		if (previous == position)
		{
			return;
		}

		_current = position;
		Changed?.Invoke(previous, position);
	}
}
