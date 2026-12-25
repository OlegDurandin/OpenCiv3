using C7Engine;
using C7GameData;
using Godot;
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
}
