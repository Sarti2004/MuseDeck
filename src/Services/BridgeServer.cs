using System.Collections.Concurrent;
using System.Net;
using System.Net.WebSockets;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging;
using ILogger = Serilog.ILogger;

namespace MuseDeck.Services;


internal sealed class BridgeServer(ILogger logger) : IAsyncDisposable
{
	private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web)
	{
		DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
	};

	private readonly ILogger _logger = logger.ForContext<BridgeServer>();
	private readonly ConcurrentDictionary<Bridge, byte> _bridges = new();
	private readonly SemaphoreSlim _startGate = new(1, 1);
	private CancellationTokenSource? _running;
	private TaskCompletionSource<int> _listening = new(TaskCreationOptions.RunContinuationsAsynchronously);
	private int _port = -1;
	private int _nextId;

	public event Action? BridgesChanged;

	public event Action? PalettesChanged;

	internal TimeSpan ResponseTimeout { get; init; } = TimeSpan.FromSeconds(5);

	internal TimeSpan PingInterval { get; init; } = TimeSpan.FromSeconds(3);

	internal TimeSpan PingTimeout { get; init; } = TimeSpan.FromSeconds(30);

	internal TimeSpan BindRetryInterval { get; init; } = TimeSpan.FromSeconds(5);

	public bool IsConnected => ReadyCount > 0;

	internal int ReadyCount => _bridges.Keys.Count(bridge => bridge.IsReady);

	public bool HasActiveBridge => _bridges.Keys.Any(bridge => bridge.IsReady && bridge.Active);

	public Task<int> Listening => _listening.Task;

	public async Task StartAsync(int port)
	{
		await _startGate.WaitAsync().ConfigureAwait(false);
		try
		{
			if (port == _port && _running is not null)
			{
				return;
			}

			await StopCoreAsync().ConfigureAwait(false);
			_port = port;
			_running = new CancellationTokenSource();
			_ = RunAsync(port, _running.Token);
		}
		finally
		{
			_startGate.Release();
		}
	}

	public Task<BridgeResponse> RunActionAsync(string action, CancellationToken cancellationToken) =>
		SendAsync(
			new BridgeRequest(0, "cmd", action, DateTimeOffset.UtcNow.Add(ResponseTimeout).ToUnixTimeMilliseconds()),
			cancellationToken);

	public Task<BridgeResponse> RunPluginAsync(string action, CancellationToken cancellationToken) =>
		SendAsync(
			new BridgeRequest(0, "cmd", action, DateTimeOffset.UtcNow.Add(ResponseTimeout).ToUnixTimeMilliseconds()) { Deferred = true },
			cancellationToken);

	public Task<BridgeResponse> GetStateAsync(CancellationToken cancellationToken) =>
		SendAsync(new BridgeRequest(0, "state"), cancellationToken);

	public Task<BridgeResponse> GetPositionAsync(CancellationToken cancellationToken) =>
		SendAsync(new BridgeRequest(0, "position"), cancellationToken);

	public Task<BridgeResponse> GetPalettesAsync(CancellationToken cancellationToken) =>
		SendAsync(new BridgeRequest(0, "palettes"), cancellationToken);

	public Task<BridgeResponse> ApplyPaletteItemAsync(PaletteItem item, CancellationToken cancellationToken) =>
		SendAsync(
			new BridgeRequest(0, "palette-apply", ExpiresAt: DateTimeOffset.UtcNow.Add(ResponseTimeout).ToUnixTimeMilliseconds())
			{
				Palette = item.Palette,
				PaletteName = item.PaletteName,
				Item = item.Index,
				ItemName = item.Name,
			},
			cancellationToken);

	/// <exception cref="BridgeUnavailableException">No bridge is connected, or it didn't answer.</exception>
	public Task<BridgeResponse> SendAsync(BridgeRequest request, CancellationToken cancellationToken)
	{
		var target = _bridges.Keys
			.Where(bridge => bridge.IsReady)
			.OrderByDescending(bridge => bridge.Active)
			.ThenByDescending(bridge => bridge.ActivatedAt)
			.FirstOrDefault();

		return target is null
			? Task.FromException<BridgeResponse>(new BridgeUnavailableException())
			: target.RequestAsync(request with { Id = Interlocked.Increment(ref _nextId) }, ResponseTimeout, cancellationToken);
	}

	public async ValueTask DisposeAsync()
	{
		await StopCoreAsync().ConfigureAwait(false);
		_startGate.Dispose();
	}

	private async Task StopCoreAsync()
	{
		if (Interlocked.Exchange(ref _running, null) is { } running)
		{
			await running.CancelAsync().ConfigureAwait(false);
			running.Dispose();
		}

		_listening = new TaskCompletionSource<int>(TaskCreationOptions.RunContinuationsAsynchronously);
	}

	private async Task RunAsync(int port, CancellationToken cancellationToken)
	{
		var warned = false;
		while (!cancellationToken.IsCancellationRequested)
		{
			var builder = WebApplication.CreateSlimBuilder(new WebApplicationOptions { Args = [] });
			builder.Logging.ClearProviders();
			builder.WebHost.ConfigureKestrel(options =>
			{
				if (port == 0)
				{
					options.Listen(IPAddress.Loopback, 0);
				}
				else
				{
					options.ListenLocalhost(port);
				}
			});

			await using var app = builder.Build();
			app.UseWebSockets(new WebSocketOptions { KeepAliveInterval = TimeSpan.Zero });
			app.Run(context => HandleAsync(context, cancellationToken));

			try
			{
				await app.StartAsync(cancellationToken).ConfigureAwait(false);
			}
			catch (IOException ex)
			{
				if (!warned)
				{
					_logger.Warning(ex, "Port {Port} is taken; the MuseScore bridge can't connect until it's free.", port);
					warned = true;
				}

				try
				{
					await Task.Delay(BindRetryInterval, cancellationToken).ConfigureAwait(false);
				}
				catch (OperationCanceledException)
				{
					return;
				}

				continue;
			}
			catch (OperationCanceledException)
			{
				return;
			}

			_listening.TrySetResult(new Uri(app.Urls.First()).Port);
			_logger.Information("Waiting for MuseScore bridges on port {Port}.", port);
			try
			{
				await Task.Delay(Timeout.Infinite, cancellationToken).ConfigureAwait(false);
			}
			catch (OperationCanceledException)
			{
			}

			await app.StopAsync(CancellationToken.None).ConfigureAwait(false);
			return;
		}
	}

	private async Task HandleAsync(HttpContext context, CancellationToken stopping)
	{
		if (!context.WebSockets.IsWebSocketRequest)
		{
			context.Response.StatusCode = StatusCodes.Status400BadRequest;
			return;
		}

		if (context.Request.Headers.ContainsKey("Origin"))
		{
			context.Response.StatusCode = StatusCodes.Status403Forbidden;
			return;
		}

		using var socket = await context.WebSockets.AcceptWebSocketAsync().ConfigureAwait(false);
		using var closing = CancellationTokenSource.CreateLinkedTokenSource(stopping, context.RequestAborted);
		using var bridge = new Bridge(socket);
		_bridges[bridge] = 0;
		try
		{
			var pinging = PingAsync(bridge, closing.Token);
			await ReceiveAsync(bridge, closing.Token).ConfigureAwait(false);
			await closing.CancelAsync().ConfigureAwait(false);
			await pinging.ConfigureAwait(false);
		}
		finally
		{
			_bridges.TryRemove(bridge, out _);
			bridge.FailPending();
			if (bridge.IsReady)
			{
				_logger.Information("MuseScore bridge {Instance} disconnected.", bridge.Instance);
				BridgesChanged?.Invoke();
			}
		}
	}

	private async Task ReceiveAsync(Bridge bridge, CancellationToken cancellationToken)
	{
		var buffer = new byte[8192];
		using var message = new MemoryStream();
		while (!cancellationToken.IsCancellationRequested)
		{
			WebSocketReceiveResult result;
			try
			{
				result = await bridge.Socket.ReceiveAsync(buffer, cancellationToken).ConfigureAwait(false);
			}
			catch (Exception ex) when (ex is WebSocketException or OperationCanceledException)
			{
				return;
			}

			if (result.MessageType == WebSocketMessageType.Close)
			{
				return;
			}

			message.Write(buffer, 0, result.Count);
			if (!result.EndOfMessage)
			{
				continue;
			}

			var text = Encoding.UTF8.GetString(message.GetBuffer(), 0, (int)message.Length);
			message.SetLength(0);
			OnMessage(bridge, text);
		}
	}

	private void OnMessage(Bridge bridge, string text)
	{
		BridgeMessage? message;
		try
		{
			message = JsonSerializer.Deserialize<BridgeMessage>(text, JsonOptions);
		}
		catch (JsonException ex)
		{
			_logger.Debug(ex, "Ignored a malformed message from a MuseScore bridge.");
			return;
		}

		if (message is null)
		{
			return;
		}

		if (message.Type is "hello" or "focus")
		{
			var wasReady = bridge.IsReady;
			bridge.Active = message.Active;
			bridge.ActivatedAt = message.ActivatedAt;
			bridge.Instance = message.Instance ?? bridge.Instance ?? string.Empty;
			if (!wasReady)
			{
				_logger.Information("MuseScore bridge {Instance} {Version} connected.", bridge.Instance, message.Version);
			}

			BridgesChanged?.Invoke();
			return;
		}

		if (message.Type == "palettes-changed")
		{
			PalettesChanged?.Invoke();
			return;
		}

		if (message.Id is { } id)
		{
			bridge.Complete(id, new BridgeResponse(id, message.Ok, message.Error, message.Version, message.Score, message.Palettes, message.Position));
		}
	}

	// Keeps the bridge's reconnect timer satisfied and drops bridges whose window was closed.
	private async Task PingAsync(Bridge bridge, CancellationToken cancellationToken)
	{
		var id = -1;
		while (!cancellationToken.IsCancellationRequested)
		{
			try
			{
				await Task.Delay(PingInterval, cancellationToken).ConfigureAwait(false);
				await bridge.RequestAsync(new BridgeRequest(id--, "ping"), PingTimeout, cancellationToken).ConfigureAwait(false);
			}
			catch (OperationCanceledException)
			{
				return;
			}
			catch (BridgeUnavailableException)
			{
				bridge.Socket.Abort();
				return;
			}
		}
	}

	private sealed class Bridge(WebSocket socket) : IDisposable
	{
		private readonly ConcurrentDictionary<int, TaskCompletionSource<BridgeResponse>> _pending = new();
		private readonly SemaphoreSlim _sendLock = new(1, 1);

		public WebSocket Socket { get; } = socket;

		public string? Instance { get; set; }

		public bool IsReady => Instance is not null;

		public bool Active { get; set; }

		public double ActivatedAt { get; set; }

		public async Task<BridgeResponse> RequestAsync(BridgeRequest request, TimeSpan timeout, CancellationToken cancellationToken)
		{
			var pending = new TaskCompletionSource<BridgeResponse>(TaskCreationOptions.RunContinuationsAsynchronously);
			_pending[request.Id] = pending;
			try
			{
				await _sendLock.WaitAsync(cancellationToken).ConfigureAwait(false);
				try
				{
					var payload = JsonSerializer.SerializeToUtf8Bytes(request, JsonOptions);
					await Socket.SendAsync(payload, WebSocketMessageType.Text, endOfMessage: true, cancellationToken).ConfigureAwait(false);
				}
				finally
				{
					_sendLock.Release();
				}

				return await pending.Task.WaitAsync(timeout, cancellationToken).ConfigureAwait(false);
			}
			catch (Exception ex) when (ex is WebSocketException or TimeoutException or ObjectDisposedException)
			{
				throw new BridgeUnavailableException(ex);
			}
			finally
			{
				_pending.TryRemove(request.Id, out _);
			}
		}

		public void Complete(int id, BridgeResponse response)
		{
			if (_pending.TryRemove(id, out var pending))
			{
				pending.TrySetResult(response);
			}
		}

		public void Dispose() => _sendLock.Dispose();

		public void FailPending()
		{
			foreach (var id in _pending.Keys)
			{
				if (_pending.TryRemove(id, out var pending))
				{
					pending.TrySetException(new BridgeUnavailableException());
				}
			}
		}
	}

	private sealed record BridgeMessage(
		int? Id,
		string? Type,
		bool Ok,
		string? Error,
		string? Version,
		BridgeScore? Score,
		IReadOnlyList<BridgePalette>? Palettes,
		BridgePosition? Position,
		string? Instance,
		bool Active,
		double ActivatedAt);
}

internal sealed record BridgeRequest(int Id, string Type, string? Action = null, long? ExpiresAt = null)
{
	public bool? Deferred { get; init; }

	public int? Palette { get; init; }

	public string? PaletteName { get; init; }

	public int? Item { get; init; }

	public string? ItemName { get; init; }
}

internal sealed record BridgeResponse(
	int? Id,
	bool Ok,
	string? Error = null,
	string? Version = null,
	BridgeScore? Score = null,
	IReadOnlyList<BridgePalette>? Palettes = null,
	BridgePosition? Position = null)
{
	public const string NothingSelected = "nothing-selected";
	public const string PalettesChanged = "palettes-changed";
}

// Keys identify the items' icons, see PaletteIcons; there is one for each item, or none from an older bridge.
internal sealed record BridgePalette(string Name, IReadOnlyList<string> Items, IReadOnlyList<string>? Keys = null);

// The names let the bridge notice that the palettes have changed since they were read.
internal sealed record PaletteItem(int Palette, string PaletteName, int Index, string Name);

internal sealed record BridgeScore(string? Name, string? Title, string? Composer, double Duration, int Pages, int Measures);

internal sealed record BridgePosition(
	int? Staff,
	int? LastStaff,
	int? Measure,
	int? LastMeasure,
	double? Beat,
	int? Voice,
	double? Tempo,
	string? Part,
	BridgeDuration? SelectedDuration = null);

internal sealed record BridgeDuration(int Numerator, int Denominator);

internal sealed class BridgeUnavailableException(Exception? innerException = null)
	: Exception("The MuseScore bridge is unavailable.", innerException);
