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

	private sealed class FixedRandom(int roll) : Random {
		public override int Next(int maxValue) => Math.Min(roll, maxValue - 1);
	}

	private sealed class Rolls(params (int bound, int result)[] draws) : Random {
		private int index;
		public override int Next(int maxValue) {
			Assert.True(index < draws.Length, $"Unexpected Next({maxValue})");
			var (bound, result) = draws[index++];
			Assert.Equal(bound, maxValue);
			Assert.InRange(result, 0, bound - 1);
			return result;
		}
		public void Verify() => Assert.Equal(draws.Length, index);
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
		City adjacent = EnemyCity(next, 3);
		adjacent.AddBuilding(BuildingNamed("Barracks"));
		NuclearStrike.Detonate(gameData, human, target, new FixedRandom(99));
		Assert.False(next.HasPollution());
		Assert.Equal(2, adjacent.residents.Count);
		Assert.Contains(adjacent.GetBuildings(), b => b.building.name == "Barracks");
		Assert.True(target.HasPollution());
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

		city.AddBuilding(BuildingNamed("Aqueduct"));
		city.AddBuilding(BuildingNamed("Hospital"));
		Rolls rolls = new((2, 0), (8, 7), (7, 6), (6, 5), (5, 4), (3, 1));
		NuclearStrike.Detonate(gameData, human, target, rolls);
		rolls.Verify();
		Assert.Contains(city.GetBuildings(), b => b.building.name == "Aqueduct");
		Assert.Contains(city.GetBuildings(), b => b.building.name == "Hospital");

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

		// The victim remembers the strike and takes eight damage in
		// each of the two war counters. Witnesses take no damage.
		var report = enemy.playerRelationships[human.id];
		Assert.Equal(8, report.warDamage);
		Assert.Equal(8, report.warGrievance);
		Assert.Equal(enemyBefore + 32 + 8 + 8, Attitude.Points(enemy, human, gameData));
		report.warDamage = report.warGrievance = 0;
		Assert.Equal(enemyBefore + 32, Attitude.Points(enemy, human, gameData));
		Assert.Equal(bystanderBefore + 16, Attitude.Points(bystander, human, gameData));
	}

	[Fact]
	public void MissileDefenseCoversTheWholeBlastArea() {
		Tile target = LandAt(5);
		City city = EnemyCity(target, 4);
		Assert.False(NuclearStrike.IsDefended(human, target));

		city.AddBuilding(BuildingNamed("Strategic Missile Defense"));

		Assert.True(NuclearStrike.IsDefended(human, target));
		Assert.True(NuclearStrike.IsDefended(human, target.GetTilesWithinRankDistance(1).First(t => t != target)));
	}

	[Fact]
	public async Task InterceptionPreventsDamageButDoesNotEraseTheLaunch() {
		Tile target = LandAt(5);
		City city = EnemyCity(target, 6);
		city.AddBuilding(BuildingNamed("Strategic Missile Defense"));
		MapUnit nuke = Spawn(human, "Tactical Nuke", Home());

		int fallout = gameData.nuclearFallout;
		Rolls rolls = new((4, 1));
		await NuclearStrike.Launch(gameData, nuke, target, rolls);
		rolls.Verify();
		Assert.Equal(fallout, gameData.nuclearFallout);
		Assert.Equal(0, enemy.playerRelationships[human.id].warDamage);
		Assert.True(enemy.playerRelationships[human.id].nukedUs);

		Assert.DoesNotContain(nuke, gameData.mapUnits);
		Assert.Equal(6, city.residents.Count);
		Assert.True(human.usedNuclearWeapons);
		Assert.True(MissileAI.MayEscalate(enemy, human));
		Assert.False(MissileAI.MayEscalate(human, enemy));
	}

	[Theory]
	[InlineData(0, 1)]
	[InlineData(1, 0)]
	[InlineData(2, 0)]
	public void OnlyOneOfThreeRollsSavesAWoundedDefender(int draw, int hp) {
		Tile target = LandAt(5);
		MapUnit guard = Spawn(enemy, "Infantry", target);
		guard.hitPointsRemaining = 3;
		MapUnit wounded = Spawn(enemy, "Infantry", target);
		wounded.hitPointsRemaining = 1;
		MapUnit reserve = Spawn(enemy, "ICBM", target);
		Rolls rolls = new((3, draw));

		NuclearStrike.Detonate(gameData, human, target, rolls);

		rolls.Verify();
		Assert.Equal(hp, guard.hitPointsRemaining);
		Assert.Equal(hp > 0, gameData.mapUnits.Contains(guard));
		Assert.DoesNotContain(wounded, gameData.mapUnits);
		Assert.Contains(reserve, gameData.mapUnits);
	}

	[Fact]
	public void AnArmyMakesOneRollAndLosesHalfItsCombinedStrength() {
		Tile target = LandAt(5);
		MapUnit army = Spawn(enemy, "Army", target);
		foreach (int hp in new[] { 3, 2 }) {
			MapUnit member = Spawn(enemy, "Infantry", target);
			member.loadedOnUnitId = army.id;
			member.hitPointsRemaining = hp;
		}
		Rolls rolls = new((3, 0));
		NuclearStrike.Detonate(gameData, human, target, rolls);
		rolls.Verify();
		Assert.Equal(2, army.ArmyMembers().Count);
		Assert.Equal(2, army.CombatHitPoints());
	}

	[Fact]
	public void DestroyedAirfieldsLoseTheirAircraftBeforeSurvivalRolls() {
		Tile target = LandAt(5);
		target.overlays.Add(gameData.terrainImprovements.Single(i => i.key == Tile.TileOverlays.AIRFIELD));
		target.airfieldOwner = enemy.id;
		MapUnit plane = Spawn(enemy, "Fighter", target);
		NuclearStrike.Detonate(gameData, human, target, new Rolls());
		Assert.DoesNotContain(plane, gameData.mapUnits);
		Assert.False(target.HasAirfield);
	}

	[Fact]
	public async Task AProtectedNeighborCanInterceptAwayFromCities() {
		Tile target = LandAt(5);
		EnemyCity(LandAt(12), 3).AddBuilding(BuildingNamed("Strategic Missile Defense"));
		Assert.False(NuclearStrike.IsDefended(human, target));
		MapUnit guard = Spawn(enemy, "Infantry", NuclearStrike.BlastArea(target).Last());
		Assert.True(NuclearStrike.IsDefended(human, target));
		MapUnit missile = Spawn(human, "ICBM", Home());
		Rolls rolls = new((4, 3));
		await NuclearStrike.Launch(gameData, missile, target, rolls);
		await NuclearStrike.Launch(gameData, missile, target, rolls);
		rolls.Verify();
		Assert.False(target.HasPollution());
		Assert.Equal(guard.maxHitPoints, guard.hitPointsRemaining);
		Assert.DoesNotContain(missile, gameData.mapUnits);
	}

	[Fact]
	public async Task TwoDefensesShareOneRollAndZeroGetsThrough() {
		Tile target = LandAt(5);
		City city = EnemyCity(target, 1);
		city.AddBuilding(BuildingNamed("Strategic Missile Defense"));
		CityInteractions.BuildCity(LandAt(12), bystander, "Shield").AddBuilding(BuildingNamed("Strategic Missile Defense"));
		MapUnit other = Spawn(bystander, "Infantry", NuclearStrike.BlastArea(target).Last());
		MapUnit missile = Spawn(human, "ICBM", Home());
		Rolls rolls = new((4, 0), (3, 2));
		await NuclearStrike.Launch(gameData, missile, target, rolls);
		rolls.Verify();
		Assert.Single(city.residents);
		Assert.DoesNotContain(other, gameData.mapUnits);
		Assert.True(bystander.playerRelationships[human.id].nukedUs);
		Assert.Equal(8, enemy.playerRelationships[human.id].warDamage);
		Assert.Equal(8, bystander.playerRelationships[human.id].warDamage);
	}

	[Fact]
	public async Task AnUndefendedLaunchStillDrawsBeforeCheckingTheGarrison() {
		Tile target = LandAt(5);
		EnemyCity(target, 1);
		MapUnit plane = Spawn(enemy, "Fighter", target);
		plane.onAirSuperiority = true;
		plane.hitPointsRemaining = 1;
		MapUnit missile = Spawn(human, "ICBM", Home());
		Rolls rolls = new((4, 2), (3, 0));
		await NuclearStrike.Launch(gameData, missile, target, rolls);
		rolls.Verify();
		Assert.True(plane.onAirSuperiority);
		Assert.Equal(1, plane.hitPointsRemaining);
		Assert.Contains(plane, gameData.mapUnits);
	}

	[Fact]
	public async Task AnInvalidLaunchDoesNotSpendTheMissileOrRollForDefense() {
		Tile target = LandAt(12);
		MapUnit missile = Spawn(human, "Tactical Nuke", Home());
		await NuclearStrike.Launch(gameData, missile, target, new Rolls());
		Assert.Contains(missile, gameData.mapUnits);
		Assert.False(human.usedNuclearWeapons);
		Assert.False(missile.hasAttackedThisTurn);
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
