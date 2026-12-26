using C7Engine;
using C7GameData;
using Godot;
using System.Linq;
using System.Collections.Generic;
using static Localization;

public partial class CityScreen {
	private Timer residentHold;
	private TouchCitizen resident;
	private Label transferHint;
	private Line2D transferOutline;

	private void BeginResidentHold(Vector2 point) {
		if (productionMenu.Visible || lastInspectedCity == null) return;
		var tile = mapView.tileOnScreenAt(EngineStorage.gameData.map, point);
		resident = TouchCitizen.Pick(mapView.game.controller, lastInspectedCity, tile);
		if (resident == null) return;
		if (residentHold == null) {
			residentHold = new Timer { OneShot = true, WaitTime = 0.34 };
			AddChild(residentHold);
			transferHint = new Label {
				MouseFilter = MouseFilterEnum.Ignore, HorizontalAlignment = HorizontalAlignment.Center,
				VerticalAlignment = VerticalAlignment.Center, Visible = false, Position = new(228, 98),
				Size = new(568, 46), ClipText = true
			};
			var panel = TemporaryPopup.InfoStyleBox();
			panel.BgColor = new("fff1cd");
			panel.BorderColor = new("796337");
			panel.SetBorderWidthAll(2);
			panel.SetCornerRadiusAll(5);
			transferHint.AddThemeStyleboxOverride("normal", panel);
			transferHint.AddThemeColorOverride("font_color", new Color("362311"));
			background.AddChild(transferHint);
			transferOutline = new Line2D { Width = 4, Closed = true, Visible = false };
			background.AddChild(transferOutline);
			residentHold.Timeout += () => {
				if (resident == null || !IsVisibleInTree() || productionMenu.Visible || mapView.game.HasOtherModal()
						|| !gesture.HoldResident()) return;
				transferHint.Show();
				PreviewResident(resident.From);
			};
		}
		residentHold.Start();
	}

	private void PreviewResident(Tile tile) {
		if (!Tile.IsTileValid(tile)) tile = resident.From;
		var city = resident.City;
		var source = resident.From;
		bool valid = resident.Allows(mapView.game.controller, tile);
		transferHint.AddThemeColorOverride("font_color", new Color("362311"));
		transferOutline.DefaultColor = new Color(valid ? "55ffb0" : tile == source ? "ffda67" : "ff7055");
		Vector2 center = background.MakeCanvasPositionLocal(mapView.screenLocationOfTileAbsolute(tile));
		var x = new Vector2(mapView.scaledCellSize.X, 0);
		var y = new Vector2(0, mapView.scaledCellSize.Y);
		transferOutline.Points = [center - x, center - y, center + x, center + y];
		transferOutline.Show();
		if (!valid) {
			transferHint.Text = tile == source ? Tr("Drag to a free tile to reassign this citizen.") : Tr("Cannot work this tile. Release to cancel.");
			return;
		}
		string Change(int before, int after) => $"{before} → {after}";
		int food = source.FoodYield(city).yield;
		int nextFood = tile.FoodYield(city).yield;
		bool deficit = city.FoodGrowthPerTurn() + nextFood - food < 0;
		if (deficit) transferHint.AddThemeColorOverride("font_color", new Color("922d16"));
		transferHint.Text = (deficit ? Tr("Starving!") + "    " : "") + TrFormat("Food: {0}", Change(food, nextFood))
			+ "    " + TrFormat("Shields: {0}", Change(source.ProductionYield(city).yield, tile.ProductionYield(city).yield))
			+ "    " + TrFormat("Commerce: {0}", Change(source.CommerceYield(city).yield, tile.CommerceYield(city).yield));
	}

	private void EndResidentHold() {
		residentHold?.Stop();
		transferHint?.Hide();
		transferOutline?.Hide();
		resident = null;
	}

	private void CancelCityGesture() {
		gesture.Cancel();
		EndResidentHold();
	}

	private ScrollContainer portraitStrip;
	private City portraitCity;

	private void FitPortraits() {
		if (portraitStrip == null) return;
		float right = productionMenu.Visible ? productionMenu.Position.X : background.Texture.GetWidth();
		float width = Mathf.Min(portraitStrip.GetChild<Control>(0).GetCombinedMinimumSize().X, right - 28);
		portraitStrip.Size = new(width, 70);
		portraitStrip.Position = new((right - width) / 2, POP_HEAD_OFFSET_Y);
	}

	private void RenderPortraits(City city) {
		int offset = 0;
		if (portraitStrip != null) {
			if (portraitCity == city) offset = portraitStrip.ScrollHorizontal;
			background.RemoveChild(portraitStrip);
			portraitStrip.QueueFree();
		}
		portraitCity = city;
		portraitStrip = new ScrollContainer {
			VerticalScrollMode = ScrollContainer.ScrollMode.Disabled,
			HorizontalScrollMode = ScrollContainer.ScrollMode.Auto, ScrollDeadzone = 8
		};
		background.AddChild(portraitStrip);
		var row = new HBoxContainer { MouseFilter = MouseFilterEnum.Pass };
		row.AddThemeConstantOverride("separation", 4);
		portraitStrip.AddChild(row);
		int Group(CityResident r) => r.isResisting ? 3 : !r.IsLaborer ? 4 :
			r.mood == CityResident.Mood.Happy ? 0 : r.mood == CityResident.Mood.Content ? 1 : 2;
		int previous = -1;
		foreach (var person in city.residents.OrderBy(Group)) {
			int group = Group(person);
			if (previous >= 0 && previous != group)
				row.AddChild(new Control { CustomMinimumSize = new(12, 0), MouseFilter = MouseFilterEnum.Ignore });
			previous = group;
			var head = new TextureButton {
				TextureNormal = PopHead.GetTexture(person, city.owner.EraIndex()), CustomMinimumSize = new(48, 52),
				MouseFilter = MouseFilterEnum.Pass, FocusMode = FocusModeEnum.None, Disabled = city.owner != mapView.game.controller
			};
			row.AddChild(head);
			head.Pressed += () => OpenCitizen(city, person);
			if (person.citizenType.IsDefaultCitizen) continue;
			int x = 0;
			foreach (var (effect, count) in GetSpecialistEffectInfo(person)) {
				if (!effectIcons.TryGetValue(effect, out var texture)) continue;
				for (int n = 0; n < count && x <= 32; n++, x += 10)
					CityArt.Picture(head, texture, new(x, 34), new(16, 16));
			}
		}
		FitPortraits();
		if (offset > 0) portraitStrip.SetDeferred(ScrollContainer.PropertyName.ScrollHorizontal, offset);
	}

	private void OpenCitizen(City city, CityResident person) {
		if (cityMenu != null || garrisonMenu != null || !CanCommandGarrison(city) || !city.residents.Contains(person)) return;
		CancelCityGesture();
		CloseProductionMenu();
		cityMenu = new CitizenMenu(mapView.game, city, person, apply => {
			if (!CanCommandGarrison(city)) return;
			EngineStorage.ReadGameData(data => {
				if (apply(data)) RefreshCity(data, city);
			});
		});
		cityMenu.TreeExiting += () => cityMenu = null;
		cityMenu.Open(new Vector2(18, 110));
	}

	private partial class CitizenMenu : RightClickMenu {
		internal CitizenMenu(Game game, City city, CityResident person,
				System.Action<System.Func<GameData, bool>> commit) : base(game, pinActions: true) {
			var owner = game.controller;
			var choice = new TouchCitizen(city, person, person.tileWorked);
			Button Row(string text, System.Action action = null) {
				var button = AddItem(text, action);
				button.CustomMinimumSize = new(460, 50);
				button.MouseFilter = MouseFilterEnum.Pass;
				button.AutowrapMode = TextServer.AutowrapMode.WordSmart;
				button.AddThemeFontSizeOverride("font_size", 16);
				if (action == null) {
					button.Disabled = true;
					button.AddThemeStyleboxOverride("disabled", button.GetThemeStylebox("normal"));
					button.AddThemeColorOverride("font_disabled_color", new("155635"));
				}
				return button;
			}
			void Select(System.Func<GameData, bool> apply) {
				CloseAndDelete();
				commit(apply);
			}
			string job = person.isResisting ? Tr("Resistance") : TrName(person.citizenType.SingularName);
			string civ = TrName((person.nationality ?? owner.civilization).name);
			Row($"{city.name}  ·  {civ}  ·  {job}");
			AddItem(Tr("Close"), CloseAndDelete, parent: fixedActions).CustomMinimumSize = new(0, 48);
			if (person.isResisting) {
				Row(Tr("Resisting citizens cannot work."));
				return;
			}
			string Yield(Tile tile) => TrFormat("Food {0} · Shields {1} · Trade {2}", tile.FoodYield(city).yield,
				tile.ProductionYield(city).yield, tile.CommerceYield(city).yield);
			if (Tile.IsTileValid(choice.From)) {
				Row(Yield(choice.From));
				if (city.FoodGrowthPerTurn() - choice.From.FoodYield(city).yield < 0)
					Row(Tr("Changing to a specialist will cause a food deficit.")).AddThemeColorOverride("font_disabled_color", new("982610"));
			}
			foreach (var type in owner.GetKnownSpecialists(EngineStorage.gameData)) {
				var effects = new List<string>();
				if (type.Research != 0) effects.Add(TrFormat("Science +{0}", type.Research));
				if (type.Taxes != 0) effects.Add(TrFormat("Gold +{0}", type.Taxes));
				if (type.Luxuries != 0) effects.Add(TrFormat("Happiness +{0}", type.Luxuries));
				if (type.Corruption != 0) effects.Add(TrFormat("Corruption and waste −{0}", type.Corruption));
				if (type.Construction != 0) effects.Add(TrFormat("Building shields +{0}", type.Construction));
				string label = TrName(type.SingularName) + "   " + string.Join(" · ", effects);
				if (type == person.citizenType) Row("✓  " + label);
				else Row(label, () => Select(data => choice.Specialize(data, owner, type)));
			}
			if (person.IsLaborer) return;
			AddTreeSeparator();
			Row(Tr("Work a free tile"));
			var tiles = city.GetWorkableTiles().Where(t => t.personWorkingTile == null)
				.OrderByDescending(t => t.FoodYield(city).yield).ThenByDescending(t => t.ProductionYield(city).yield).ToList();
			if (tiles.Count == 0) Row(Tr("No free tiles"));
			foreach (var tile in tiles)
				Row($"({tile.XCoordinate}, {tile.YCoordinate})   {Yield(tile)}", () => Select(data => choice.Move(data, owner, tile)));
		}
	}
}
