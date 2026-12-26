using System.Collections.Generic;
using System.Linq;
using C7Engine;
using C7GameData;
using C7GameData.Save;
using Godot;
using static Localization;

// The spaceship display (F10): the human's ship on its launch pad, drawn
// from Civ3's pictures of the parts built so far, with the list of parts and
// the progress of the rivals we know.
[GlobalClass]
[Tool]
public partial class SpaceRaceView : Control {

	[Export] public TextureRect background;

	private TextureButton _close;
	private Control _layers;
	private VBoxContainer _parts;
	private VBoxContainer _rivals;

	// Civ3's parts by their spaceship part number: 0 Thrusters, 1 Engine,
	// 2 Docking Bay, 3 Cockpit, 4 Fuel Cells, 5 Life Support, 6 Stasis
	// Chamber, 7 Storage/Supply, 8 Party Lounge, 9 Exterior Casing.
	private const int Thrusters = 0, FuelCells = 4, Casing = 9;
	private static readonly (int part, string layer)[] InnerLayers = [
		(1, "engine"), (3, "cockpit"), (2, "dockingbay"), (5, "lifesupport"),
		(6, "stasis"), (7, "storage"), (8, "partylounge"),
	];

	private static readonly Color Built = new(1, 1, 1);
	private static readonly Color Missing = new(0.6f, 0.6f, 0.7f);

	public SpaceRaceView() {
		MouseFilter = MouseFilterEnum.Stop;
	}

	public override void _Ready() {
		this.CreateUI();
	}

	private void CreateUI() {
		background.Texture = TextureLoader.Load("screens.space_race.background");

		_layers = new Control { MouseFilter = MouseFilterEnum.Ignore };
		_layers.SetSize(background.Texture.GetSize());
		background.AddChild(_layers);

		_parts = new VBoxContainer();
		_parts.SetPosition(new Vector2(630, 50));
		background.AddChild(_parts);

		_rivals = new VBoxContainer();
		_rivals.SetPosition(new Vector2(60, 520));
		background.AddChild(_rivals);

		_close = AdvisorUtils.CreateExitButton(background);
		_close.Pressed += () => { this.GetParent<GameViews>().Hide(); };
	}

	public void ShowView() {
		Show();

		EngineStorage.ReadGameData((GameData gameData) => {
			Player player = gameData.GetFirstHumanPlayer();
			List<Building> parts = SpaceRace.Parts(gameData);
			HashSet<int> built = parts.Where(p => SpaceRace.HasPart(player, p)).Select(p => p.spaceshipPart.Value).ToHashSet();
			DrawShip(built, parts.Count > 0 && built.Count == parts.Count);
			ListParts(gameData, player, parts, built);
			ListRivals(gameData, player, SpaceRace.PartsNeeded(gameData));
		});
	}

	// Back to front: the back of the casing, the modules inside it, then the
	// thrusters and fuel cells. A complete ship is shown whole.
	private void DrawShip(HashSet<int> built, bool complete) {
		foreach (Node child in _layers.GetChildren()) {
			child.QueueFree();
		}
		List<string> layers = [];
		if (complete) {
			layers.Add("ship_all");
		} else {
			if (built.Contains(Casing)) {
				layers.AddRange(["casing_back_bottom", "casing_back_top"]);
			}
			layers.AddRange(InnerLayers.Where(l => built.Contains(l.part)).Select(l => l.layer));
			bool thrusters = built.Contains(Thrusters), fuelCells = built.Contains(FuelCells);
			if (thrusters && fuelCells) {
				layers.AddRange(["thrusters_and_cells_bottom", "thrusters_and_cells_top"]);
			} else if (thrusters) {
				layers.AddRange(["thrusters_bottom", "thruster_top"]);
			} else if (fuelCells) {
				layers.AddRange(["cap_bottom", "cap_top"]);
			}
			if (fuelCells) {
				layers.AddRange(["fuelcells_bottom", "fuelcells_top"]);
			}
		}
		foreach (string layer in layers) {
			_layers.AddChild(new TextureRect {
				Texture = TextureLoader.Load($"screens.space_race.layers.{layer}"),
				MouseFilter = MouseFilterEnum.Ignore,
			});
		}
	}

	private static Label MakeLabel(string text, int size, Color color) {
		Label label = new() { Text = text };
		label.AddThemeFontSizeOverride("font_size", size);
		label.AddThemeColorOverride("font_color", color);
		return label;
	}

	private static void Clear(Container container) {
		foreach (Node child in container.GetChildren()) {
			child.QueueFree();
		}
	}

	private void ListParts(GameData gameData, Player player, List<Building> parts, HashSet<int> built) {
		Clear(_parts);
		_parts.AddChild(MakeLabel(Tr("Spaceship Parts"), 22, Built));
		_parts.AddChild(MakeLabel(TrFormat("{0} of {1} built", SpaceRace.PartsBuilt(player, gameData), SpaceRace.PartsNeeded(gameData)), 18, Built));

		string note = null;
		if (!SpaceRace.Enabled(gameData)) {
			note = Tr("This game does not allow a space race victory.");
		} else if (parts.Count > 0 && built.Count == parts.Count) {
			note = Tr("Our spaceship has been launched!");
		} else if (!player.OwnsBuilding(b => b.HasWonderFlag(SaveBuilding.WonderFlag.BuildSpaceshipParts))) {
			Building apollo = gameData.Buildings.Find(b => b.HasWonderFlag(SaveBuilding.WonderFlag.BuildSpaceshipParts));
			if (apollo != null) {
				note = TrFormat("Requires: {0}", Tr(apollo.name));
			}
		}
		if (note != null) {
			_parts.AddChild(MakeLabel(note, 16, Missing));
		}

		_parts.AddChild(new Control { CustomMinimumSize = new Vector2(0, 6) });
		foreach (Building part in parts) {
			bool have = built.Contains(part.spaceshipPart.Value);
			int required = SpaceRace.Required(gameData.rules, part);
			string quantity = required > 1 ? $" ({SpaceRace.Built(player, part)}/{required})" : "";
			_parts.AddChild(MakeLabel((have ? "+ " : "- ") + Tr(part.name) + quantity, 16, have ? Built : Missing));
		}
	}

	private void ListRivals(GameData gameData, Player player, int needed) {
		Clear(_rivals);
		List<(Player rival, int parts)> racing = gameData.GetKnownRivals(player)
			.Select(r => (r, SpaceRace.PartsBuilt(r, gameData)))
			.Where(r => r.Item2 > 0)
			.OrderByDescending(r => r.Item2)
			.ToList();
		if (racing.Count == 0) {
			return;
		}
		_rivals.AddChild(MakeLabel(Tr("Rival Spaceships"), 20, Built));
		foreach ((Player rival, int parts) in racing) {
			_rivals.AddChild(MakeLabel(TrFormat("{0}: {1} of {2}", TrName(rival.civilization.name), parts, needed), 16, Built));
		}
	}
}
