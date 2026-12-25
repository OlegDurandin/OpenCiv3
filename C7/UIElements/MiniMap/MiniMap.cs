using System.Collections.Generic;
using Godot;
using C7GameData;
using Serilog;
using C7Engine;

[GlobalClass]
[Tool]
public partial class MiniMap : Control {
	private ILogger log = LogManager.ForContext<MiniMap>();

	private MapView mapView;

	private MiniMapFrame frame;
	private List<MiniMapLayer> layers;
	private MiniMapControls controls;
	private TouchMiniMap cache;
	private Image terrain, composite;
	private MapView.VisibleRegion lastRegion;
	private Vector2 lastViewport;

	public MiniMap(MapView mapView) {
		this.mapView = mapView;
	}

	public override void _EnterTree() {
		if (TouchUI.Enabled) cache = new();
	}

	public override void _Ready() {
		frame = new MiniMapFrame(mapView);
		AddChild(frame);

		layers = new List<MiniMapLayer>
		{
			new BaseLandMiniLayer(),
			new TerrainMiniLayer(),
			new PlayerColorMiniLayer(),
			new CityMiniLayer(),
			new WaterMiniLayer(),
			new FogOfWarMiniLayer()
		};

		controls = new MiniMapControls();
		AddChild(controls);
		if (TouchUI.Enabled) {
			AddChild(new TouchRosterButton(mapView.game));
			AddChild(new TouchRosterButton(mapView.game, cities: true));
			AddChild(new TouchRosterButton(mapView.game, atlas: true));
		}

		MouseFilter = MouseFilterEnum.Pass;
	}

	// TODO: Enable/disable via INI
	// TODO: Dynamic colours
	// TODO: Configurable colours
	// TODO: Resizing minimap
	// TODO: Configurable size via INI (absolute/relative)

	public override void _Process(double delta) {
		if (cache != null) {
			UpdateTouchMap(EngineStorage.gameData, delta);
			return;
		}
		frame.SetViewportPosition();

		EngineStorage.ReadGameData((GameData gD) => {
			var map = gD.map;

			var mapImage = Image.CreateEmpty(map.numTilesWide, map.numTilesTall / 2, true, Image.Format.Rgba8);

			// Configure layers
			foreach (var layer in layers)
				layer.Configure(gD);

			// Draw tiles as pixels, layer at a time
			foreach (var t in map.tiles) {
				var (x, y) = ComputeIsoCoordinates(t);
				foreach (var layer in layers)
					layer.DrawTile(mapImage, t, x, y);
			}

			// Draw the viewport bounds as a rectangle
			if (mapView != null) {
				var vr = mapView.getVisibleRegion();
				controls.DrawBounds(mapImage, map, vr);
			}

			// Render the image
			frame.RenderImage(mapImage);
		});
	}

	private void UpdateTouchMap(GameData data, double delta) {
		var viewport = GetViewportRect().Size;
		if (viewport != lastViewport) {
			frame.SetViewportPosition();
			lastViewport = viewport;
		}
		var map = data.map;
		bool dirty = terrain == null;
		if (dirty) {
			terrain = Image.CreateEmpty(map.numTilesWide, map.numTilesTall / 2, false, Image.Format.Rgba8);
			terrain.Fill(Colors.Black);
			composite = Image.CreateEmpty(terrain.GetWidth(), terrain.GetHeight(), false, Image.Format.Rgba8);
		}
		if (cache.NeedsScan(data, delta)) {
			var knowledge = data.GetFirstHumanPlayer().tileKnowledge;
			foreach (var layer in layers) layer.Configure(data);
			for (int i = 0; i < map.tiles.Count; ++i) {
				var tile = map.tiles[i];
				if (!cache.Changed(i, tile, knowledge)) continue;
				var (x, y) = ComputeIsoCoordinates(tile);
				foreach (var layer in layers) layer.DrawTile(terrain, tile, x, y);
				dirty = true;
			}
		}

		var vr = mapView.getVisibleRegion();
		if (!dirty && vr.upperLeftX == lastRegion.upperLeftX && vr.upperLeftY == lastRegion.upperLeftY
				&& vr.lowerRightX == lastRegion.lowerRightX && vr.lowerRightY == lastRegion.lowerRightY) return;
		lastRegion = vr;
		composite.BlitRect(terrain, new Rect2I(Vector2I.Zero, terrain.GetSize()), Vector2I.Zero);
		controls.DrawBounds(composite, map, vr);
		frame.RenderImage(composite);
	}

	public override void _ExitTree() {
		terrain?.Dispose();
		composite?.Dispose();
		terrain = composite = null;
		cache = null;
	}

	private (int x, int y) ComputeIsoCoordinates(Tile tile) {
		// Isometric tile dimensions - wider than tall for rhombus shape
		var x = tile.XCoordinate;
		var y = tile.YCoordinate / 2;
		return (x, y);
	}
}
