using System.Linq;
using C7Engine;
using C7GameData;
using C7GameData.Save;
using EngineTests.Utils;
using Xunit;

namespace EngineTests.GameData;

// Civ3's outposts, which lift the fog of war for their owner, and radar
// towers, which make the owner's units nearby fight 25% better.
public class InstallationsTest : IClassFixture<SaveGameFixture>, System.IDisposable {
	private readonly SaveGameFixture fixture;
	private readonly C7GameData.GameData gameData;
	private readonly Player human;
	private readonly Player rival;
	private readonly City home;

	public InstallationsTest(SaveGameFixture fixture) {
		this.fixture = fixture;
		EngineStorage.animationsEnabled = false;
		EngineStorage.messagesToUI.Clear();
		gameData = fixture.saveGame.Clone().ToGameData(fixture.behaviors);
		EngineStorage.InitializeGameDataForTests(gameData);
		human = gameData.players.First(p => p.isHuman);
		rival = gameData.players.First(p => !p.isHuman && !p.isBarbarians);
		human.EnsureRelationshipExists(rival);
		rival.EnsureRelationshipExists(human);
		home = CityInteractions.BuildCity(FreeLand(), human, "Lookout");
	}

	public void Dispose() {
		EngineStorage.messagesToUI.Clear();
	}

	private Tile FreeLand() {
		return gameData.map.tiles.First(t => t.IsLand() && t.IsAllowCities() && !t.HasCity() && t.unitsOnTile.Count == 0
			&& t.GetTilesWithinRankDistance(6).All(n => Tile.IsTileValid(n) && !n.HasCity() && n.owningCity == null && n.unitsOnTile.Count == 0));
	}

	private Terraform Outpost => gameData.Terraforms.Find(t => t.Name == "Outpost");
	private Terraform RadarTower => gameData.Terraforms.Find(t => t.Name == "Radar Tower");

	private UnitPrototype Proto(string name) => gameData.unitPrototypes.Find(u => u.name == name);

	private MapUnit Spawn(Player owner, string name, Tile tile) {
		gameData.SpawnUnit(owner, Proto(name), tile);
		MapUnit unit = owner.units.Last();
		unit.OnBeginTurn();
		return unit;
	}

	private void Learn(Player player, string tech) {
		player.knownTechs.Add(gameData.techs.Find(t => t.Name == tech).id);
	}

	// A bare land square of nobody's at the distance from our city.
	private Tile Neutral(int distance, TerrainType terrain = null) {
		Tile tile = gameData.map.tiles.First(t => t.IsLand() && !t.HasCity() && t.unitsOnTile.Count == 0
			&& t.DistanceTo(home.location) == distance && t.OwningPlayer() == null && !t.overlays.GetImprovements().Any());
		if (terrain != null) {
			tile.overlayTerrainType = terrain;
		}
		return tile;
	}

	private TerrainType Terrain(string key) => gameData.terrainTypes.Find(t => t.Key == key);

	private MapUnit Build(Terraform terraform, Tile site, Player owner = null) {
		MapUnit worker = Spawn(owner ?? human, "Worker", site);
		Assert.True(worker.CanPerformTerraformAction(terraform));
		worker.WorkerJob = terraform;
		site.FinishWorkerJob(terraform);
		return worker;
	}

	[Fact]
	public void ForeignRadarCannotExtendOurSightInASharedStack() {
		var site = FreeLand();
		Spawn(human, "Warrior", site);
		var ordinary = human.tileKnowledge.GetTilesVisibleToUnit(site);
		var distant = site.GetTilesWithinTileSquare(gameData.rules.RadarTileVisibility)
			.First(t => Tile.IsTileValid(t) && !ordinary.Contains(t));
		Spawn(rival, "Spearman", site).unitType.hasRadar = true;
		Assert.DoesNotContain(distant, human.tileKnowledge.GetTilesVisibleToUnit(site));
		Assert.Contains(distant, rival.tileKnowledge.GetTilesVisibleToUnit(site));
		Spawn(human, "Spearman", site);
		Assert.Contains(distant, human.tileKnowledge.GetTilesVisibleToUnit(site));
	}

	[Fact]
	public void IpadOverlappingBordersKeepDiscoveryOrderAndRadarSight() {
		var reference = new TileKnowledge(human);
		var batched = new TileKnowledge(human);
		var seen = new System.Collections.Generic.HashSet<Tile>();
		Spawn(human, "Warrior", home.location).unitType.hasRadar = true;
		var claims = home.GetTilesWithinBorders();
		foreach (var tile in claims.Concat(claims.AsEnumerable().Reverse())) {
			reference.AddTileToKnown(tile, false);
			batched.ObserveBorder(tile, seen);
		}
		Assert.Equal(reference.knownTiles.ToList(), batched.knownTiles.ToList());
		Assert.Equal(reference.borderTiles.ToList(), batched.borderTiles.ToList());
		Assert.Equal(reference.KnownTerrainImprovements.Keys.ToList(), batched.KnownTerrainImprovements.Keys.ToList());
		foreach (var (id, improvements) in reference.KnownTerrainImprovements)
			Assert.Equal(improvements.ToList(), batched.KnownTerrainImprovements[id].ToList());
	}

	[Fact]
	public void IPadMovesShareSightScansButDiscoverTilesAndRefreshOnDemand() {
		var sight = rival.tileKnowledge;
		var first = Neutral(6);
		var second = Neutral(8);
		var third = Neutral(10);
		var scout = Spawn(rival, "Warrior", first);
		sight.knownTiles.Clear();
		sight.RecomputeActiveTiles();
		var original = sight.activeTiles;

		void MoveTo(Tile target) {
			scout.location.unitsOnTile.Remove(scout);
			scout.location = target;
			target.unitsOnTile.Add(scout);
			sight.AddTileToKnown(target, true);
		}

		using (sight.BatchAiMoves()) {
			sight.AddTileToKnown(first, true);
			Assert.True(sight.isTileKnown(first));
			Assert.DoesNotContain(first, original);
			Assert.True(sight.isActiveTile(first));
			Assert.Contains(first, original);
			MoveTo(second);
			Assert.Contains(second, sight.activeTiles);
			MoveTo(third);
			Assert.True(sight.isTileKnown(third));
		}
		Assert.Contains(third, original);
		var afterMoves = original.ToList();
		sight.RecomputeActiveTiles();
		Assert.Equal(afterMoves, sight.activeTiles.ToList());
	}

	[Fact]
	public void IpadSightPreservesTileOrderAcrossReconRadarAndOutpostLoss() {
		Learn(human, "Masonry");
		var site = Neutral(4, Terrain("grassland"));
		Build(Outpost, site);
		var scout = Spawn(human, "Warrior", Neutral(6));
		Spawn(rival, "Warrior", Neutral(7));
		var sight = human.tileKnowledge;
		sight.knownTiles.UnionWith(gameData.map.tiles);
		void Compare() {
			var expected = sight.reconTiles.Concat(sight.knownTiles.SelectMany(sight.GetTilesVisibleFrom)).Distinct().ToList();
			sight.RecomputeActiveTiles();
			Assert.Equal(expected, sight.activeTiles.ToList());
		}
		Compare();
		scout.unitType.hasRadar = true;
		sight.RevealByAir([Neutral(9)]);
		Compare();
		sight.EndRecon();
		site.outpostOwner = rival.id;
		scout.location.unitsOnTile.Remove(scout);
		Compare();
	}

	[Fact]
	public void TheRulesComeFromTheBiq() {
		Assert.Contains(Outpost, Proto("Worker").terraformActions);
		Assert.Contains(RadarTower, Proto("Worker").terraformActions);
		Assert.Equal("Masonry", gameData.techs.Find(t => t.id == Outpost.RequiredTech).Name);
		Assert.Equal("Advanced Flight", gameData.techs.Find(t => t.id == RadarTower.RequiredTech).Name);
		Assert.Equal(1, Outpost.TurnsToComplete);
		Assert.True(Outpost.BuildsOutpost());
		Assert.True(RadarTower.BuildsRadarTower());
		Assert.True(Terrain("marsh").allowOutposts);
		Assert.False(Terrain("marsh").allowRadarTowers);
		Assert.False(Terrain("marsh").allowAirfields);
		Assert.False(Terrain("volcano").allowOutposts);
		Assert.True(Terrain("mountains").allowRadarTowers);
		Assert.Contains(gameData.terrainImprovements, i => i.key == Tile.TileOverlays.OUTPOST && i.layer == TerrainImprovement.Layer.Holdings);
		Assert.Contains(gameData.terrainImprovements, i => i.key == Tile.TileOverlays.RADAR_TOWER && i.layer == TerrainImprovement.Layer.Holdings);
	}

	[Fact]
	public void AWorkerIsUsedUpInAnOutpost() {
		Tile site = Neutral(4);
		MapUnit worker = Spawn(human, "Worker", site);
		human.knownTechs.Remove(Outpost.RequiredTech);
		Assert.False(worker.CanPerformTerraformAction(Outpost));

		Learn(human, "Masonry");
		Assert.True(worker.CanPerformTerraformAction(Outpost));
		worker.WorkerJob = Outpost;
		site.FinishWorkerJob(Outpost);

		Assert.True(site.IsOutpostOf(human));
		Assert.Equal(0, site.unitsOnTile.Count(u => u.unitType.isWorker));
	}

	[Fact]
	public void OnlyOnOpenGroundOfOursOrNobodys() {
		Learn(human, "Masonry");
		Learn(human, "Advanced Flight");
		Tile site = Neutral(4, Terrain("grassland"));
		MapUnit worker = Spawn(human, "Worker", site);

		site.overlays.Add(gameData.terrainImprovements.Find(i => i.key == "road"));
		site.overlays.Add(gameData.terrainImprovements.Find(i => i.key == "mine"));
		Assert.True(worker.CanPerformTerraformAction(Outpost));
		Assert.True(worker.CanPerformTerraformAction(RadarTower));

		site.overlays.Add(gameData.terrainImprovements.Find(i => i.key == "fortress"));
		Assert.False(worker.CanPerformTerraformAction(Outpost));
		site.overlays.Remove(gameData.terrainImprovements.Find(i => i.key == "fortress"));

		site.overlayTerrainType = Terrain("marsh");
		Assert.True(worker.CanPerformTerraformAction(Outpost));
		Assert.False(worker.CanPerformTerraformAction(RadarTower));
		site.overlayTerrainType = Terrain("grassland");

		site.owningCity = home;
		Assert.True(worker.CanPerformTerraformAction(Outpost));

		City theirs = CityInteractions.BuildCity(Neutral(12), rival, "Theirs");
		site.owningCity = theirs;
		Assert.False(worker.CanPerformTerraformAction(Outpost));
		Assert.False(worker.CanPerformTerraformAction(RadarTower));
	}

	[Fact]
	public void AnOutpostSeesFartherFromHigherGround() {
		Assert.Equal(2, Installations.OutpostSight(Neutral(4, Terrain("grassland"))));
		Assert.Equal(3, Installations.OutpostSight(Neutral(5, Terrain("hills"))));
		Assert.Equal(4, Installations.OutpostSight(Neutral(6, Terrain("mountains"))));
	}

	[Fact]
	public void AnOutpostLiftsTheFogForItsOwner() {
		Learn(human, "Masonry");
		Tile site = Neutral(5, Terrain("hills"));
		Tile far = site.GetTilesWithinTileSquare(3).First(t => Tile.IsTileValid(t) && t.DistanceTo(site) == 3);
		Assert.False(human.tileKnowledge.isActiveTile(far));

		Build(Outpost, site);

		Assert.True(human.tileKnowledge.isTileKnown(far));
		Assert.True(human.tileKnowledge.isActiveTile(far));
		rival.tileKnowledge.RecomputeActiveTiles();
		Assert.False(rival.tileKnowledge.isActiveTile(far));

		Installations.Remove(gameData, site);
		Assert.False(human.tileKnowledge.isActiveTile(far));
		Assert.True(human.tileKnowledge.isTileKnown(far));
	}

	[Fact]
	public void ARadarTowerHelpsOurUnitsNearIt() {
		Learn(human, "Advanced Flight");
		Tile site = Neutral(5, Terrain("grassland"));
		Build(RadarTower, site);
		Assert.True(site.IsRadarTowerOf(human));

		Tile near = site.GetTilesWithinTileSquare(2).First(t => Tile.IsTileValid(t) && t != site && t.IsLand());
		Tile far = gameData.map.tiles.First(t => t.IsLand() && t.DistanceTo(site) > 4);
		MapUnit ours = Spawn(human, "Warrior", near);
		MapUnit outside = Spawn(human, "Warrior", far);
		MapUnit theirs = Spawn(rival, "Warrior", near);

		Assert.Contains(Installations.RadarTowerBonus, ours.ListStrengthBonusesVersus(theirs, CombatRole.Attack, null));
		Assert.Contains(Installations.RadarTowerBonus, ours.ListStrengthBonusesVersus(theirs, CombatRole.Defense, null));
		Assert.DoesNotContain(Installations.RadarTowerBonus, outside.ListStrengthBonusesVersus(theirs, CombatRole.Attack, null));
		Assert.DoesNotContain(Installations.RadarTowerBonus, theirs.ListStrengthBonusesVersus(ours, CombatRole.Attack, null));

		// An actual attack uses the target's radar coverage.
		MapUnit distantEnemy = Spawn(rival, "Warrior", far);
		Assert.Contains(Installations.RadarTowerBonus, outside.ListStrengthBonusesVersus(theirs, CombatRole.Attack, far.DirectionTo(near)));
		Assert.DoesNotContain(Installations.RadarTowerBonus, ours.ListStrengthBonusesVersus(distantEnemy, CombatRole.Attack, near.DirectionTo(far)));

		// A second tower adds nothing.
		Tile second = near.neighbors.Values.First(t => Tile.IsTileValid(t) && t.IsLand() && t.OwningPlayer() == null
			&& t.unitsOnTile.Count == 0 && !t.overlays.GetImprovements().Any() && t != site);
		Build(RadarTower, second);
		Assert.Single(ours.ListStrengthBonusesVersus(theirs, CombatRole.Attack, null), b => b.Equals(Installations.RadarTowerBonus));
	}

	[Fact]
	public void TheyAreDestroyedInSomeoneElsesTerritory() {
		Learn(human, "Masonry");
		Learn(human, "Advanced Flight");
		Tile outpost = Neutral(4, Terrain("grassland"));
		Build(Outpost, outpost);
		Tile tower = Neutral(5, Terrain("grassland"));
		Build(RadarTower, tower);

		outpost.owningCity = home;
		Installations.DoTurn(gameData);
		Assert.True(outpost.HasOutpost);

		City theirs = CityInteractions.BuildCity(Neutral(12), rival, "Theirs");
		outpost.owningCity = theirs;
		tower.owningCity = theirs;
		Installations.DoTurn(gameData);

		Assert.False(outpost.HasOutpost);
		Assert.Null(outpost.outpostOwner);
		Assert.False(tower.HasRadarTower);
		Assert.Null(tower.radarTowerOwner);
	}

	[Fact]
	public void TheyGoWithTheirOwner() {
		Learn(human, "Masonry");
		Tile site = Neutral(4);
		Build(Outpost, site);

		Installations.RemoveAllOf(gameData, rival);
		Assert.True(site.HasOutpost);
		Installations.RemoveAllOf(gameData, human);
		Assert.False(site.HasOutpost);
	}

	[Fact]
	public void OnlyTheOwnerOrAnEnemyPillagesThem() {
		Learn(human, "Masonry");
		Tile site = Neutral(4, Terrain("grassland"));
		Build(Outpost, site);

		MapUnit theirs = Spawn(rival, "Warrior", site);
		Assert.False(theirs.CanPillage());

		PlayerRelationship.DeclareWar(rival, human, false, gameData.turn, gameData.turn);
		Assert.True(theirs.Pillage());

		Assert.False(site.HasOutpost);
		Assert.Null(site.outpostOwner);
	}

	[Fact]
	public void TheyAreSaved() {
		Learn(human, "Masonry");
		Learn(human, "Advanced Flight");
		Tile outpost = Neutral(4);
		Build(Outpost, outpost);
		Tile tower = Neutral(5);
		Build(RadarTower, tower);

		C7GameData.GameData loaded = SaveGame.FromGameData(gameData).ToGameData(fixture.behaviors);

		Tile o = loaded.map.tileAt(outpost.XCoordinate, outpost.YCoordinate);
		Tile r = loaded.map.tileAt(tower.XCoordinate, tower.YCoordinate);
		Assert.Equal(human.id, o.outpostOwner);
		Assert.True(o.HasOutpost);
		Assert.Equal(human.id, r.radarTowerOwner);
		Assert.True(r.HasRadarTower);
	}
}
