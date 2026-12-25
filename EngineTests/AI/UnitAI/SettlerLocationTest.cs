using System;
using C7Engine;
using C7GameData;
using C7GameData.AIData;
using C7GameData.Save;
using EngineTests.Utils;
using System.Collections.Generic;
using System.Linq;
using Xunit;

namespace EngineTests.AI.UnitAI {
	public sealed class SettlerLocationAITests : MapBase {
		private Tile MakeDesertTileWithDefaultYield() {
			Tile tile = MakeDesertTile();
			tile.overlayTerrainType.baseFoodProduction = 0;
			tile.overlayTerrainType.baseShieldProduction = 1;
			tile.overlayTerrainType.baseCommerceProduction = 0;
			return tile;
		}
		private Tile MakeFloodPlainTileWithDefaultYield() {
			Tile tile = MakeFloodPlainTile();
			tile.overlayTerrainType.baseFoodProduction = 3;
			tile.overlayTerrainType.baseShieldProduction = 0;
			tile.overlayTerrainType.baseCommerceProduction = 0;
			return tile;
		}

		[Fact]
		public void FirstResidentCanOnlyWorkOneProductiveField() {
			InitilizeStartTile(MakeHillTile(), new TileLocation(56, 50));
			var north = AddNeighborsAndUpdateMap(startTile, MakeFloodPlainTileWithDefaultYield(), TileDirection.NORTH);
			var south = AddNeighborsAndUpdateMap(startTile, MakeFloodPlainTileWithDefaultYield(), TileDirection.SOUTH);
			InitPartialGameMap(80, 80, [startTile, north, south]);
			startTile.map = gameMap;
			var player = MakeTestPlayer([startTile]);
			float Score() => SettlerLocationAI.GetScoredSettlerCandidates(startTile, player)[startTile];
			float empty = Score();
			player.tileKnowledge.knownTiles.Add(north);
			float one = Score();
			player.tileKnowledge.knownTiles.Add(south);
			float two = Score();
			Assert.True(two > one);
			Assert.True(one - empty > two - one);
		}

		[Fact]
		public void HiddenForeignAndAlreadyWorkedFieldsDoNotInflateTheSite() {
			InitilizeStartTile(MakeHillTile(), new TileLocation(56, 50));
			var field = AddNeighborsAndUpdateMap(startTile, MakeFloodPlainTileWithDefaultYield(), TileDirection.NORTH);
			InitPartialGameMap(80, 80, [startTile, field]);
			startTile.map = gameMap;
			var player = MakeTestPlayer([startTile]);
			float Score() => SettlerLocationAI.GetScoredSettlerCandidates(startTile, player)[startTile];
			float baseline = Score();
			player.tileKnowledge.knownTiles.Add(field);
			Assert.True(Score() > baseline);
			field.personWorkingTile = new CityResident();
			Assert.Equal(baseline, Score());
			field.personWorkingTile = null;
			field.owningCity = new City { owner = new Player() };
			Assert.Equal(baseline, Score());
			startTile.owningCity = field.owningCity;
			Assert.Empty(SettlerLocationAI.GetScoredSettlerCandidates(startTile, player));
		}

		[Fact]
		private void HillsOverPlains() {
			// a single hill tile surrounded by desert
			InitilizeStartTile(MakeHillTile(), new TileLocation(56, 50));
			Tile hills = startTile;
			List<Tile> map = SurroundTile(hills, MakeDesertTile);

			// a single plains tile surrounded by desert
			InitilizeStartTile(MakePlainsTile(), new TileLocation(44, 50));
			Tile plains = startTile;
			map.AddRange(SurroundTile(plains, MakeDesertTile));

			// starting position at the midpoint between the two viable candidates
			InitilizeStartTile(MakeDesertTile(), new TileLocation(50, 50));
			Tile start = startTile;
			startTile.map = gameMap;

			// settler should choose the hill
			Player player = MakeTestPlayer(map);
			Tile chosenTile = SettlerLocationAI.FindSettlerLocation(start, player);
			Assert.Equal(hills, chosenTile);
		}
		[Fact]
		private void CoastalHillsOverInlandHills() {
			List<Tile> map = new();

			// a hill tile with a coast tile neighbor
			InitilizeStartTile(MakeHillTile(), new TileLocation(56, 50));
			Tile coastalHills = startTile;
			map.Add(coastalHills);
			map.Add(AddNeighborsAndUpdateMap(coastalHills, MakeCoastTile(), TileDirection.NORTH));
			map.Add(AddNeighborsAndUpdateMap(coastalHills, MakeDesertTile(), TileDirection.NORTHEAST));
			map.Add(AddNeighborsAndUpdateMap(coastalHills, MakeDesertTile(), TileDirection.EAST));
			map.Add(AddNeighborsAndUpdateMap(coastalHills, MakeDesertTile(), TileDirection.SOUTHEAST));
			map.Add(AddNeighborsAndUpdateMap(coastalHills, MakeDesertTile(), TileDirection.SOUTH));
			map.Add(AddNeighborsAndUpdateMap(coastalHills, MakeDesertTile(), TileDirection.SOUTHWEST));
			map.Add(AddNeighborsAndUpdateMap(coastalHills, MakeDesertTile(), TileDirection.WEST));
			map.Add(AddNeighborsAndUpdateMap(coastalHills, MakeDesertTile(), TileDirection.NORTHWEST));

			// a hill surrounded by desert
			InitilizeStartTile(MakeHillTile(), new TileLocation(44, 50));
			Tile inlandHills = startTile;
			map.AddRange(SurroundTile(inlandHills, MakeDesertTile));

			// starting position at the midpoint between the two viable candidates
			InitilizeStartTile(MakeDesertTile(), new TileLocation(50, 50));
			Tile start = startTile;
			startTile.map = gameMap;

			// settler should choose the coastal hill even when starting on the inland one a few tiles away
			Player player = MakeTestPlayer(map);
			Tile chosenTile = SettlerLocationAI.FindSettlerLocation(start, player);
			Assert.Equal(coastalHills, chosenTile);
		}
		[Fact]
		private void CloseOverFar() {
			List<Tile> map = new();

			// a single plains tile surrounded by desert
			// not a good settlement spot, but our settler is already on this tile
			InitilizeStartTile(MakePlainsTile(), new TileLocation(25, 25));
			Tile close = startTile;
			map.AddRange(SurroundTile(close, MakeDesertTileWithDefaultYield));

			// a hill tile surrounded by flood plains
			// high settlement score from yield but very far away
			InitilizeStartTile(MakeHillTile(), new TileLocation(200, 25));
			Tile far = startTile;
			map.AddRange(SurroundTile(far, MakeFloodPlainTileWithDefaultYield));

			InitPartialGameMap(250, 50, map);

			Player player = MakeTestPlayer(map);
			Tile chosenTile = SettlerLocationAI.FindSettlerLocation(close, player);
			Assert.Equal(close, chosenTile);
		}

		[Fact]
		private void NotAlreadyBeingSettled() {
			// just one hill tile
			InitilizeStartTile(MakeHillTile(), new TileLocation(50, 50));
			startTile.map = gameMap;

			List<Tile> map = new();
			map.Add(startTile);
			Player player = MakeTestPlayer(map);

			// with no other settlers in play, our test settler chooses the only available tile
			Tile chosenTile = SettlerLocationAI.FindSettlerLocation(startTile, player);
			Assert.Equal(startTile, chosenTile);

			// add a settler whose destination is the one known tile
			MapUnit settler = MakeLandUnit();
			settler.unitType.name = "Settler";
			settler.unitType.actions.Add(UnitAction.BuildCity);
			SettlerAIData data = new();
			data.destination = startTile;
			settler.currentAI = new SettlerAI(data);
			player.units.Add(settler);

			// now the test settler should have nowhere to go
			chosenTile = SettlerLocationAI.FindSettlerLocation(startTile, player);
			Assert.Equal(Tile.NONE, chosenTile);
		}
	}
}
