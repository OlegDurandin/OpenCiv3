using System;
using System.Linq;
using System.Threading.Tasks;
using C7Engine;
using C7Engine.AI.UnitAI;
using C7GameData.Save;
using C7GameData;
using EngineTests.Utils;
using Xunit;

namespace EngineTests.GameData;

public class AirUnitsTest : IClassFixture<SaveGameFixture> {
	private readonly C7GameData.GameData gameData;
	private readonly SaveGameFixture fixture;
	private readonly Player human;
	private readonly Player enemy;

	public AirUnitsTest(SaveGameFixture fixture) {
		this.fixture = fixture;
		EngineStorage.animationsEnabled = false;
		EngineStorage.messagesToUI.Clear();
		gameData = fixture.saveGame.Clone().ToGameData(fixture.behaviors);
		EngineStorage.InitializeGameDataForTests(gameData);
		human = gameData.players.First(p => p.isHuman);
		enemy = gameData.players.First(p => !p.isHuman && !p.isBarbarians);
		human.EnsureRelationshipExists(enemy);
		enemy.EnsureRelationshipExists(human);
		human.DeclareWarOn(enemy, gameData.turn);
	}

	private MapUnit Spawn(Player owner, string unitName, Tile tile) {
		gameData.SpawnUnit(owner, gameData.unitPrototypes.Find(u => u.name == unitName), tile);
		MapUnit unit = owner.units.Last();
		unit.hitPointsRemaining = unit.maxHitPoints;
		unit.OnBeginTurn();
		return unit;
	}

	private Tile LandAt(int distance) {
		Tile start = HumanCityTile();
		return gameData.map.tiles
			.Where(t => t.IsLand() && !t.HasCity() && t.unitsOnTile.Count == 0 && start.DistanceTo(t) == distance)
			.First();
	}

	private Tile HumanCityTile() {
		Tile tile = human.units[0].location;
		if (!tile.HasCity()) {
			CityInteractions.BuildCity(tile, human, "Airbase");
		}
		return tile;
	}

	[Fact]
	public void TransportedGunsAreIncludedInFlakButHiddenFromEnemyPlanning() {
		Tile port = HumanCityTile();
		MapUnit ship = Spawn(human, "Transport", port);
		MapUnit gun = Spawn(human, "Mobile SAM", port);
		gun.loadedOnUnitId = ship.id;
		Assert.Contains(gun, AirDefense.AntiAircraft(port, enemy));
		Assert.DoesNotContain(gun, AirDefense.AntiAircraft(port, enemy, visibleOnly: true));
		gun.loadedOnUnitId = null;
		Assert.Contains(gun, AirDefense.AntiAircraft(port, enemy, visibleOnly: true));
	}

	[Fact]
	public void ASpentFighterMustWaitBeforeStartingPatrol() {
		MapUnit fighter = Spawn(human, "Fighter", HumanCityTile());
		fighter.hasAttackedThisTurn = true;
		fighter.StartAirSuperiority();
		Assert.False(fighter.onAirSuperiority);
		fighter.OnBeginTurn();
		Assert.True(fighter.CanStartAirSuperiority());
	}


	[Fact]
	public void TheAirRulesAreRead() {
		UnitPrototype Unit(string name) => gameData.unitPrototypes.Find(u => u.name == name);

		Assert.Equal(10, Unit("Bomber").operationalRange);
		Assert.Contains(UnitAction.Bombing, Unit("Bomber").actions);
		Assert.Contains(UnitAction.AirSuperiority, Unit("Fighter").actions);
		Assert.DoesNotContain(UnitAction.AirSuperiority, Unit("Bomber").actions);
		Assert.True(Unit("Stealth Bomber").stealth);
		Assert.Equal(4, Unit("Mobile SAM").airDefense);
		Assert.Equal(50, gameData.rules.InterceptChance);
		Assert.Equal(5, gameData.rules.StealthInterceptChance);
	}

	[Fact]
	public void PlanesFlyMissionsInsteadOfMoving() {
		MapUnit bomber = Spawn(human, "Bomber", HumanCityTile());
		Tile near = LandAt(3);
		Tile far = LandAt(11);
		Spawn(enemy, "Warrior", near);
		Spawn(enemy, "Warrior", far);

		Assert.Contains(UnitAction.Bombing, bomber.GetAvailableActions());
		Assert.Contains(UnitAction.Rebase, bomber.GetAvailableActions());
		Assert.DoesNotContain(UnitAction.AirSuperiority, bomber.GetAvailableActions());
		Assert.True(bomber.CanBombTile(near));
		// Beyond its operational range.
		Assert.False(bomber.CanBombTile(far));
	}

	[Fact]
	public void BombingTakesThePlanesTurn() {
		MapUnit bomber = Spawn(human, "Bomber", HumanCityTile());
		Tile target = LandAt(3);
		MapUnit warrior = Spawn(enemy, "Warrior", target);

		bomber.Bombard(target).Wait();

		Assert.False(bomber.movementPoints.canMove);
		Assert.False(bomber.CanFlyMission());
		Assert.Empty(bomber.GetAvailableActions().Where(a => a == UnitAction.Bombing || a == UnitAction.Recon));
	}

	[Fact]
	public void AFighterOnAirSuperiorityStaysOnIt() {
		MapUnit fighter = Spawn(human, "Fighter", HumanCityTile());

		fighter.StartAirSuperiority();

		Assert.True(fighter.onAirSuperiority);
		Assert.True(fighter.IsBusy());
		fighter.OnBeginTurn();
		Assert.True(fighter.onAirSuperiority);
		fighter.Wake();
		Assert.False(fighter.onAirSuperiority);
	}

	[Fact]
	public void InterceptorsCoverHalfTheirRange() {
		Tile city = HumanCityTile();
		MapUnit fighter = Spawn(human, "Fighter", city);
		fighter.StartAirSuperiority();
		MapUnit bomber = Spawn(enemy, "Bomber", LandAt(5));

		Assert.Equal(3, fighter.InterceptRange());
		Assert.Same(fighter, AirDefense.Interceptor(gameData, bomber, LandAt(3)));
		Assert.Null(AirDefense.Interceptor(gameData, bomber, LandAt(4)));

		fighter.hasInterceptedThisTurn = true;
		Assert.Null(AirDefense.Interceptor(gameData, bomber, LandAt(3)));
	}

	[Fact]
	public void AnInterceptedPlaneNeverBombs() {
		Tile city = HumanCityTile();
		MapUnit fighter = Spawn(human, "Fighter", city);
		fighter.StartAirSuperiority();
		MapUnit bomber = Spawn(enemy, "Bomber", LandAt(5));

		// A chance of 100% makes the fighter always take off.
		gameData.rules.InterceptChance = 100;
		AirDefense.Outcome outcome = AirDefense.Defend(gameData, bomber, LandAt(2), new Random(1));

		Assert.NotEqual(AirDefense.Outcome.Through, outcome);
		Assert.True(fighter.hasInterceptedThisTurn || !gameData.mapUnits.Contains(fighter));
	}

	[Fact]
	public void CityBatteriesCombineAndResolveBeforeGunsAndFighters() {
		Tile target = HumanCityTile();
		var city = target.cityAtTile;
		var barracks = gameData.Buildings.Single(b => b.name == "Barracks");
		var temple = gameData.Buildings.Single(b => b.name == "Temple");
		barracks.airPower = 4;
		temple.airPower = 3;
		city.AddBuilding(barracks);
		city.AddBuilding(temple);
		var fighter = Spawn(human, "Fighter", target);
		fighter.StartAirSuperiority();
		Spawn(human, "Mobile SAM", target);
		var bomber = Spawn(enemy, "Bomber", LandAt(4));
		bomber.unitType.defense = 2;
		var random = new Rolls((100, 49), (9, 1));
		Assert.Equal(AirDefense.Outcome.TurnedBack, AirDefense.Defend(gameData, bomber, target, random));
		Assert.False(fighter.hasInterceptedThisTurn);
		Assert.Contains(bomber, gameData.mapUnits);
		random.AssertSpent();
	}

	private sealed class Rolls(params (int bound, int value)[] values) : Random {
		private int index;
		public override int Next(int maxValue) {
			Assert.True(index < values.Length, $"Unexpected draw with bound {maxValue}");
			var (bound, value) = values[index++];
			Assert.Equal(bound, maxValue);
			Assert.InRange(value, 0, bound - 1);
			return value;
		}
		public override double NextDouble() => throw new InvalidOperationException("Unexpected fractional draw");
		public void AssertSpent() => Assert.Equal(values.Length, index);
	}

	[Theory]
	[InlineData(0, 10)]
	[InlineData(1, 20)]
	[InlineData(2, 30)]
	[InlineData(3, 40)]
	public void GunsUseThePlanesRankAndFireBeforeFighters(int rank, int resistance) {
		Tile target = HumanCityTile();
		Spawn(human, "Mobile SAM", target);
		Spawn(human, "Mobile SAM", target);
		var fighter = Spawn(human, "Fighter", target);
		fighter.StartAirSuperiority();
		var bomber = Spawn(enemy, "Bomber", LandAt(4));
		bomber.unitType.defense = 2;
		bomber.experienceLevel = gameData.experienceLevels[rank];
		bomber.hitPointsRemaining = 1;
		var random = new Rolls((resistance + 4, resistance - 1), (resistance + 4, resistance));
		Assert.Equal(AirDefense.Outcome.ShotDown, AirDefense.Defend(gameData, bomber, target, random));
		Assert.False(fighter.hasInterceptedThisTurn);
		Assert.DoesNotContain(bomber, gameData.mapUnits);
		random.AssertSpent();
	}

	[Fact]
	public void FifthGunReplacesTheFirstWeakerSlot() {
		Tile target = LandAt(3);
		var guns = new[] { "Warrior", "Spearman", "Infantry", "Archer", "Mobile SAM" }
			.Select(name => Spawn(enemy, name, target)).ToArray();
		int[] powers = [3, 1, 5, 6, 4];
		for (int i = 0; i < guns.Length; i++)
			guns[i].unitType.airDefense = powers[i];
		Assert.Equal([guns[4], guns[1], guns[2], guns[3]], AirDefense.AntiAircraft(target, human));
	}

	[Fact]
	public void PatrolsRollSeparatelyAndOnlyTheEngagedFighterIsSpent() {
		Tile target = HumanCityTile();
		var first = Spawn(human, "Fighter", target);
		var second = Spawn(human, "Jet Fighter", target);
		foreach (var unit in new[] { first, second }) {
			unit.StartAirSuperiority();
			unit.OnBeginTurn();
		}
		second.wonWithoutPromotion = true;
		second.experienceLevel = gameData.experienceLevels[1];
		var bomber = Spawn(enemy, "Stealth Bomber", LandAt(4));
		bomber.hitPointsRemaining = 1;
		var random = new PatrolRolls();
		Assert.Equal(AirDefense.Outcome.ShotDown, AirDefense.Defend(gameData, bomber, target, random));
		Assert.False(first.hasInterceptedThisTurn);
		Assert.True(first.onAirSuperiority);
		Assert.True(first.movementPoints.canMove);
		Assert.True(second.hasInterceptedThisTurn);
		Assert.False(second.onAirSuperiority);
		Assert.False(second.movementPoints.canMove);
		Assert.Same(gameData.experienceLevels[2], second.experienceLevel);
		Assert.Equal(2, random.attempts);
		Assert.Equal(1, random.rounds);
	}

	private sealed class PatrolRolls : Random {
		public int attempts, rounds;
		public override int Next(int maxValue) {
			Assert.Equal(100, maxValue);
			return ++attempts == 1 ? 5 : 4;
		}
		public override double NextDouble() {
			rounds++;
			return 0;
		}
	}

	[Theory]
	[InlineData(24, 340, false)]
	[InlineData(565, 341, true)]
	public void AirDuelUsesConquestsRoundThreshold(int seed, int draw, bool intercepted) {
		var fighter = Spawn(human, "Fighter", HumanCityTile());
		var bomber = Spawn(enemy, "Bomber", LandAt(4));
		fighter.unitType.attack = 2;
		bomber.unitType.defense = 1;
		fighter.hitPointsRemaining = bomber.hitPointsRemaining = 1;
		var reference = new GameRandom((ulong)seed, true);
		Assert.Equal(draw, reference.Next(1024));
		var random = new GameRandom((ulong)seed, true);
		Assert.Same(intercepted ? bomber : fighter, AirDefense.Dogfight(fighter, bomber, random));
		Assert.Equal(reference.State, random.State);
	}

	[Fact]
	public void AShortRangePatrolCoversTheAdjacentTile() {
		var fighter = Spawn(human, "Fighter", HumanCityTile());
		fighter.unitType.operationalRange = 1;
		Assert.Equal(1, fighter.InterceptRange());
		fighter.unitType.operationalRange = 0;
		Assert.Equal(0, fighter.InterceptRange());
	}

	[Fact]
	public void AtMostFourGunsShootAtAPlane() {
		Tile target = LandAt(2);
		for (int i = 0; i < 6; ++i) {
			Spawn(enemy, "Mobile SAM", target);
		}
		Spawn(enemy, "Warrior", target);

		Assert.Equal(AirDefense.MaxAntiAircraftShots, AirDefense.AntiAircraft(target, human).Count);
		Assert.All(AirDefense.AntiAircraft(target, human), u => Assert.Equal("Mobile SAM", u.unitType.name));
	}

	[Fact]
	public void TheDogfightEndsWithOnePlaneDown() {
		MapUnit fighter = Spawn(human, "Fighter", HumanCityTile());
		MapUnit bomber = Spawn(enemy, "Bomber", LandAt(5));

		MapUnit loser = AirDefense.Dogfight(fighter, bomber, new Random(7));

		Assert.Equal(0, loser.hitPointsRemaining);
		MapUnit winner = loser == fighter ? bomber : fighter;
		Assert.True(winner.hitPointsRemaining > 0);
	}

	[Fact]
	public void PlanesRebaseToOurCitiesWithinSixTimesTheirRange() {
		MapUnit fighter = Spawn(human, "Fighter", HumanCityTile());
		Tile other = LandAt(8);
		CityInteractions.BuildCity(other, human, "Forward");

		Assert.True(fighter.CanRebaseTo(other));
		Assert.False(fighter.CanRebaseTo(LandAt(9)));

		fighter.Rebase(other);

		Assert.Same(other, fighter.location);
		Assert.Contains(fighter, other.unitsOnTile);
		Assert.False(fighter.movementPoints.canMove);
	}

	[Fact]
	public void CarriersTakePlanesAndCarryThem() {
		MapUnit fighter = Spawn(human, "Fighter", HumanCityTile());
		Tile sea = gameData.map.tiles.First(t => t.IsWater() && t.DistanceTo(fighter.location) <= 10);
		MapUnit carrier = Spawn(human, "Carrier", sea);

		Assert.True(carrier.CanTransport());
		Assert.True(fighter.CanRebaseTo(sea));
		fighter.Rebase(sea);

		Assert.Same(carrier, fighter.AirBaseCarrier());
		Assert.Equal(carrier.Capacity() - 1, carrier.FreeCapacity());
		fighter.OnBeginTurn();
		fighter.StartAirSuperiority();
		MapUnit bomber = Spawn(enemy, "Bomber", LandAt(5));
		Assert.Same(fighter, AirDefense.Interceptor(gameData, bomber, sea));
	}

	[Fact]
	public void TheAIBombsTheEnemyNearestItsCities() {
		Tile enemyCity = LandAt(9);
		CityInteractions.BuildCity(enemyCity, enemy, "Target");
		Tile near = LandAt(2);
		Spawn(enemy, "Warrior", near);
		Tile ours = HumanCityTile();
		MapUnit bomber = Spawn(human, "Bomber", ours);
		human.tileKnowledge.AddTilesToKnown(gameData.map.tiles, recomputeActiveTiles: true);

		Tile target = C7Engine.AI.UnitAI.AirAI.BombingTarget(gameData, human, bomber, [enemy]);

		Assert.Same(near, target);
	}

	[Fact]
	public async Task TheAIStrikesFactoriesWithSmartWeaponsOnceTheFieldIsClear() {
		City rich = CityInteractions.BuildCity(LandAt(5), enemy, "Rich");
		City poor = CityInteractions.BuildCity(LandAt(7), enemy, "Poor");
		rich.AddBuilding(gameData.Buildings.Find(b => b.name == "Factory"));
		poor.AddBuilding(gameData.Buildings.Find(b => b.name == "Temple"));
		MapUnit guard = Spawn(enemy, "Infantry", rich.location);
		MapUnit f15 = Spawn(human, "F-15", HumanCityTile());
		human.tileKnowledge.activeTiles.UnionWith(gameData.map.tiles);
		Tile Precise(Tile ordinary) => AirAI.PrecisionTarget(human, f15, [enemy], ordinary);

		Assert.Null(Precise(null));
		human.knownTechs.Add(gameData.techs.First(t => t.EnablesPrecisionBombing).id);
		Assert.Same(rich.location, Precise(null));
		Assert.Same(rich.location, Precise(poor.location));
		// Troops in the open come first, and the garrison of our objective.
		Assert.Null(Precise(LandAt(2)));
		human.campaign = new CampaignPlan(enemy.id, rich.id, human.cities[0].id, gameData.turn, false);
		Assert.Null(Precise(rich.location));
		Assert.Same(poor.location, Precise(null));
		human.campaign = null;
		// An unseen city is no target.
		human.tileKnowledge.activeTiles.Remove(rich.location);
		Assert.Same(poor.location, Precise(null));
		human.tileKnowledge.activeTiles.UnionWith(gameData.map.tiles);
		Assert.Null(AirAI.PrecisionTarget(human, Spawn(human, "Bomber", HumanCityTile()), [enemy], null));

		// A lone fighter guards its base. With another on watch it goes.
		C7GameData.UnitAI wing = new AirAI();
		f15.OnBeginTurn();
		await wing.PlayTurn(human, f15);
		Assert.True(f15.onAirSuperiority);
		Spawn(human, "Fighter", HumanCityTile()).StartAirSuperiority();

		for (int i = 0; i < 40 && rich.GetBuildings().Any(b => b.building.name == "Factory"); i++) {
			f15.OnBeginTurn();
			human.tileKnowledge.activeTiles.UnionWith(gameData.map.tiles);
			await wing.PlayTurn(human, f15);
		}
		Assert.DoesNotContain(rich.GetBuildings(), b => b.building.name == "Factory");
		Assert.Equal(guard.maxHitPoints, guard.hitPointsRemaining);
	}

	[Fact]
	public async Task AnAIFighterFliesAirSuperiority() {
		MapUnit fighter = Spawn(enemy, "Fighter", LandAt(4));
		C7GameData.UnitAI ai = new C7Engine.AI.UnitAI.AirAI();

		await ai.PlayTurn(enemy, fighter);

		Assert.True(fighter.onAirSuperiority);
	}

	[Fact]
	public void CoastalDefenseProtectsTheGarrisonOnlyAgainstShipsWhileActive() {
		City city = CityInteractions.BuildCity(LandAt(5), enemy, "Target");
		var coastal = gameData.Buildings.Single(b => b.civilopediaEntry == "BLDG_Coastal_Fortress");
		var defender = Spawn(enemy, "Spearman", city.location);
		var ship = Spawn(human, "Frigate", HumanCityTile());
		var artillery = Spawn(human, "Catapult", HumanCityTile());
		var bomber = Spawn(human, "Bomber", HumanCityTile());
		double Defense(MapUnit attacker) => defender.StrengthVersus(attacker, CombatRole.BombardDefense, null);
		double before = Defense(ship);
		city.AddBuilding(coastal);
		Assert.Equal(before + defender.unitType.defense * .5, Defense(ship), 8);
		Assert.Equal(before, Defense(artillery), 8);
		Assert.Equal(before, Defense(bomber), 8);
		Assert.Equal(before, Defense(MapUnit.NONE), 8);
		Assert.Equal(8, ship.BombardFortification(city).building.navalBombardDefense);
		coastal.renderedObsoleteBy = gameData.techs.First();
		enemy.knownTechs.Add(coastal.renderedObsoleteBy.id);
		Assert.Equal(before, Defense(ship), 8);
		Assert.Null(ship.BombardFortification(city));
	}

	[Fact]
	public void ImprovementsUseWholeDefenseAfterTerrainBonuses() {
		Tile tile = LandAt(2);
		tile.overlays.Clear();
		tile.overlayTerrainType.defenseBonus = new StrengthBonus("Terrain", 0.1);
		var gun = Spawn(human, "Artillery", HumanCityTile());
		gun.unitType.bombard = 12;
		// 16 * 110 / 100 = 17. The defense wins floor(1024 * 17 / 29) rolls.
		Assert.Equal(424 / 1024.0, gun.StaticBombardChance(tile, 16));
	}

	private sealed class Raid(int expectedBound, int target) : Random {
		public int choices;
		public override int Next(int maxValue) {
			if (choices++ > 0) return 0;
			Assert.Equal(expectedBound, maxValue);
			return target;
		}
		public override double NextDouble() => 0;
	}

	[Theory]
	[InlineData(4, 4, 0)]
	[InlineData(5, 5, 1)]
	[InlineData(8, 5, 2)]
	[InlineData(9, 6, 5)]
	public async Task OrdinaryRaidChoosesOneTargetBeforeTheSalvo(int stackSize, int bound, int choice) {
		var city = CityInteractions.BuildCity(LandAt(2), enemy, "Target");
		city.residents.Add(new CityResident { city = city, tileWorked = Tile.NONE });
		var barracks = gameData.Buildings.Single(b => b.name == "Barracks");
		city.AddBuilding(barracks);
		var troops = Enumerable.Range(0, stackSize).Select(_ => Spawn(enemy, "Warrior", city.location)).ToList();
		var bomber = Spawn(human, "Bomber", HumanCityTile());
		bomber.unitType.rateOfFire = 1;
		int before = troops.Sum(t => t.hitPointsRemaining);
		var previous = C7GameData.GameData.rng;
		try {
			var random = new Raid(bound, choice);
			C7GameData.GameData.rng = random;
			await bomber.Bombard(city.location);
			Assert.True(random.choices > 0);
			Assert.Equal(choice == 0 ? 1 : 2, city.residents.Count);
			Assert.Equal(choice != 1, city.GetBuildings().Any(b => b.building == barracks));
			Assert.Equal(choice >= 2 ? 1 : 0, before - troops.Sum(t => t.hitPointsRemaining));
			Assert.False(bomber.movementPoints.canMove);
		} finally {
			C7GameData.GameData.rng = previous;
		}
	}

	[Fact]
	public void PortTargetsDependOnTheAttackersDomainAndTheVictimsLethalFlag() {
		Tile port = CityInteractions.BuildCity(LandAt(4), enemy, "Harbor").location;
		var guard = Spawn(enemy, "Infantry", port);
		var ship = Spawn(enemy, "Galley", port);
		var aircraft = Spawn(enemy, "Fighter", port);
		var gun = Spawn(human, "Artillery", HumanCityTile());
		var bomber = Spawn(human, "Bomber", HumanCityTile());
		var frigate = Spawn(human, "Frigate", HumanCityTile());
		Assert.Same(guard, port.FindTopDefenderForBombard(gun));
		Assert.Same(aircraft, port.FindTopDefenderForBombard(bomber));
		Assert.Same(ship, port.FindTopDefenderForBombard(frigate));
		ship.hitPointsRemaining = aircraft.hitPointsRemaining = 1;
		frigate.unitType.isSeaBombardmentLethal = false;
		frigate.unitType.isLandBombardmentLethal = true;
		Assert.Same(aircraft, port.FindTopDefenderForBombard(frigate));
		frigate.unitType.isSeaBombardmentLethal = true;
		frigate.unitType.isLandBombardmentLethal = false;
		Assert.Same(ship, port.FindTopDefenderForBombard(frigate));
		Assert.Equal(853 / 1024.0, MapUnit.RoundWinChance(2, 1, shipInPort: true));
	}

	[Fact]
	public async Task LethalNavalFireSinksAShipAndItsCargoInPort() {
		var city = CityInteractions.BuildCity(LandAt(2), enemy, "Port");
		var guard = Spawn(enemy, "Infantry", city.location);
		var ship = Spawn(enemy, "Galley", city.location);
		ship.hitPointsRemaining = 1;
		var passenger = Spawn(enemy, "Warrior", city.location);
		passenger.loadedOnUnitId = ship.id;
		var gun = Spawn(human, "Frigate", HumanCityTile());
		gun.unitType.bombardRange = 2;
		gun.unitType.isLandBombardmentLethal = false;
		gun.unitType.isSeaBombardmentLethal = true;
		var previous = C7GameData.GameData.rng;
		try {
			C7GameData.GameData.rng = new GameRandom(1154, true);
			await gun.Bombard(city.location);
			Assert.DoesNotContain(ship, gameData.mapUnits);
			Assert.DoesNotContain(passenger, gameData.mapUnits);
			Assert.Equal(guard.maxHitPoints, guard.hitPointsRemaining);
		} finally {
			C7GameData.GameData.rng = previous;
		}
	}

	[Theory]
	[InlineData(0, 1)]
	[InlineData(1, 2)]
	public async Task PrecisionSecondPassRechecksTheCityAfterTheLastBuildingFalls(int roll, int residents) {
		var city = CityInteractions.BuildCity(LandAt(2), enemy, "Target");
		city.residents.Add(new CityResident { city = city, tileWorked = Tile.NONE });
		var barracks = gameData.Buildings.Single(b => b.name == "Barracks");
		city.AddBuilding(barracks);
		var bomber = Spawn(human, "F-15", HumanCityTile());
		human.knownTechs.Add(gameData.techs.First(t => t.CivilopediaEntry == "TECH_Smart_Weapons").id);
		var previous = C7GameData.GameData.rng;
		try {
			var random = new PrecisionRolls(roll);
			C7GameData.GameData.rng = random;
			await bomber.Bombard(city.location, precision: true);
			Assert.Equal(1, random.repeatChecks);
			Assert.DoesNotContain(city.GetBuildings(), b => b.building == barracks);
			Assert.Equal(residents, city.residents.Count);
			Assert.False(bomber.movementPoints.canMove);
		} finally {
			C7GameData.GameData.rng = previous;
		}
	}

	private sealed class PrecisionRolls(int roll) : Random {
		public int repeatChecks;
		public override double NextDouble() => 0;
		public override int Next(int maxValue) {
			if (maxValue != 32) return 0;
			repeatChecks++;
			return roll;
		}
	}

	[Fact]
	public async Task NavalSalvoRetriesAgainstFortificationsUntilFirstHit() {
		var city = CityInteractions.BuildCity(LandAt(2), enemy, "Harbor");
		var fort = gameData.Buildings.Single(b => b.civilopediaEntry == "BLDG_Coastal_Fortress");
		city.AddBuilding(fort);
		var guard = Spawn(enemy, "Spearman", city.location);
		var ship = Spawn(human, "Frigate", HumanCityTile());
		ship.unitType.bombardRange = 2;
		ship.unitType.rateOfFire = 3;
		ship.unitType.bombard = 8;
		float moves = ship.movementPoints.remaining;
		var previous = C7GameData.GameData.rng;
		try {
			var random = new Salvo();
			C7GameData.GameData.rng = random;
			await ship.Bombard(city.location);
			Assert.Equal(2, random.shots);
			Assert.Equal(moves - 1, ship.movementPoints.remaining);
			Assert.True(ship.hasAttackedThisTurn);
			Assert.Null(ship.BombardFortification(city));
			Assert.Equal(guard.maxHitPoints, guard.hitPointsRemaining);
		} finally {
			C7GameData.GameData.rng = previous;
		}
	}

	private sealed class Salvo : Random {
		public int shots;
		public override double NextDouble() => ++shots == 1 ? .99999 : 0;
	}

	[Fact]
	public void LandAndNavalBombardmentTargetTheirOwnFortifications() {
		City city = CityInteractions.BuildCity(LandAt(5), enemy, "Target");
		var walls = gameData.Buildings.Single(b => b.civilopediaEntry == "BLDG_Walls");
		var coastal = gameData.Buildings.Single(b => b.civilopediaEntry == "BLDG_Coastal_Fortress");
		city.AddBuilding(walls);
		city.AddBuilding(coastal);
		MapUnit catapult = Spawn(human, "Catapult", HumanCityTile());
		MapUnit frigate = Spawn(human, "Frigate", HumanCityTile());
		Assert.Same(walls, catapult.BombardFortification(city).building);
		Assert.Same(coastal, frigate.BombardFortification(city).building);
		Assert.Null(Spawn(human, "Bomber", HumanCityTile()).BombardFortification(city));
		Assert.True(city.HasWalls());
		while (city.residents.Count <= gameData.rules.MaximumLevel1CitySize)
			city.residents.Add(new CityResident { city = city });
		Assert.False(city.HasWalls());
		Assert.Null(catapult.BombardFortification(city));
		Assert.Same(coastal, frigate.BombardFortification(city).building);
	}

	[Fact]
	public async Task PrecisionStrikeWithoutDestructibleBuildingsTargetsResidentsButSparesTheLastOne() {
		City city = CityInteractions.BuildCity(LandAt(5), enemy, "Target");
		city.residents.Add(new CityResident { city = city, tileWorked = Tile.NONE });
		city.AddBuilding(gameData.Buildings.First(b => b.greatWonderProperties != null));
		city.AddBuilding(gameData.Buildings.First(b => b.isSmallWonder));
		int buildings = city.constructed_buildings.Count;
		Assert.Empty(city.BombardableBuildings());
		gameData.rules.CitizenDefensiveBonus = 0;
		gameData.rules.BuildingDefensiveBonus = 0;
		MapUnit bomber = Spawn(human, "F-15", HumanCityTile());
		await bomber.Bombard(city.location, precision: true);
		Assert.False(bomber.hasAttackedThisTurn);
		human.knownTechs.Add(gameData.techs.First(t => t.CivilopediaEntry == "TECH_Smart_Weapons").id);
		var previous = C7GameData.GameData.rng;
		try {
			C7GameData.GameData.rng = new GameRandom(1154, true);
			await bomber.Bombard(city.location, precision: true);
		} finally {
			C7GameData.GameData.rng = previous;
		}
		Assert.True(bomber.hasAttackedThisTurn);
		Assert.Single(city.residents);
		Assert.Equal(buildings, city.constructed_buildings.Count);
		var distant = Spawn(human, "Catapult", HumanCityTile());
		await distant.Bombard(city.location);
		Assert.False(distant.hasAttackedThisTurn);
		Assert.Single(city.residents);
		await Spawn(human, "Catapult", city.location.neighbors.Values.First(t => t.IsLand())).Bombard(city.location);
		Assert.Single(city.residents);
	}

	[Fact]
	public void PrecisionOrderDoesNotFollowAChangedCityOwnerEvenAtWar() {
		var tile = LandAt(5);
		var city = CityInteractions.BuildCity(tile, enemy, "Target");
		var plane = Spawn(human, "F-15", HumanCityTile());
		human.knownTechs.Add(gameData.techs.First(t => t.EnablesPrecisionBombing).id);
		var order = new MsgAirMission(plane, tile, UnitAction.PrecisionBombing);
		var third = gameData.players.First(p => !p.isHuman && !p.isBarbarians && p != enemy);
		human.EnsureRelationshipExists(third);
		third.EnsureRelationshipExists(human);
		human.DeclareWarOn(third, gameData.turn);
		city.owner = third;
		Assert.True(plane.CanPrecisionBombTile(tile));
		order.process();
		Assert.True(plane.CanFlyMission());
	}

	[Fact]
	public async Task PrecisionBombingStrikesTheBuildingsOverTheGarrison() {
		Tile cityTile = LandAt(5);
		City city = CityInteractions.BuildCity(cityTile, enemy, "Target");
		city.AddBuilding(gameData.Buildings.Find(b => b.name == "Barracks"));
		MapUnit guard = Spawn(enemy, "Infantry", cityTile);
		MapUnit f15 = Spawn(human, "F-15", HumanCityTile());
		Assert.False(f15.CanPrecisionBombTile(cityTile));

		human.knownTechs.Add(gameData.techs.First(t => t.CivilopediaEntry == "TECH_Smart_Weapons").id);
		Assert.True(f15.CanPrecisionBombTile(cityTile));

		bool HasBarracks() => city.GetBuildings().Any(b => b.building.name == "Barracks");
		for (int i = 0; i < 30 && HasBarracks(); i++) {
			f15.OnBeginTurn();
			await f15.Bombard(cityTile, precision: true);
			Assert.Equal(guard.maxHitPoints, guard.hitPointsRemaining);
		}
		Assert.False(HasBarracks());
	}

	[Fact]
	public void ReconSurvivesMovementAndReloadButEndsWithTheObserversTurn() {
		var plane = Spawn(human, "Fighter", HumanCityTile());
		var target = LandAt(5);
		plane.Recon(target);
		human.tileKnowledge.RecomputeActiveTiles();
		Assert.True(human.tileKnowledge.isActiveTile(target));
		var restored = SaveGame.FromGameData(gameData).Clone().ToGameData(fixture.behaviors);
		EngineStorage.InitializeGameDataForTests(restored);
		var observer = restored.GetPlayer(human.id);
		var tile = restored.map.tileAt(target.XCoordinate, target.YCoordinate);
		Assert.True(observer.tileKnowledge.isActiveTile(tile));
		TurnHandling.OnEndTurn(observer);
		Assert.False(observer.tileKnowledge.isActiveTile(tile));
		Assert.True(observer.tileKnowledge.isTileKnown(tile));
	}

	[Fact]
	public async Task SpareFighterSpotsForASameTurnStrikeWithoutGivingUpAirCover() {
		var bomber = Spawn(human, "Bomber", HumanCityTile());
		var guard = Spawn(human, "Fighter", bomber.location);
		var target = LandAt(5);
		CityInteractions.BuildCity(target, enemy, "Front");
		Spawn(enemy, "Infantry", target);
		human.tileKnowledge.AddTileToKnown(target, true);
		Assert.False(human.tileKnowledge.isActiveTile(target));
		var assigned = new System.Collections.Generic.HashSet<MapUnit>();
		await AirAI.SupportAssaults(human, assigned, [target]);
		Assert.Empty(assigned);
		guard.StartAirSuperiority();
		var scout = Spawn(human, "Fighter", bomber.location);
		await AirAI.SupportAssaults(human, assigned, [target]);
		Assert.Contains(scout, assigned);
		Assert.Contains(bomber, assigned);
		Assert.True(bomber.hasAttackedThisTurn);
		Assert.True(guard.onAirSuperiority);
	}

	[Fact]
	public void UnknownCityDoesNotDirectReconOrRebasing() {
		var scout = Spawn(human, "Fighter", HumanCityTile());
		var target = LandAt(5);
		CityInteractions.BuildCity(target, enemy, "Hidden");
		human.tileKnowledge.knownTiles.Remove(target);
		Assert.Null(AirAI.ReconTarget(human, scout, [enemy]));
		human.tileKnowledge.AddTileToKnown(target, true);
		Assert.Same(target, AirAI.ReconTarget(human, scout, [enemy]));
	}

	[Fact]
	public async Task ConventionalMissileSupportsAnAssaultAgainstVisibleFlak() {
		var missile = Spawn(human, "Cruise Missile", HumanCityTile());
		var target = LandAt(3);
		var defender = Spawn(enemy, "Infantry", target);
		defender.unitType.airDefense = 5;
		var assigned = new System.Collections.Generic.HashSet<MapUnit>();
		Assert.Null(MissileAI.CruiseMissileTarget(gameData, human, missile, [enemy]));
		human.tileKnowledge.AddTileToKnown(target, true);
		await AirAI.SupportAssaults(human, assigned, [target]);
		Assert.Empty(assigned);
		Spawn(human, "Fighter", HumanCityTile()).Recon(target);
		await AirAI.SupportAssaults(human, assigned, [target]);
		Assert.Contains(missile, assigned);
		Assert.DoesNotContain(missile, human.units);
	}

	[Fact]
	public void ReconShowsTheSquareAndAroundIt() {
		MapUnit fighter = Spawn(human, "Fighter", HumanCityTile());
		Tile target = LandAt(5);

		fighter.Recon(target);

		Assert.Contains(target, human.tileKnowledge.AllKnownTiles());
		Assert.False(fighter.movementPoints.canMove);
	}
}
