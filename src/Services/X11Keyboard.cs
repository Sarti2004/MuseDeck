using System.Runtime.InteropServices;
using System.Text;

namespace MuseDeck.Services;

internal sealed unsafe partial class X11Keyboard : IDisposable
{
	private const uint F12KeySym = 0xFFC9;

	private const ushort ShiftMask = 1 << 0;
	private const ushort ControlMask = 1 << 2;
	private const ushort AltMask = 1 << 3;
	private const ushort SuperMask = 1 << 6;
	private const ushort AltGrMask = 1 << 7;
	private const ushort ButtonsMask = 0x1F00;
	private const ushort HeldMask = ShiftMask | ControlMask | AltMask | SuperMask | AltGrMask | ButtonsMask;

	private const byte KeyPress = 2;
	private const byte KeyRelease = 3;
	private const uint KeyPressMask = 1;
	private const uint KeyReleaseMask = 2;

	private const uint WmClassAtom = 67;
	private const uint WmTransientForAtom = 68;

	private readonly nint _connection;
	private readonly uint _root;
	private readonly uint _activeWindowAtom;
	private readonly uint _processIdAtom;
	private readonly byte _f12;

	private X11Keyboard(nint connection)
	{
		_connection = connection;
		var setup = (Setup*)xcb_get_setup(connection);
		_root = *(uint*)xcb_setup_roots_iterator((nint)setup).Data;
		_activeWindowAtom = InternAtom("_NET_ACTIVE_WINDOW");
		_processIdAtom = InternAtom("_NET_WM_PID");
		_f12 = FindKeyCode(setup->MinKeyCode, setup->MaxKeyCode, F12KeySym);
	}

	/// <summary>False once the X server has gone away.</summary>
	public bool IsConnected => xcb_connection_has_error(_connection) == 0;

	/// <summary>Connects to the session's X server; returns null when there is none.</summary>
	public static X11Keyboard? TryConnect()
	{
		nint connection;
		try
		{
			connection = xcb_connect(null, out _);
		}
		catch (DllNotFoundException)
		{
			return null;
		}

		if (xcb_connection_has_error(connection) != 0)
		{
			xcb_disconnect(connection);
			return null;
		}

		return new X11Keyboard(connection);
	}

	/// <summary>The focused MuseScore main window and the process it reports; null for dialogs and other applications.</summary>
	public (uint Window, uint ProcessId)? FocusedMuseScore()
	{
		var window = ReadUInt32(_root, _activeWindowAtom);
		return window != 0 && IsMuseScoreClass(ReadString(window, WmClassAtom)) && ReadUInt32(window, WmTransientForAtom) == 0
			? (window, ReadUInt32(window, _processIdAtom))
			: null;
	}

	/// <summary>True while a modifier or mouse button is down.</summary>
	public bool InputHeld() => (PointerState() & HeldMask) != 0;

	/// <summary>Presses Ctrl+Alt+Shift+F12 in <paramref name="window"/>.</summary>
	public void PressShortcut(uint window)
	{
		if (_f12 == 0)
		{
			return;
		}

		// Keeps the lock keys and keyboard layout bits as they are.
		var state = (ushort)(PointerState() | ControlMask | AltMask | ShiftMask);
		SendKey(window, KeyPress, state, KeyPressMask);
		SendKey(window, KeyRelease, state, KeyReleaseMask);
		_ = xcb_flush(_connection);
	}

	public void Dispose() => xcb_disconnect(_connection);

	/// <summary>Matches the two null-separated strings of a WM_CLASS property.</summary>
	internal static bool IsMuseScoreClass(string windowClass) =>
		windowClass.Split('\0').Any(name =>
			name.StartsWith("mscore", StringComparison.OrdinalIgnoreCase)
			|| name.StartsWith("musescore", StringComparison.OrdinalIgnoreCase)
			|| name.Equals(LinuxMuseScore.FlatpakId, StringComparison.OrdinalIgnoreCase));

	private void SendKey(uint window, byte type, ushort state, uint eventMask)
	{
		var key = new KeyEvent
		{
			Type = type,
			KeyCode = _f12,
			Root = _root,
			Event = window,
			State = state,
			SameScreen = 1,
		};
		_ = xcb_send_event(_connection, 0, window, eventMask, &key);
	}

	private ushort PointerState()
	{
		var reply = (PointerReply*)xcb_query_pointer_reply(_connection, xcb_query_pointer(_connection, _root), 0);
		var state = reply is null ? (ushort)0 : reply->Mask;
		NativeMemory.Free(reply);
		return state;
	}

	private uint InternAtom(string name)
	{
		var bytes = Encoding.ASCII.GetBytes(name);
		var reply = (AtomReply*)xcb_intern_atom_reply(_connection, xcb_intern_atom(_connection, 0, (ushort)bytes.Length, bytes), 0);
		var atom = reply is null ? 0 : reply->Atom;
		NativeMemory.Free(reply);
		return atom;
	}

	private byte FindKeyCode(byte first, byte last, uint keySym)
	{
		var reply = (KeyboardMappingReply*)xcb_get_keyboard_mapping_reply(
			_connection,
			xcb_get_keyboard_mapping(_connection, first, (byte)(last - first + 1)),
			0);
		if (reply is null)
		{
			return 0;
		}

		var perKey = reply->KeySymsPerKeyCode;
		var index = perKey == 0 ? -1 : new ReadOnlySpan<uint>(reply + 1, (int)reply->Length).IndexOf(keySym);
		NativeMemory.Free(reply);
		return index < 0 ? (byte)0 : (byte)(first + (index / perKey));
	}

	private uint ReadUInt32(uint window, uint property)
	{
		var bytes = ReadProperty(window, property);
		return bytes.Length >= sizeof(uint) ? MemoryMarshal.Read<uint>(bytes) : 0;
	}

	private string ReadString(uint window, uint property) => Encoding.UTF8.GetString(ReadProperty(window, property));

	private byte[] ReadProperty(uint window, uint property)
	{
		var reply = (PropertyReply*)xcb_get_property_reply(
			_connection,
			xcb_get_property(_connection, 0, window, property, 0, 0, 64),
			0);
		if (reply is null)
		{
			return [];
		}

		var value = new ReadOnlySpan<byte>(reply + 1, (int)reply->ValueLength * (reply->Format / 8)).ToArray();
		NativeMemory.Free(reply);
		return value;
	}

	[StructLayout(LayoutKind.Sequential)]
	private struct ScreenIterator
	{
		public nint Data;
		public int Remaining;
		public int Index;
	}

	[StructLayout(LayoutKind.Explicit)]
	private struct Setup
	{
		[FieldOffset(34)]
		public byte MinKeyCode;

		[FieldOffset(35)]
		public byte MaxKeyCode;
	}

	// Replies are 32 bytes, followed by any variable-length data.
	[StructLayout(LayoutKind.Explicit, Size = 32)]
	private struct AtomReply
	{
		[FieldOffset(8)]
		public uint Atom;
	}

	[StructLayout(LayoutKind.Explicit, Size = 32)]
	private struct PropertyReply
	{
		[FieldOffset(1)]
		public byte Format;

		[FieldOffset(16)]
		public uint ValueLength;
	}

	[StructLayout(LayoutKind.Explicit, Size = 32)]
	private struct KeyboardMappingReply
	{
		[FieldOffset(1)]
		public byte KeySymsPerKeyCode;

		[FieldOffset(4)]
		public uint Length;
	}

	[StructLayout(LayoutKind.Explicit, Size = 32)]
	private struct PointerReply
	{
		[FieldOffset(24)]
		public ushort Mask;
	}

	[StructLayout(LayoutKind.Explicit, Size = 32)]
	private struct KeyEvent
	{
		[FieldOffset(0)]
		public byte Type;

		[FieldOffset(1)]
		public byte KeyCode;

		[FieldOffset(8)]
		public uint Root;

		[FieldOffset(12)]
		public uint Event;

		[FieldOffset(28)]
		public ushort State;

		[FieldOffset(30)]
		public byte SameScreen;
	}

	private const string Xcb = "libxcb.so.1";

	[LibraryImport(Xcb, StringMarshalling = StringMarshalling.Utf8)]
	private static partial nint xcb_connect(string? display, out int screen);

	[LibraryImport(Xcb)]
	private static partial void xcb_disconnect(nint connection);

	[LibraryImport(Xcb)]
	private static partial int xcb_connection_has_error(nint connection);

	[LibraryImport(Xcb)]
	private static partial nint xcb_get_setup(nint connection);

	[LibraryImport(Xcb)]
	private static partial ScreenIterator xcb_setup_roots_iterator(nint setup);

	[LibraryImport(Xcb)]
	private static partial int xcb_flush(nint connection);

	[LibraryImport(Xcb)]
	private static partial uint xcb_intern_atom(nint connection, byte onlyIfExists, ushort length, byte[] name);

	[LibraryImport(Xcb)]
	private static partial nint xcb_intern_atom_reply(nint connection, uint cookie, nint error);

	[LibraryImport(Xcb)]
	private static partial uint xcb_get_property(nint connection, byte delete, uint window, uint property, uint type, uint offset, uint length);

	[LibraryImport(Xcb)]
	private static partial nint xcb_get_property_reply(nint connection, uint cookie, nint error);

	[LibraryImport(Xcb)]
	private static partial uint xcb_get_keyboard_mapping(nint connection, byte first, byte count);

	[LibraryImport(Xcb)]
	private static partial nint xcb_get_keyboard_mapping_reply(nint connection, uint cookie, nint error);

	[LibraryImport(Xcb)]
	private static partial uint xcb_query_pointer(nint connection, uint window);

	[LibraryImport(Xcb)]
	private static partial nint xcb_query_pointer_reply(nint connection, uint cookie, nint error);

	[LibraryImport(Xcb)]
	private static partial uint xcb_send_event(nint connection, byte propagate, uint destination, uint eventMask, void* keyEvent);
}
