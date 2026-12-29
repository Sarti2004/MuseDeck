using System.Text.Json;
using MacroDeck.Sdk.Profiles;
using MuseDeck.Services;

namespace MuseDeck.Palettes;

internal sealed record PaletteTap(PaletteItem? Apply = null, string? Open = null, bool Exit = false);

internal sealed record PalettesProfileLabels(string ProfileName, string Back, string More, string Exit);

internal sealed class PalettesProfile
{
	public const string ProfileId = "musescore-palettes";
	public const string RootPageId = "root";

	private const string FolderId = "main";
	private const string ActionButton = "ActionButton";
	private const string PaletteColor = "#2f4a6d";
	private const string ItemColor = "#1a1a1a";
	private const string TextColor = "#ffffff";
	private const string MutedTextColor = "#8a8a8a";
	private const string HintTextColor = "#ffb74d";

	private const int ItemFontSize = 11;
	private const int IconLabelFontSize = 9;

	// Smallest grid first: each page takes the first one its buttons fit on. Same as in MIDI Router and EcleDeck.
	private static readonly (int Columns, int Rows)[] Grids = [(6, 4), (7, 5), (8, 6)];

	private readonly Dictionary<string, Page> _pages = [];
	private readonly Dictionary<(string Page, string Widget), PaletteTap> _taps = [];
	private readonly PalettesProfileLabels _labels;

	private PalettesProfile(PalettesProfileLabels labels) => _labels = labels;

	public IReadOnlyList<string> PaletteNames { get; private init; } = [];

	public static PalettesProfile Build(IReadOnlyList<BridgePalette> palettes, PalettesProfileLabels labels)
	{
		var profile = new PalettesProfile(labels) { PaletteNames = [.. palettes.Select(palette => palette.Name)] };
		profile.AddPages(RootPageId, labels.ProfileName, null,
			[.. palettes.Select((palette, index) => new Entry($"palette-{index}", Button(palette.Name, PaletteColor), new PaletteTap(Open: PageId(index))))]);

		for (var index = 0; index < palettes.Count; index++)
		{
			var palette = palettes[index];
			var number = index;
			profile.AddPages(PageId(index), palette.Name, RootPageId,
				[.. palette.Items.Select((name, item) => new Entry(
					$"item-{item}",
					Button(name.Length > 0 ? name : $"{palette.Name} {item + 1}", ItemColor, fontSize: ItemFontSize),
					new PaletteTap(Apply: new PaletteItem(number, palette.Name, item, name)),
					palette.Keys?.ElementAtOrDefault(item)))]);
		}

		return profile;
	}


	public static PalettesProfile Message(string message, PalettesProfileLabels labels)
	{
		var profile = new PalettesProfile(labels);
		profile.AddPages(RootPageId, labels.ProfileName, null, [new Entry("message", Button(message, ItemColor, MutedTextColor, ItemFontSize), null)]);
		return profile;
	}

	public string? PageName(string pageId) => _pages.GetValueOrDefault(pageId)?.Name;

	public string? FindPage(string paletteName)
	{
		for (var index = 0; index < PaletteNames.Count; index++)
		{
			if (string.Equals(PaletteNames[index].Trim(), paletteName, StringComparison.OrdinalIgnoreCase))
			{
				return PageId(index);
			}
		}

		return null;
	}

	public PaletteTap? Tap(string pageId, string widgetId) => _taps.GetValueOrDefault((pageId, widgetId));

	public IEnumerable<string> IconKeys(string pageId) =>
		_pages.TryGetValue(pageId, out var page) ? page.Tiles.Select(tile => tile.IconKey).OfType<string>() : [];


	public VirtualProfileDescriptor Describe(string pageId, Func<string, Guid?>? findIcon = null, (string Widget, string Text)? hint = null)
	{
		var page = _pages.GetValueOrDefault(pageId) ?? _pages[RootPageId];
		var widgets = page.Tiles.Select((tile, cell) =>
		{
			var data = hint is { } shown && shown.Widget == tile.Key ? Button(shown.Text, ItemColor, HintTextColor, ItemFontSize)
				: tile.IconKey is { } key && findIcon?.Invoke(key) is { } icon ? WithIcon(tile.Data, icon)
				: tile.Data;
			return new VirtualWidgetDescriptor(
				tile.Key, ActionButton, cell % page.Grid.Columns, cell / page.Grid.Columns, 1, 1, JsonSerializer.Serialize(data));
		}).ToList();
		return new VirtualProfileDescriptor(
			ProfileId,
			_labels.ProfileName,
			ProfileLayout.Grid(page.Grid.Rows, page.Grid.Columns),
			[new VirtualFolderDescriptor(FolderId, page.Name, widgets)]);
	}

	private static string PageId(int palette) => $"palette-{palette}";

	private static Dictionary<string, object> Button(string label, string? background = null, string textColor = TextColor, int? fontSize = null)
	{
		var data = new Dictionary<string, object> { ["label"] = label };
		if (background is not null)
		{
			data["backgroundColor"] = background;
			data["labelColor"] = textColor;
		}

		if (fontSize is { } size)
		{
			data["fontSize"] = size;
		}

		return data;
	}

	private static Dictionary<string, object> WithIcon(Dictionary<string, object> data, Guid icon) => new(data)
	{
		["icon"] = new { type = "icon-pack", reference = icon.ToString("D") },
		["iconDisplay"] = new { zoom = 65, offsetY = -12 },
		["labelPosition"] = "bottom",
		["fontSize"] = IconLabelFontSize,
	};


	private void AddPages(string id, string name, string? parent, IReadOnlyList<Entry> entries)
	{
		var grid = Fit(entries.Count + (parent is null ? 1 : 2));
		var cells = grid.Columns * grid.Rows;
		var pageId = id;
		var back = parent;
		var shown = 0;

		for (var number = 1; ; number++)
		{
			var tiles = new List<Tile>();
			void Add(string key, Dictionary<string, object> data, PaletteTap? tap, string? iconKey = null)
			{
				if (tap is not null)
				{
					_taps[(pageId, key)] = tap;
				}

				tiles.Add(new Tile(key, data, iconKey));
			}

			Add("exit", Button(_labels.Exit), new PaletteTap(Exit: true));
			if (back is not null)
			{
				Add("back", Button(_labels.Back), new PaletteTap(Open: back));
			}

			var room = cells - tiles.Count;
			var left = entries.Count - shown;
			var fits = left <= room ? left : room - 1;
			foreach (var entry in entries.Skip(shown).Take(fits))
			{
				Add(entry.Key, entry.Data, entry.Tap, entry.IconKey);
			}

			shown += fits;
			var nextId = $"{id}-p{number + 1}";
			var more = shown < entries.Count;
			if (more)
			{
				Add("more", Button(_labels.More), new PaletteTap(Open: nextId));
			}

			_pages[pageId] = new Page(number == 1 ? name : $"{name} ({number})", grid, tiles);
			if (!more)
			{
				return;
			}

			back = pageId;
			pageId = nextId;
		}
	}

	private static (int Columns, int Rows) Fit(int buttons)
	{
		var grid = Array.Find(Grids, grid => buttons <= grid.Columns * grid.Rows);
		return grid == default ? Grids[^1] : grid;
	}

	private sealed record Entry(string Key, Dictionary<string, object> Data, PaletteTap? Tap, string? IconKey = null);

	private sealed record Tile(string Key, Dictionary<string, object> Data, string? IconKey);

	private sealed record Page(string Name, (int Columns, int Rows) Grid, IReadOnlyList<Tile> Tiles);
}
