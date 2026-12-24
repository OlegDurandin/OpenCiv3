using C7GameData;
using C7GameData.Save;
using Xunit;
using static C7GameData.Tile.TileOverlays;

namespace EngineTests.GameData;

public class Civ3ImportTest {
	[Theory]
	[InlineData(COLONY)]
	[InlineData(AIRFIELD)]
	[InlineData(RADAR_TOWER)]
	[InlineData(OUTPOST)]
	public void OwnedInstallationSurvivesConversionToMapTile(string key) {
		var player = new SavePlayer { id = new ID("player", 2) };
		var tile = new SaveTile { X = 2, Y = 4 };
		ImportCiv3.AddHolding(tile, new() { [(2, 4)] = (key, 1) }, false, false, [new SavePlayer(), player]);
		var mapTile = tile.ToTile([], [], [new TerrainImprovement(key, TerrainImprovement.Layer.Holdings)]);
		Assert.Equal(key, Assert.Single(mapTile.overlays.GetImprovements()).key);
		Assert.Equal(player.id, mapTile.HoldingsOwner());
	}

	[Fact]
	public void BarricadeSupersedesFortressOnTheSameTile() {
		var tile = new SaveTile();
		ImportCiv3.AddHolding(tile, new(), true, true, []);
		Assert.Equal(BARRICADE, Assert.Single(tile.overlays));
	}
}
