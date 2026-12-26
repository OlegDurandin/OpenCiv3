using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using C7Engine;
using C7Engine.AI.UnitAI;
using C7GameData;
using C7GameData.Save;
using EngineTests.Utils;
using Xunit;

namespace EngineTests.GameData;

public class MissilesTest : IClassFixture<SaveGameFixture> {
	private readonly C7GameData.GameData gameData;
	private readonly Player human;
	private readonly Player enemy;
	private readonly Player bystander;

	public MissilesTest(SaveGameFixture fixture) {
		EngineStorage.animationsEnabled = false;
		EngineStorage.messagesToUI.Clear();
		gameData = fixture.saveGame.Clone().ToGameData(fixture.behaviors);
		EngineStorage.InitializeGameDataForTests(gameData);
		human = gameData.players.First(p => p.isHuman);
		List<Player> ais = gameData.players.Where(p => !p.isHuman && !p.isBarbarians).ToList();
		enemy = ais[0];
		bystander = ais[1];
		foreach (Player a in new[] { human, enemy, bystander }) {
			foreach (Player b in new[] { human, enemy, bystander }) {
				if (a != b) a.EnsureRelationshipExists(b);
			}
		}
		human.DeclareWarOn(enemy, gameData.turn);
	}

	private UnitPrototype Proto(string name) => gameData.unitPrototypes.Find(u => u.name == name);

	private MapUnit Spawn(Player owner, string unitName, Tile tile) {
		gameData.SpawnUnit(owner, Proto(unitName), tile);
		MapUnit unit = owner.units.Last();
		unit.hitPointsRemaining = unit.maxHitPoints;
		unit.OnBeginTurn();
		return unit;
	}

	private Tile Home() {
		Tile tile = human.units[0].location;
		if (!tile.HasCity()) {
			CityInteractions.BuildCity(tile, human, "Silo");
		}
		return tile;
	}

	// A land square at that distance from home, with land all around it.
	private Tile LandAt(int distance) {
		Tile home = Home();
		return gameData.map.tiles
			.Where(t => t.IsLand() && !t.HasCity() && t.unitsOnTile.Count == 0 && home.DistanceTo(t) == distance
				&& t.GetTilesWithinRankDistance(1).All(n => n.IsLand() && !n.HasCity() && n.unitsOnTile.Count == 0))
			.First();
	}

	private City EnemyCity(Tile tile, int size) {
		City city = CityInteractions.BuildCity(tile, enemy, "Target");
		while (city.residents.Count < size) {
			city.residents.Add(new CityResident { nationality = enemy.civilization, city = city, citizenType = city.residents[0].citizenType });
		}
		return city;
	}

	private Building BuildingNamed(string name) => gameData.Buildings.Find(b => b.name == name);

	// Always rolls the given percentile.
	private class FixedRandom(int roll) : Random {
		public override int Next(int maxValue) => roll;
		public override int Next(int minValue, int maxValue) => roll;
	}

	[Fact]
	public void LockedPeaceProtectsAdjacentLandAndIndependentHoldings() {
		MapUnit missile = Spawn(human, "ICBM", Home());
		Tile target = LandAt(5);
		Tile next = NuclearStrike.BlastArea(target).First(t => t != target);
		human.alliance = bystander.alliance = new Alliance(1, "League");
		Assert.True(missile.CanNukeTile(target));
		next.owningCity = new City(Tile.NONE, bystander, "Border City", ID.None("city"));
		Assert.False(missile.CanNukeTile(target));
		next.owningCity = null;
		next.overlays.Add(gameData.terrainImprovements.Single(i => i.key == Tile.TileOverlays.AIRFIELD));
		next.airfieldOwner = bystander.id;
		Assert.False(missile.CanNukeTile(target));
		next.airfieldOwner = enemy.id;
		Assert.True(missile.CanNukeTile(target));

		NuclearStrike.Detonate(gameData, human, target, new FixedRandom(99));
		Assert.False(next.HasAirfield);
		Assert.Null(next.airfieldOwner);
		Assert.True(next.HasPollution());
		Assert.True(enemy.playerRelationships[human.id].nukedUs);
	}

	[Fact]
	public void FalloutSkipsAnAdjacentCity() {
		Tile target = LandAt(5);
		Tile next = NuclearStrike.BlastArea(target).First(t => t != target);
		EnemyCity(next, 3);
		NuclearStrike.Detonate(gameData, human, target, new FixedRandom(99));
		Assert.False(next.HasPollution());
		Assert.Contains(NuclearStrike.BlastArea(target), t => t.HasPollution());
	}


	[Fact]
	public void TheMissileRulesAreRead() {
		Assert.True(Proto("Cruise Missile").cruiseMissile);
		Assert.True(Proto("Tactical Nuke").nuclearWeapon);
		Assert.True(Proto("Tactical Nuke").tacticalMissile);
		Assert.True(Proto("ICBM").icbm);
		Assert.True(Proto("ICBM").immobile);
		Assert.True(Proto("Nuclear Submarine").canCarryTacticalMissiles);
		Assert.Equal(75, gameData.rules.MissileInterceptChance);
	}

	[Fact]
	public void NuclearWeaponsWaitForTheManhattanProject() {
		City silo = Home().cityAtTile;
		foreach (Tech tech in gameData.techs) {
			human.knownTechs.Add(tech.id);
		}
		HashSet<Resource> resources = gameData.Resources.ToHashSet();
		Assert.False(Proto("Tactical Nuke").CanProduce(silo, resources));
		Assert.True(Proto("Cruise Missile").CanProduce(silo, resources));

		// Anyone's Manhattan Project will do.
		City theirs = EnemyCity(LandAt(8), 3);
		theirs.AddBuilding(BuildingNamed("The Manhattan Project"));

		Assert.True(Proto("Tactical Nuke").CanProduce(silo, resources));
	}

	[Fact]
	public async Task ACruiseMissileIsSpentInItsStrike() {
		MapUnit missile = Spawn(human, "Cruise Missile", Home());
		Tile target = LandAt(4);
		Spawn(enemy, "Infantry", target);
		Assert.True(missile.CanBombardTile(target));

		await missile.Bombard(target);

		Assert.DoesNotContain(missile, gameData.mapUnits);
	}

	[Fact]
	public void ATacticalNukeReachesSixSquaresAndAnIcbmTheWorld() {
		MapUnit nuke = Spawn(human, "Tactical Nuke", Home());
		MapUnit icbm = Spawn(human, "ICBM", Home());
		Tile near = LandAt(6);
		Tile far = LandAt(12);

		Assert.True(nuke.CanNukeTile(near));
		Assert.False(nuke.CanNukeTile(far));
		Assert.True(icbm.CanNukeTile(far));
		Assert.False(icbm.CanEnter(Home().GetTilesWithinRankDistance(1).First(t => t != Home() && t.IsLand())));
	}

	[Fact]
	public void OnlyTacticalMissilesBoardANuclearSubmarine() {
		Tile home = Home();
		Spawn(human, "Nuclear Submarine", home);
		MapUnit nuke = Spawn(human, "Tactical Nuke", home);
		MapUnit infantry = Spawn(human, "Infantry", home);

		Assert.Contains(UnitAction.Load, nuke.GetAvailableActions());
		Assert.DoesNotContain(UnitAction.Load, infantry.GetAvailableActions());
	}

	[Fact]
	public void ANuclearBlastHalvesTheCityAndPollutesAround() {
		Tile target = LandAt(5);
		City city = EnemyCity(target, 8);
		city.AddBuilding(BuildingNamed("Barracks"));
		city.AddBuilding(BuildingNamed("The Manhattan Project"));
		Tile next = target.GetTilesWithinRankDistance(1).First(t => t != target);
		MapUnit guard = Spawn(enemy, "Infantry", target);

		// Every roll fails: nothing that may be lost survives.
		NuclearStrike.Detonate(gameData, human, target, new FixedRandom(99));

		Assert.Equal(4, city.residents.Count);
		Assert.DoesNotContain(city.GetBuildings(), b => b.building.name == "Barracks");
		Assert.Contains(city.GetBuildings(), b => b.building.name == "The Manhattan Project");
		Assert.DoesNotContain(guard, gameData.mapUnits);
		Assert.True(next.HasPollution());
		Assert.False(target.HasPollution());
	}

	[Fact]
	public void SoldiersMaySurviveButWorkersNever() {
		Tile target = LandAt(5);
		Tile next = target.GetTilesWithinRankDistance(1).First(t => t != target);
		MapUnit guard = Spawn(enemy, "Infantry", target);
		MapUnit worker = Spawn(enemy, "Worker", next);
		MapUnit far = Spawn(enemy, "Worker", LandAt(9));

		// Every roll succeeds.
		NuclearStrike.Detonate(gameData, human, target, new FixedRandom(0));

		Assert.Contains(guard, gameData.mapUnits);
		Assert.DoesNotContain(worker, gameData.mapUnits);
		Assert.Contains(far, gameData.mapUnits);
	}

	[Fact]
	public void TheWorldNeverForgivesANuclearStrike() {
		Tile target = LandAt(5);
		EnemyCity(target, 4);
		int enemyBefore = Attitude.Points(enemy, human, gameData);
		int bystanderBefore = Attitude.Points(bystander, human, gameData);

		NuclearStrike.Detonate(gameData, human, target, new FixedRandom(0));

		Assert.Equal(enemyBefore + 32, Attitude.Points(enemy, human, gameData));
		Assert.Equal(bystanderBefore + 16, Attitude.Points(bystander, human, gameData));
	}

	[Fact]
	public void MissileDefenseGuardsTheCities() {
		Tile target = LandAt(5);
		City city = EnemyCity(target, 4);
		Assert.False(NuclearStrike.IsDefended(human, target));

		city.AddBuilding(BuildingNamed("Strategic Missile Defense"));

		Assert.True(NuclearStrike.IsDefended(human, target));
		Assert.False(NuclearStrike.IsDefended(human, target.GetTilesWithinRankDistance(1).First(t => t != target)));
	}

	[Fact]
	public async Task AMissileShotDownDoesNoHarm() {
		Tile target = LandAt(5);
		City city = EnemyCity(target, 6);
		city.AddBuilding(BuildingNamed("Strategic Missile Defense"));
		MapUnit nuke = Spawn(human, "Tactical Nuke", Home());

		await NuclearStrike.Launch(gameData, nuke, target, new FixedRandom(0));

		Assert.DoesNotContain(nuke, gameData.mapUnits);
		Assert.Equal(6, city.residents.Count);
		Assert.False(human.usedNuclearWeapons);
		Assert.True(MissileAI.MayEscalate(enemy, human));
		Assert.False(MissileAI.MayEscalate(human, enemy));
	}

	[Fact]
	public async Task StrikingACivAtPeaceIsWar() {
		Tile target = LandAt(5);
		Spawn(bystander, "Infantry", target);
		MapUnit nuke = Spawn(human, "Tactical Nuke", Home());

		await nuke.Bombard(target);

		Assert.True(PlayerRelationship.AtWar(human, bystander));
		Assert.True(human.usedNuclearWeapons);
	}

	[Fact]
	public async Task NuclearReserveWaitsForAnAttackAndRespondsOnlyOncePerWar() {
		Tile target = LandAt(5);
		EnemyCity(target, 6);
		var missile = Spawn(human, "ICBM", Home());
		var reserve = Spawn(human, "ICBM", Home());
		human.tileKnowledge.AddTileToKnown(target, true);
		Assert.Null(MissileAI.NuclearTarget(human, missile, [enemy]));
		enemy.playerRelationships[human.id].launchedNukeThisWar = true;
		Assert.Same(target, MissileAI.NuclearTarget(human, missile, [enemy]));
		C7GameData.UnitAI orders = new MissileAI();
		await orders.PlayTurn(human, missile);
		Assert.DoesNotContain(missile, gameData.mapUnits);
		Assert.Null(MissileAI.NuclearTarget(human, reserve, [enemy]));
		Assert.True(reserve.CanNukeTile(target));
		SaveGame save = new();
		save.Players.Add(new SavePlayer { playerRelationships = { [enemy.id.ToString()] = human.playerRelationships[enemy.id] } });
		human.playerRelationships[enemy.id] = save.Clone().Players[0].playerRelationships[enemy.id.ToString()];
		Assert.False(MissileAI.MayEscalate(human, enemy));
		PlayerRelationship.SignPeaceAfterWar(human, enemy, gameData);
		enemy.DeclareWarOn(human, gameData.turn);
		Assert.True(enemy.playerRelationships[human.id].nukedUs);
		Assert.False(MissileAI.MayEscalate(enemy, human));
		Assert.False(MissileAI.MayEscalate(human, enemy));
	}

	[Fact]
	public void UnchartedCitiesAndOtherBelligerentsAreExcludedFromRetaliation() {
		var target = LandAt(5);
		EnemyCity(target, 6);
		var missile = Spawn(human, "ICBM", Home());
		enemy.playerRelationships[human.id].launchedNukeThisWar = true;
		human.tileKnowledge.knownTiles.Remove(target);
		Assert.Null(MissileAI.NuclearTarget(human, missile, [enemy]));
		human.tileKnowledge.AddTileToKnown(target, true);
		Assert.Same(target, MissileAI.NuclearTarget(human, missile, [enemy]));
		bystander.DeclareWarOn(human, gameData.turn);
		Spawn(bystander, "Infantry", target.neighbors.Values.First());
		Assert.Null(MissileAI.NuclearTarget(human, missile, [enemy, bystander]));
	}

	[Fact]
	public void OnlyAThreatenedDefenderFacingCollapseConsidersFirstUse() {
		var war = enemy.playerRelationships[human.id];
		war.citiesLostThisWar = 3;
		war.unitsLostThisWar = 15;
		Assert.False(MissileAI.MayEscalate(enemy, human));
		gameData.turn += Trade.DealDuration(gameData);
		Assert.True(MissileAI.MayEscalate(enemy, human));
		war.startedCurrentWar = true;
		Assert.False(MissileAI.MayEscalate(enemy, human));
		war.startedCurrentWar = false;
		var silo = Home();
		Spawn(human, "ICBM", silo);
		enemy.tileKnowledge.activeTiles.Remove(silo);
		Assert.True(MissileAI.MayEscalate(enemy, human));
		enemy.tileKnowledge.activeTiles.Add(silo);
		Assert.False(MissileAI.MayEscalate(enemy, human));
	}

	[Fact]
	public void TheAINukesTheBiggestEnemyCityItCanSafely() {
		Tile small = LandAt(4);
		EnemyCity(small, 3);
		Tile big = LandAt(6);
		EnemyCity(big, 9);
		MapUnit nuke = Spawn(human, "Tactical Nuke", Home());

		human.tileKnowledge.RevealByAir([small, big]);
		enemy.playerRelationships[human.id].launchedNukeThisWar = true;
		Assert.Same(big, MissileAI.NuclearTarget(human, nuke, [enemy]));

		// Not where its own troops would burn.
		Spawn(human, "Infantry", big.GetTilesWithinRankDistance(1).First(t => t != big));
		Assert.Same(small, MissileAI.NuclearTarget(human, nuke, [enemy]));
	}
}
