using C7GameData;

// There is one minimap pixel per world tile. Panning only changes the white
// frame. Scan for ownership / terrain changes at most twice a second while
// stationary, with immediate updates for discoveries and turn boundaries.
internal sealed class TouchMiniMap {
	private readonly record struct Pixel(TerrainType Terrain, Player Owner, bool Water, bool City);
	private Pixel[] pixels;
	private (int Turn, int Known, int Cities, bool Reveal) state;
	private double remaining;

	internal bool NeedsScan(GameData data, double delta) {
		var next = (data.turn, data.GetFirstHumanPlayer().tileKnowledge.knownTiles.Count, data.cities.Count, data.revealMap);
		remaining -= delta;
		if (pixels != null && state == next && remaining > 0) return false;
		remaining = 0.5;
		state = next;
		pixels ??= new Pixel[data.map.tiles.Count];
		return true;
	}

	internal bool Changed(int index, Tile tile, TileKnowledge knowledge) {
		Pixel next = state.Reveal || knowledge.isTileKnown(tile)
			? new(tile.overlayTerrainType, tile.OwningPlayer(), tile.IsWater(), tile.HasCity())
			: default;
		if (pixels[index] == next) return false;
		pixels[index] = next;
		return true;
	}
}
