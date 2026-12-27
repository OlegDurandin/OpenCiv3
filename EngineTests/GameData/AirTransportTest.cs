using System.Collections.Generic;
using System.Linq;
using C7Engine;
using C7Engine.AI.UnitAI;
using C7GameData;
using C7GameData.Save;
using EngineTests.Utils;
using Xunit;

namespace EngineTests.GameData;

// Airfields, airlifts and airdrops (manual pp.95, 103, 117, 208; Civilopedia
// GCON_Airfields), and the AI's recon flights and carriers.
public class AirTransportTest : IClassFixture<SaveGameFixture> {
	private readonly SaveGameFixture fixture;
	private readonly C7GameData.GameData gameData;
	private readonly Player human;
	private readonly Player enemy;
	private readonly City home;
	private readonly City other;

	public AirTransportTest(SaveGameFixture fixture) {
		this.fixture = fixture;
		EngineStorage.animationsEnabled = false;
		EngineStorage.messagesToUI.Clear();
		gameData = fixture.saveGame.Clone().ToGameData(fixture.behaviors);
		EngineStorage.InitializeGameDataForTests(gameData);
		human = gameData.players.First(p => p.isHuman);
		enemy = gameData.players.First(p => !p.isHuman && !p.isBarbarians);
		human.EnsureRelationshipExists(enemy);
		enemy.EnsureRelationshipExists(human);

		home = CityInteractions.BuildCity(FreeLand(t => true), human, "Homefield");
		other = CityInteractions.BuildCity(FreeLand(t => t.DistanceTo(home.location) >= 8), human, "Farfield");
		foreach (Tile t in gameData.map.tiles) {
			human.tileKnowledge.AddTileToKnown(t, recomputeActiveTiles: false);
		}
		human.tileKnowledge.RecomputeActiveTiles();
	}

	private Tile FreeLand(System.Func<Tile, bool> where) {
		return gameData.map.tiles.First(t => t.IsLand() && !t.HasCity() && t.unitsOnTile.Count == 0 && t.owningCity == null
			&& t.GetTilesWithinRankDistance(2).All(n => Tile.IsTileValid(n) && !n.HasCity() && n.owningCity == null)
			&& where(t));
	}

	private UnitPrototype Proto(string name) => gameData.unitPrototypes.Find(u => u.name == name);

	private MapUnit Spawn(Player owner, string unitName, Tile tile) {
		gameData.SpawnUnit(owner, Proto(unitName), tile);
		MapUnit unit = owner.units.Last();
		unit.hitPointsRemaining = unit.maxHitPoints;
		unit.OnBeginTurn();
		return unit;
	}

	private void Learn(Player player, string tech) {
		player.knownTechs.Add(gameData.techs.Find(t => t.Name == tech).id);
	}

	private void Airport(City city) {
		city.AddBuilding(gameData.Buildings.Find(b => b.name == "Airport"));
	}

	private Terraform BuildAirfield => gameData.Terraforms.Find(t => t.Name == "Airfield");

	// A land square at the given distance from the city, outside borders.
	private Tile LandFrom(City city, int distance) {
		return gameData.map.tiles.First(t => t.IsLand() && !t.HasCity() && t.unitsOnTile.Count == 0
			&& t.DistanceTo(city.location) == distance);
	}

	private Tile BuildAirfieldWithWorker(Tile site) {
		MapUnit worker = Spawn(human, "Worker", site);
		Assert.True(worker.CanPerformTerraformAction(BuildAirfield));
		worker.WorkerJob = BuildAirfield;
		site.FinishWorkerJob(BuildAirfield);
		return site;
	}

	[Fact]
	public void TheRulesComeFromTheBiq() {
		Assert.Contains(BuildAirfield, Proto("Worker").terraformActions);
		Assert.Equal("Flight", gameData.techs.Find(t => t.id == BuildAirfield.RequiredTech).Name);
		Assert.Contains(UnitAction.Airlift, Proto("Infantry").actions);
		Assert.Contains(UnitAction.Airlift, Proto("Tank").actions);
		Assert.DoesNotContain(UnitAction.Airlift, Proto("Artillery").actions);
		Assert.Contains(UnitAction.Airdrop, Proto("Paratrooper").actions);
		Assert.Equal(6, Proto("Paratrooper").operationalRange);
		Assert.Equal(8, Proto("Modern Paratrooper").operationalRange);
		Assert.Contains(UnitAction.Airdrop, Proto("Helicopter").actions);
		Assert.Equal(3, Proto("Helicopter").capacity);
	}

	[Fact]
	public void AWorkerIsUsedUpInAnAirfieldOnNeutralGround() {
		Tile site = LandFrom(home, 6);
		Assert.Null(site.OwningPlayer());
		MapUnit worker = Spawn(human, "Worker", site);
		Assert.False(worker.CanPerformTerraformAction(BuildAirfield));

		Learn(human, "Flight");
		Assert.True(worker.CanPerformTerraformAction(BuildAirfield));
		worker.WorkerJob = BuildAirfield;
		site.FinishWorkerJob(BuildAirfield);

		Assert.True(site.HasAirfield);
		Assert.True(site.IsAirfieldOf(human));
		Assert.DoesNotContain(worker, human.units);
		Assert.Equal(0, site.unitsOnTile.Count(u => u.unitType.isWorker));
	}

	[Fact]
	public void OnlyOnBareOrRoadedSquaresOfOursOrNobodys() {
		Learn(human, "Flight");
		Tile site = LandFrom(home, 6);
		MapUnit worker = Spawn(human, "Worker", site);

		site.overlays.Add(gameData.terrainImprovements.Find(i => i.key == "road"));
		Assert.True(worker.CanPerformTerraformAction(BuildAirfield));

		site.overlays.Add(gameData.terrainImprovements.Find(i => i.key == "mine"));
		Assert.False(worker.CanPerformTerraformAction(BuildAirfield));

		Tile foreign = LandFrom(home, 7);
		City theirs = CityInteractions.BuildCity(foreign.neighbors.Values.First(n => n.IsLand() && !n.HasCity()), enemy, "Theirs");
		foreign.owningCity = theirs;
		MapUnit trespasser = Spawn(human, "Worker", foreign);
		Assert.False(trespasser.CanPerformTerraformAction(BuildAirfield));
	}

	[Theory]
	[InlineData("Airfield", "Flight")]
	[InlineData("Radar Tower", "Advanced Flight")]
	[InlineData("Outpost", "Masonry")]
	public void WorkersUsedUpAtTheEndOfATurnDoNotStopTheTurn(string name, string tech) {
		Learn(human, tech);
		Terraform job = gameData.Terraforms.Find(t => t.Name == name);
		Tile site = LandFrom(home, 6);
		MapUnit first = Spawn(human, "Worker", site), second = Spawn(human, "Worker", site), later = Spawn(human, "Worker", home.location);
		foreach (MapUnit worker in new[] { first, second }) {
			worker.WorkerJob = job;
			worker.WorkerProgressTowardsJob = 100;
		}

		TurnHandling.OnEndTurn(human);

		Assert.DoesNotContain(first, human.units);
		Assert.DoesNotContain(second, human.units);
		Assert.Contains(later, human.units);
		Assert.Contains(site.overlays.GetImprovements(), i => i == job.Improvement);
	}

	[Fact]
	public void PlanesUseOnlyTheirOwnAirfields() {
		Learn(human, "Flight");
		Tile field = BuildAirfieldWithWorker(LandFrom(home, 4));
		MapUnit bomber = Spawn(human, "Bomber", home.location);
		MapUnit theirBomber = Spawn(enemy, "Bomber", LandFrom(home, 5));

		Assert.True(bomber.CanRebaseTo(field));
		Assert.False(theirBomber.CanRebaseTo(field));

		bomber.Rebase(field);
		Assert.Equal(field, bomber.location);

		bomber.hitPointsRemaining = 1;
		Assert.Equal(bomber.maxHitPoints, bomber.HealRateAt(field));
	}

	[Fact]
	public void AnAirfieldFollowsTheBorders() {
		Learn(human, "Flight");
		Tile field = BuildAirfieldWithWorker(LandFrom(home, 6));
		City theirs = CityInteractions.BuildCity(LandFrom(home, 9), enemy, "Newtown");

		field.owningCity = theirs;
		Airfields.DoTurn(gameData);
		Assert.False(field.HasAirfield);

		Tile second = BuildAirfieldWithWorker(LandFrom(home, 5));
		second.owningCity = theirs;
		Learn(enemy, "Flight");
		Airfields.DoTurn(gameData);
		Assert.True(second.IsAirfieldOf(enemy));
	}

	[Fact]
	public void AirliftOneUnitEachWayAndTurn() {
		MapUnit first = Spawn(human, "Infantry", home.location);
		MapUnit second = Spawn(human, "Infantry", home.location);
		Assert.False(first.CanAirliftTo(other.location));

		Airport(home);
		Assert.False(first.CanAirliftTo(other.location));
		Airport(other);
		Assert.Contains(UnitAction.Airlift, first.GetAvailableActions());

		first.Airlift(other.location);

		Assert.Equal(other.location, first.location);
		Assert.False(first.movementPoints.canMove);
		Assert.False(second.CanAirlift());

		// A unit that has moved can't be airlifted.
		MapUnit third = Spawn(human, "Infantry", other.location);
		third.movementPoints.onUnitMove(0.5f);
		Assert.False(third.CanAirlift());
	}

	[Fact]
	public void AParatrooperJumpsFromAnAirportWithinItsRange() {
		MapUnit para = Spawn(human, "Paratrooper", home.location);
		Tile near = LandFrom(home, 5);
		Tile far = LandFrom(home, 7);
		Assert.False(para.CanAirdropTo(near));

		Airport(home);
		Assert.Contains(UnitAction.Airdrop, para.GetAvailableActions());
		Assert.True(para.CanAirdropTo(near));
		Assert.False(para.CanAirdropTo(far));

		para.Airdrop(near);

		Assert.Equal(near, para.location);
		Assert.False(para.movementPoints.canMove);
	}

	[Fact]
	public void NotOntoEnemiesItSeesButUnseenOnesKillIt() {
		Airport(home);
		human.DeclareWarOn(enemy, gameData.turn);
		MapUnit para = Spawn(human, "Paratrooper", home.location);
		Tile inSight = home.location.neighbors.Values.First(t => t.IsLand() && t.unitsOnTile.Count == 0);
		Spawn(enemy, "Warrior", inSight);
		Tile inFog = LandFrom(home, 5);
		Spawn(enemy, "Warrior", inFog);
		human.tileKnowledge.RecomputeActiveTiles();
		Assert.True(human.tileKnowledge.isActiveTile(inSight));
		Assert.False(human.tileKnowledge.isActiveTile(inFog));

		Assert.False(para.CanAirdropTo(inSight));
		Assert.True(para.CanAirdropTo(inFog));

		para.Airdrop(inFog);

		Assert.DoesNotContain(para, human.units);
	}

	[Fact]
	public void AForeignUnitAtPeaceInTheFogSpoilsTheDrop() {
		Airport(home);
		MapUnit para = Spawn(human, "Paratrooper", home.location);
		Tile inFog = LandFrom(home, 5);
		Spawn(enemy, "Warrior", inFog);

		para.Airdrop(inFog);

		Assert.Equal(home.location, para.location);
		Assert.False(para.movementPoints.canMove);
	}

	[Fact]
	public void AHelicopterDropsTheTroopsItCarries() {
		MapUnit heli = Spawn(human, "Helicopter", home.location);
		MapUnit marine = Spawn(human, "Infantry", home.location);
		Tile target = LandFrom(home, 5);
		Assert.False(heli.CanAirdropTo(target));

		marine.BoardTransport(heli);
		Assert.True(marine.IsLoadedIn(heli));
		Assert.Contains(UnitAction.Airdrop, heli.GetAvailableActions());

		heli.Airdrop(target);

		Assert.Equal(target, marine.location);
		Assert.False(marine.IsLoaded());
		Assert.Equal(home.location, heli.location);
		Assert.False(heli.CanFlyMission());
	}

	[Fact]
	public void TanksDontRideHelicopters() {
		MapUnit heli = Spawn(human, "Helicopter", home.location);
		MapUnit tank = Spawn(human, "Tank", home.location);
		Assert.DoesNotContain(heli, tank.GetTransportsToBoard(home.location));
	}

	[Fact]
	public void APlaneBoardsACarrierInPortByRebasingToItsOwnSquare() {
		MapUnit bomber = Spawn(human, "Bomber", home.location);
		Assert.False(bomber.CanRebaseTo(home.location));
		MapUnit carrier = Spawn(human, "Carrier", home.location);

		Assert.True(bomber.CanRebaseTo(home.location));
		bomber.Rebase(home.location);
		Assert.True(bomber.IsLoadedIn(carrier));

		bomber.OnBeginTurn();
		Assert.True(bomber.CanRebaseTo(home.location));
		bomber.Rebase(home.location);
		Assert.False(bomber.IsLoaded());
	}

	[Fact]
	public void TheAIFliesReconOverEnemyCitiesItDoesntSee() {
		City target = CityInteractions.BuildCity(LandFrom(home, 5), enemy, "Hidden");
		MapUnit plane = Spawn(human, "Helicopter", home.location);
		human.tileKnowledge.RecomputeActiveTiles();
		Assert.False(human.tileKnowledge.isActiveTile(target.location));

		Assert.Equal(target.location, AirAI.ReconTarget(human, plane, [enemy]));

		plane.Recon(target.location);
		plane.OnBeginTurn();
		Spawn(human, "Warrior", target.location.neighbors.Values.First(t => t.IsLand() && !t.HasCity()));
		human.tileKnowledge.RecomputeActiveTiles();
		Assert.Null(AirAI.ReconTarget(human, plane, [enemy]));
	}

	[Fact]
	public void TheAIPutsBombersOnACarrierWhenAtWar() {
		MapUnit bomber = Spawn(human, "Bomber", home.location);
		MapUnit carrier = Spawn(human, "Carrier", home.location);
		Assert.Null(AirAI.CarrierToBoard(human, bomber));

		human.DeclareWarOn(enemy, gameData.turn);
		CityInteractions.BuildCity(LandFrom(home, 12), enemy, "Overseas");

		Assert.Equal(carrier, AirAI.CarrierToBoard(human, bomber));
	}

	[Fact]
	public void TheAIBuildsACarrierForBombersThatCantReachTheEnemy() {
		City port = CityInteractions.BuildCity(FreeLand(t => t.NeighborsOcean()), human, "Port");
		Spawn(human, "Bomber", port.location);
		Assert.False(ChooseProducible.WantsCarrier(human, port, atWar: true));
		Spawn(human, "Bomber", port.location);
		human.DeclareWarOn(enemy, gameData.turn);
		Tile overseas = gameData.map.tiles.First(t => t.IsLand() && !t.HasCity() && t.unitsOnTile.Count == 0
			&& human.cities.All(c => c.location.DistanceTo(t) > 12));
		CityInteractions.BuildCity(overseas, enemy, "Overseas");

		Assert.True(ChooseProducible.WantsCarrier(human, port, atWar: true));
		Assert.False(ChooseProducible.WantsCarrier(human, port, atWar: false));

		Spawn(human, "Carrier", port.location);
		Assert.False(ChooseProducible.WantsCarrier(human, port, atWar: true));
	}

	[Fact]
	public async System.Threading.Tasks.Task TheAICarrierTakesItsBombersToTheEnemy() {
		City port = CityInteractions.BuildCity(FreeLand(t => t.NeighborsOcean()), human, "Port");
		MapUnit carrier = Spawn(human, "Carrier", port.location);
		MapUnit bomber = Spawn(human, "Bomber", port.location);
		human.DeclareWarOn(enemy, gameData.turn);
		Tile coast = gameData.map.tiles.First(t => t.IsLand() && !t.HasCity() && t.unitsOnTile.Count == 0
			&& t.NeighborsOcean() && t.DistanceTo(port.location) > 15 && t.DistanceTo(port.location) < 25);
		CityInteractions.BuildCity(coast, enemy, "Shore");

		bomber.Rebase(port.location);
		Assert.True(bomber.IsLoadedIn(carrier));
		carrier.currentAI = new CarrierAI();
		await carrier.currentAI.PlayTurn(human, carrier);

		Assert.NotEqual(port.location, carrier.location);
		Assert.Equal(carrier.location, bomber.location);
		Assert.True(carrier.location.DistanceTo(coast) < port.location.DistanceTo(coast));
	}

	[Fact]
	public void AirfieldsAndAirliftsAreSaved() {
		Learn(human, "Flight");
		Tile field = BuildAirfieldWithWorker(LandFrom(home, 4));
		Airport(home);
		Airport(other);
		Spawn(human, "Infantry", home.location).Airlift(other.location);

		SaveGame save = SaveGame.FromGameData(gameData);
		C7GameData.GameData loaded = save.Clone().ToGameData(fixture.behaviors);
		EngineStorage.InitializeGameDataForTests(loaded);

		Tile loadedField = loaded.map.tileAt(field.XCoordinate, field.YCoordinate);
		Assert.True(loadedField.HasAirfield);
		Assert.Equal(human.id, loadedField.airfieldOwner);
		City loadedHome = loaded.cities.Find(c => c.name == "Homefield");
		Assert.Equal(gameData.turn, loadedHome.lastAirliftOutTurn);
	}

	[Fact]
	public void OldSavesGetTheAirfield() {
		SaveGame old = fixture.saveGame.Clone();
		old.TerrainImprovements.RemoveAll(i => i.key == "airfield");
		old.RulesetRevision = 3;
		Assert.DoesNotContain(old.TerrainImprovements, i => i.key == "airfield");

		SaveGame upgraded = SaveUpgrade.FromRuleset(old, fixture.ruleset);

		Assert.Contains(upgraded.TerrainImprovements, i => i.key == "airfield");
	}

	[Fact]
	public void OldSavesGiveParatroopersTheirRange() {
		SaveGame old = fixture.saveGame.Clone();
		old.UnitPrototypes.Find(u => u.name == "Paratrooper").operationalRange = 0;
		old.UnitPrototypes.Find(u => u.name == "Paratrooper").actions.Remove(UnitAction.Airdrop);
		old.RulesetRevision = 3;

		SaveGame upgraded = SaveUpgrade.FromRuleset(old, fixture.ruleset);

		Assert.Equal(6, upgraded.UnitPrototypes.Find(u => u.name == "Paratrooper").operationalRange);
		Assert.Contains(UnitAction.Airdrop, upgraded.UnitPrototypes.Find(u => u.name == "Paratrooper").actions);
	}
}
