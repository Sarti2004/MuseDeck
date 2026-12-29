using System.Diagnostics;
using System.Runtime.InteropServices;
using Serilog;

namespace MuseDeck.Services;

internal sealed partial class BridgeLauncher(BridgeServer bridge, ILogger logger) : IDisposable
{
	private static readonly TimeSpan PollInterval = TimeSpan.FromSeconds(1);

	// Bridges from before MuseDeck started take up to ~10 s to notice and reconnect.
	private static readonly TimeSpan StartupGrace = TimeSpan.FromSeconds(15);

	private static readonly TimeSpan FocusDelay = TimeSpan.FromSeconds(4);

	private static readonly TimeSpan RetryInterval = TimeSpan.FromSeconds(8);
	private const int MaxAttempts = 4;

	private readonly ILogger _logger = logger.ForContext<BridgeLauncher>();
	private readonly Dictionary<Window, int> _attempts = [];
	private CancellationTokenSource? _running;
	private X11Keyboard? _x11;

	public void Start()
	{
		if (!(OperatingSystem.IsWindows() || OperatingSystem.IsLinux()) || _running is not null)
		{
			return;
		}

		_running = new CancellationTokenSource();
		_ = RunAsync(_running.Token);
	}

	public void Dispose()
	{
		if (Interlocked.Exchange(ref _running, null) is { } running)
		{
			running.Cancel();
			running.Dispose();
		}
	}

	private async Task RunAsync(CancellationToken cancellationToken)
	{
		try
		{
			await Task.Delay(StartupGrace, cancellationToken).ConfigureAwait(false);

			Window? focused = null;
			var focusedSince = DateTime.MinValue;
			var lastAttempt = DateTime.MinValue;
			while (!cancellationToken.IsCancellationRequested)
			{
				await Task.Delay(PollInterval, cancellationToken).ConfigureAwait(false);

				var window = OperatingSystem.IsLinux() ? ForegroundMuseScoreX11() : ForegroundMuseScore(focused);
				if (window is null || bridge.HasActiveBridge || !bridge.Listening.IsCompletedSuccessfully)
				{
					focused = window;
					focusedSince = DateTime.UtcNow;
					continue;
				}

				if (window != focused)
				{
					focused = window;
					focusedSince = DateTime.UtcNow;
					continue;
				}

				var now = DateTime.UtcNow;
				var attempts = _attempts.GetValueOrDefault(window.Value);
				if (now - focusedSince < FocusDelay
					|| now - lastAttempt < RetryInterval
					|| attempts >= MaxAttempts
					|| (_x11?.InputHeld() ?? InputHeld())
					|| !BridgeInstaller.CanLaunchFromShortcut())
				{
					continue;
				}

				_attempts[window.Value] = ++attempts;
				lastAttempt = now;
				if (_x11 is not null)
				{
					_x11.PressShortcut(window.Value.Handle);
				}
				else
				{
					PressShortcut();
				}

				_logger.Information("Pressed {Sequence} to start the bridge in MuseScore {ProcessId}.", BridgeInstaller.ShortcutSequence, window.Value.ProcessId);
				if (attempts == MaxAttempts)
				{
					_logger.Warning(
						"MuseScore {ProcessId} didn't start the bridge from its shortcut; it was probably open before MuseDeck added it. Restart MuseScore or run Plugins → MuseDeck Bridge.",
						window.Value.ProcessId);
				}
			}
		}
		catch (OperationCanceledException)
		{
		}
		catch (Exception ex)
		{
			_logger.Warning(ex, "Starting the MuseScore bridge automatically stopped working.");
		}
		finally
		{
			_x11?.Dispose();
			_x11 = null;
		}
	}

	private Window? ForegroundMuseScoreX11()
	{
		if (_x11 is { IsConnected: false })
		{
			_x11.Dispose();
			_x11 = null;
		}

		_x11 ??= X11Keyboard.TryConnect();

	
		if (_attempts.Count > 0 && !MuseScorePaths.IsMuseScoreRunning())
		{
			_attempts.Clear();
		}

		return _x11?.FocusedMuseScore() is { } focused ? new Window(focused.ProcessId, default, focused.Window) : null;
	}


	private static Window? ForegroundMuseScore(Window? last)
	{
		_ = GetWindowThreadProcessId(GetForegroundWindow(), out var processId);
		if (processId == 0)
		{
			return null;
		}

		if (last is { } known && known.ProcessId == processId)
		{
			return known;
		}

		try
		{
			using var process = Process.GetProcessById((int)processId);
			return string.Equals(process.ProcessName, MuseScorePaths.ProcessName, StringComparison.OrdinalIgnoreCase)
				? new Window(processId, process.StartTime)
				: null;
		}
		catch (Exception ex) when (ex is ArgumentException or InvalidOperationException or System.ComponentModel.Win32Exception)
		{
			return null;
		}
	}


	private static bool InputHeld() =>
		new[] { VkShift, VkControl, VkMenu, VkLWin, VkRWin, VkLButton, VkRButton }
			.Any(key => (GetAsyncKeyState(key) & 0x8000) != 0);

	private static void PressShortcut()
	{
		ushort[] keys = [VkControl, VkMenu, VkShift, VkF12];
		var inputs = new Input[keys.Length * 2];
		for (var i = 0; i < keys.Length; i++)
		{
			inputs[i] = Key(keys[i], up: false);
			inputs[^(i + 1)] = Key(keys[i], up: true);
		}

		_ = SendInput((uint)inputs.Length, inputs, Marshal.SizeOf<Input>());
	}

	private static Input Key(ushort key, bool up) => new()
	{
		Type = InputKeyboard,
		Data = new InputUnion
		{
			Keyboard = new KeyboardInput
			{
				Vk = key,
				Scan = (ushort)MapVirtualKey(key, MapVkToVsc),
				Flags = up ? KeyEventKeyUp : 0,
			},
		},
	};

	private readonly record struct Window(uint ProcessId, DateTime StartTime, uint Handle = 0);

	private const int VkLButton = 0x01;
	private const int VkRButton = 0x02;
	private const ushort VkShift = 0x10;
	private const ushort VkControl = 0x11;
	private const ushort VkMenu = 0x12;
	private const int VkLWin = 0x5B;
	private const int VkRWin = 0x5C;
	private const ushort VkF12 = 0x7B;
	private const uint InputKeyboard = 1;
	private const uint KeyEventKeyUp = 0x0002;
	private const uint MapVkToVsc = 0;

	[StructLayout(LayoutKind.Sequential)]
	private struct Input
	{
		public uint Type;
		public InputUnion Data;
	}

	// Sized by its largest member, MOUSEINPUT, as SendInput expects.
	[StructLayout(LayoutKind.Explicit)]
	private struct InputUnion
	{
		[FieldOffset(0)]
		public KeyboardInput Keyboard;

		[FieldOffset(0)]
		public MouseInput Mouse;
	}

	[StructLayout(LayoutKind.Sequential)]
	private struct KeyboardInput
	{
		public ushort Vk;
		public ushort Scan;
		public uint Flags;
		public uint Time;
		public nint ExtraInfo;
	}

	[StructLayout(LayoutKind.Sequential)]
	private struct MouseInput
	{
		public int Dx;
		public int Dy;
		public uint MouseData;
		public uint Flags;
		public uint Time;
		public nint ExtraInfo;
	}

	[LibraryImport("user32.dll")]
	private static partial nint GetForegroundWindow();

	[LibraryImport("user32.dll")]
	private static partial uint GetWindowThreadProcessId(nint window, out uint processId);

	[LibraryImport("user32.dll")]
	private static partial short GetAsyncKeyState(int key);

	[LibraryImport("user32.dll", EntryPoint = "MapVirtualKeyW")]
	private static partial uint MapVirtualKey(uint code, uint mapType);

	[LibraryImport("user32.dll", SetLastError = true)]
	private static partial uint SendInput(uint count, [In] Input[] inputs, int size);
}
