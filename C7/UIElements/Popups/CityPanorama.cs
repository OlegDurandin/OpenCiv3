using System;
using System.Linq;
using C7Engine;
using C7GameData;
using Godot;
using static Localization;

// Optional assets come from the player's installation, including scenario overrides.
internal static class CityArt {
	internal static Texture2D Optional(string path) {
		if (string.IsNullOrEmpty(path) || C7Settings.UseStandaloneMode()) return null;
		try {
			return TextureLoader.LoadByPath(path.Replace('\\', '/'));
		} catch (Exception ex) when (ex is ApplicationException or System.IO.IOException or FormatException) {
			GD.Print($"Optional city art unavailable: {path} ({ex.Message})");
			return null;
		}
	}

	internal static Texture2D Illustration(Building building) {
		var data = EngineStorage.gameData;
		var icons = data.pediaIcons ?? CodexCatalog.ResolvePediaIcons(data);
		return Optional(icons.GetWonderSplashPath(building.civilopediaEntry))
			?? Optional(icons.GetCivilopediaIconPath(building.civilopediaEntry))
			?? TextureLoader.Load("building_icons.large", building, useCache: true);
	}

	internal static TextureRect Picture(Control parent, Texture2D texture, Vector2 position, Vector2 size) {
		var picture = new TextureRect {
			ExpandMode = TextureRect.ExpandModeEnum.IgnoreSize, MouseFilter = Control.MouseFilterEnum.Ignore,
			Texture = texture, Position = position, Size = size
		};
		parent.AddChild(picture);
		return picture;
	}

	internal static Label Caption(Control parent, string text, Vector2 position, Vector2 size, int font) {
		var label = new Label {
			// Clipping comes before the size, or a long text would widen it.
			Text = text, ClipText = true, Position = position, Size = size,
			HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center,
			MouseFilter = Control.MouseFilterEnum.Ignore, TextOverrunBehavior = TextServer.OverrunBehavior.TrimEllipsis
		};
		label.AddThemeFontSizeOverride("font_size", font);
		label.AddThemeColorOverride("font_color", new Color("362510"));
		parent.AddChild(label);
		return label;
	}

	internal static void CloseButton(Popup parent, Vector2 pos) {
		var close = new Button { Position = pos, Size = new(116, 46), Text = Localization.Tr("Close") };
		close.Pressed += parent.GetParent<PopupOverlay>().OnHidePopup;
		parent.AddChild(close);
	}
}

public partial class CityPanorama : Popup {
	private readonly City city;

	public CityPanorama(City city) {
		this.city = city;
		alignment = BoxContainer.AlignmentMode.Center;
		margins = new Margins();
		SizeFlagsVertical = SizeFlags.ShrinkCenter;
		CustomMinimumSize = new(920, 590);
	}

	public override void _Ready() {
		AddBackground(920, 590);
		CityArt.Caption(this, city.name, new(18, 8), new(380, 50), 26);
		long size = city.residents.Count;
		CityArt.Caption(this, TrFormat("Pop. {0}", (size * (size + 1) * 5000).ToString("N0")), new(405, 8), new(175, 50), 16);
		CityArt.Caption(this, TrFormat("Culture {0} (+{1})", city.GetCulture(), city.GetCulturePerTurn()), new(580, 8), new(198, 50), 15);
		CityArt.CloseButton(this, new(787, 11));

		var scene = new Control { Position = new(15, 66), Size = new(1024, 768), Scale = new(.66f, .66f), ClipContents = true };
		AddChild(scene);
		DrawTown(scene);
		var list = new ScrollContainer {
			Position = new(701, 206), Size = new(206, 364), HorizontalScrollMode = ScrollContainer.ScrollMode.Disabled
		};
		AddChild(list);
		var column = new VBoxContainer { SizeFlagsHorizontal = SizeFlags.ExpandFill };
		list.AddChild(column);
		var buildings = city.constructed_buildings.Select(cb => cb.building)
			.OrderByDescending(b => b.IsGreatWonder()).ThenByDescending(b => b.isSmallWonder).ToList();
		if (buildings.Count == 0) {
			CityArt.Caption(this, Tr("No buildings yet"), new(699, 232), new(203, 54), 14);
			return;
		}
		var selected = CityArt.Picture(this, CityArt.Illustration(buildings[0]), new(706, 66), new(192, 132));
		selected.StretchMode = TextureRect.StretchModeEnum.KeepAspectCentered;
		var group = new ButtonGroup();
		foreach (var building in buildings) {
			var row = new Button {
				Text = TrName(building.name), ToggleMode = true, ButtonGroup = group,
				Icon = RightClickChooseProductionMenu.GetProducibleIcon(building, city.owner),
				CustomMinimumSize = new(0, 46), MouseFilter = MouseFilterEnum.Pass,
				Alignment = HorizontalAlignment.Left, AutowrapMode = TextServer.AutowrapMode.WordSmart
			};
			row.AddThemeFontSizeOverride("font_size", 13);
			row.Pressed += () => selected.Texture = CityArt.Illustration(building);
			column.AddChild(row);
			row.SetPressedNoSignal(building == buildings[0]);
		}
	}

	private void DrawTown(Control scene) {
		string terrain = city.location.baseTerrainType.Key switch {
			"desert" => "D", "plains" => "P", "tundra" => "T", _ => "G"
		};
		string level = city.SizeLevel() switch { 1 => "SML", 2 => "MED", _ => "LRG" };
		string culture = city.owner.civilization.cultureGroup?.index switch {
			0 => "AMR", 2 => "ROM", 3 => "MEA", 4 => "FEA", _ => "EUR"
		};
		int era = Math.Clamp(city.owner.EraIndex(), 0, 3);
		var land = CityArt.Optional($"Art/City View/Backgrounds/{terrain}-{level}.pcx");
		var houses = CityArt.Optional($"Art/City View/Miscellaneous/Filler-{culture}.pcx");
		if (land != null) CityArt.Picture(scene, land, Vector2.Zero, scene.Size);
		if (land == null || houses == null || houses.GetWidth() < 609 || houses.GetHeight() < 437) {
			var details = new C7.Map.CityGraphicsDetails(city.SizeLevel() - 1, era, false,
				city.owner.civilization.cultureGroup?.index ?? -1);
			CityArt.Picture(scene, TextureLoader.Load("cities", details), new(250, 150), new(524, 440))
				.StretchMode = TextureRect.StretchModeEnum.KeepAspectCentered;
			return;
		}
		if (city.location.NeighborsOcean()) {
			var coast = CityArt.Optional($"Art/City View/Backgrounds/{terrain}-H2O-CoastBack.pcx");
			if (coast != null) CityArt.Picture(scene, coast, Vector2.Zero, coast.GetSize());
		}

		// The town grows outward from a central square. Each atlas tile has
		// a one-pixel divider and a common baseline, including the empty sky.
		var buildings = city.constructed_buildings.Select(cb => cb.building.civilopediaEntry).ToHashSet(StringComparer.OrdinalIgnoreCase);
		void Landmark(string key, string sheet, float x, float y, float width) {
			if (!buildings.Contains("BLDG_" + key)) return;
			var art = CityArt.Optional($"Art/City View/Buildings/{sheet}.pcx");
			if (art != null) CityArt.Picture(scene, art, new(x, y), art.GetSize() * (width / art.GetWidth()));
		}
		Landmark("Great_Wall", $"WON-GreatWall-{terrain}", 0, 100, 1024);
		Landmark("Pyramids", $"WON-Pyramid-{terrain}", 56, 141, 298);
		Landmark("Hanging_Gardens", $"WON-Gardens-{terrain}", 717, 149, 248);
		Landmark("Oracle", $"WON-Oracle-{terrain}", 423, 166, 153);
		Landmark("Lighthouse", "WON-LHAlex", 865, 14, 122);
		Landmark("Colossus", $"WON-Colossus-{terrain}", 580, 72, 174);
		Landmark("SETI_Program", $"WON-SETI-{terrain}", 72, 610, 278);
		Landmark("Apollo_Project", $"WON-Apollo-{terrain}", 692, 530, 326);
		Landmark("Pentagon", $"SWON-Pentagon-{terrain}", 396, 625, 196);

		int count = Math.Clamp(6 + city.residents.Count * 5 + buildings.Count, 8, 92);
		var plots = (from y in Enumerable.Range(-5, 11)
			from x in Enumerable.Range(-6, 13)
			where Math.Abs(x) + Math.Abs(y) > 1
			orderby x*x + y*y, x, y
			select (x, y)).Take(count).OrderBy(p => p.y);
		foreach (var (x, y) in plots) {
			int variant = Math.Abs(31*x + 13*y + city.location.XCoordinate) % 8;
			var sprite = new AtlasTexture { Atlas = houses, Region = new(1 + variant * 76, 1 + era * 109, 75, 108) };
			CityArt.Picture(scene, sprite, new(474 + 68*x + (y % 2)*28, 330 + 39*y), new(75, 108));
		}
		var improvements = CityArt.Optional("Art/City View/Buildings/IMP-Ages1.pcx");
		if (improvements != null) {
			void Improvement(string key, int row, int x, int y) {
				if (!buildings.Contains("BLDG_" + key)) return;
				var sprite = new AtlasTexture { Atlas = improvements, Region = new(1 + era * 76, 1 + row * 109, 75, 108) };
				CityArt.Picture(scene, sprite, new(x, y), new(75, 108));
			}
			Improvement("Granary", 2, 304, 350);
			Improvement("Colosseum", 0, 555, 455);
			Improvement("Factory", 1, 684, 376);
			Improvement("Hospital", 3, 388, 432);
			Improvement("Coal_Plant", 9, 235, 423);
		}
		var center = city.IsCapital() ? CityArt.Optional($"Art/City View/Buildings/IMP-Palace-{culture}.pcx") : null;
		if (center != null)
			CityArt.Picture(scene, new AtlasTexture { Atlas = center, Region = new(1 + Math.Min(era, 2) * 154, 1, 153, 108) },
				new(435, 312), new(153, 108));
	}
}
