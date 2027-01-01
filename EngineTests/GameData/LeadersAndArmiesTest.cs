using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using C7Engine;
using C7GameData;
using C7GameData.Save;
using EngineTests.Utils;
using Xunit;

namespace EngineTests.GameData;

// Civ3's military great leaders and armies: an elite unit's victory can
// produce a leader, a leader can create an army or finish a building, and an
// army carries up to three units that move and fight as one.
public class LeadersAndArmiesTest : IClassFixture<SaveGameFixture>, IDisposable {
	private readonly C7GameData.GameData gameData;
	private readonly SaveGameFixture fixture;
	private readonly Player us;
	private readonly Player them;
	private readonly Player barbarians;
	private readonly Random originalRng = C7GameData.GameData.rng;

	private class FixedRandom(double value) : Random {
		public override double NextDouble() => value;
	}

	// Returns the given values in order, then the last one forever.
	private class SequenceRandom(params double[] values) : Random {
		private int next;
		public override double NextDouble() => values[Math.Min(next++, values.Length - 1)];
	}

	public LeadersAndArmiesTest(SaveGameFixture fixture) {
		this.fixture = fixture;
		EngineStorage.animationsEnabled = false;
		// Engine message queue is static; parallelization is disabled repo-wide (XunitSettings.cs)
		EngineStorage.messagesToUI.Clear();
		gameData = fixture.saveGame.Clone().ToGameData(fixture.behaviors);
		EngineStorage.InitializeGameDataForTests(gameData);
		// AI players avoid the human-only "unexplored tile" movement rules.
		us = gameData.players.First(p => !p.isHuman && !p.isBarbarians);
		them = gameData.players.First(p => p != us && !p.isHuman && !p.isBarbarians);
		barbarians = gameData.players.First(p => p.isBarbarians);
		us.DeclareWarOn(them, 0);
	}

	public void Dispose() {
		C7GameData.GameData.rng = originalRng;
		EngineStorage.messagesToUI.Clear();
	}

	private UnitPrototype Unit(string name) => gameData.unitPrototypes.Find(u => u.name == name);

	private MapUnit Spawn(Player owner, string unitName, Tile tile) {
		MapUnit unit = gameData.SpawnUnit(owner, Unit(unitName), tile);
		unit.hitPointsRemaining = unit.maxHitPoints;
		unit.OnBeginTurn();
		return unit;
	}

	private void MakeElite(MapUnit unit) {
		ExperienceLevel elite = gameData.experienceLevels.Last();
		unit.experienceLevel = elite;
		unit.experienceLevelKey = elite.key;
		unit.hitPointsRemaining = unit.maxHitPoints;
	}

	private static bool IsFree(Tile t) => t.IsLand() && t.unitsOnTile.Count == 0 && !t.HasCity();

	// Two adjacent empty land tiles away from everyone's cities and units.
	private (Tile from, Tile to, TileDirection direction) Battlefield() {
		foreach (Tile from in gameData.map.tiles.Where(IsFree)) {
			if (from.neighbors.Values.Any(n => n.unitsOnTile.Count > 0 || n.HasCity()))
				continue;
			foreach (KeyValuePair<TileDirection, Tile> neighbor in from.neighbors) {
				if (IsFree(neighbor.Value) && neighbor.Value.neighbors.Values.All(n => n == from || n.unitsOnTile.Count == 0))
					return (from, neighbor.Value, neighbor.Key);
			}
		}
		throw new Exception("no free land for a battle");
	}

	private City Found(Player owner, string name) {
		Tile site = gameData.map.tiles
			.Where(t => IsFree(t) && t.cityAtTile == null)
			.First(t => gameData.cities.All(c => c.location.DistanceTo(t) >= 3));
		return CityInteractions.BuildCity(site, owner, name);
	}

	private void GiveCities(Player owner, int count) {
		while (owner.cities.Count < count) {
			Found(owner, $"City {owner.cities.Count}");
		}
	}

	// An army in one of our cities with the given units loaded into it.
	private MapUnit ArmyWith(City city, params string[] units) {
		MapUnit army = Spawn(us, "Army", city.location);
		foreach (string name in units) {
			Spawn(us, name, city.location).BoardTransport(army);
		}
		return army;
	}

	[Fact]
	public void ImportedArmyUsesItsSlowestMemberAfterPassengersLoad() {
		var army = ArmyWith(Found(us, "Base"), "Horseman", "Warrior");
		var save = SaveGame.FromGameData(gameData);
		var saved = save.Units.Single(u => u.id == army.id);
		var ids = new Dictionary<int, ID> { [0] = saved.id };
		foreach (var passenger in save.Units.Where(u => u.loadedOnUnitId == saved.id)) {
			passenger.loadedOnUnitId = null;
			ImportCiv3.RestoreCarrier(passenger, 0, ids);
		}
		saved.civ3MovementSpent = 1.25f;
		var loaded = save.Clone().ToGameData(fixture.behaviors).mapUnits.Single(u => u.id == army.id);
		Assert.Equal(2, loaded.ArmyMembers().Count);
		Assert.Equal(0.75f, loaded.movementPoints.remaining);
	}

	[Theory]
	[InlineData(-1)]
	[InlineData(0)]
	[InlineData(7)]
	public void MissingOrSelfCarrierDoesNotLoadAUnit(int carrierId) {
		var unit = new SaveUnit { id = new ID("Army", 1) };
		ImportCiv3.RestoreCarrier(unit, carrierId, new Dictionary<int, ID> { [0] = unit.id });
		Assert.Null(unit.loadedOnUnitId);
	}

	[Fact]
	public void LeadersAndArmiesAreImported() {
		Assert.True(Unit("Leader").isLeader);
		Assert.Contains(UnitAction.BuildArmy, Unit("Leader").actions);
		Assert.Contains(UnitAction.HurryBuilding, Unit("Leader").actions);
		Assert.True(Unit("Army").isArmy);
		Assert.False(Unit("Army").actions.Contains(UnitAction.Unload));
		Assert.False(Unit("Warrior").isLeader);
		Assert.False(Unit("Warrior").isArmy);

		Assert.Equal("Leader", gameData.rules.BattleCreatedUnit);
		Assert.Equal("Army", gameData.rules.BuildArmyUnit);
		Assert.Equal(4, gameData.rules.CitiesNeededToSupportAnArmy);
		Assert.Equal("Trajan", gameData.civilizations.Find(c => c.name == "Rome").greatLeaderNames[0]);
	}

	[Fact]
	public void SecondVictoryAfterMissedPromotionSurvivesSaving() {
		var (from, to, _) = Battlefield();
		var unit = Spawn(us, "Warrior", from);
		var enemy = Spawn(them, "Warrior", to);
		C7GameData.GameData.rng = new FixedRandom(.99);
		unit.RollToPromote(enemy);
		Assert.True(unit.wonWithoutPromotion);
		var loaded = SaveGame.FromGameData(gameData).Clone().ToGameData(fixture.behaviors);
		EngineStorage.InitializeGameDataForTests(loaded);
		unit = loaded.mapUnits.Single(u => u.id == unit.id);
		enemy = loaded.mapUnits.Single(u => u.id == enemy.id);
		C7GameData.GameData.rng = new FixedRandom(.99);
		unit.RollToPromote(enemy);
		Assert.Same(loaded.experienceLevels[^2], unit.experienceLevel);
		Assert.False(unit.wonWithoutPromotion);
		unit.RollToPromote(enemy);
		unit.OnBeginTurn();
		unit.RollToPromote(enemy);
		Assert.Same(loaded.experienceLevels[^2], unit.experienceLevel);
	}

	[Theory]
	[InlineData(true, .04, false)]
	[InlineData(true, .03, true)]
	[InlineData(false, .04, true)]
	public void DefenseHalvesMilitaryLeaderOdds(bool defending, double roll, bool expected) {
		var (from, to, _) = Battlefield();
		var hero = Spawn(us, "Swordsman", from);
		MakeElite(hero);
		var enemy = Spawn(them, "Warrior", to);
		C7GameData.GameData.rng = new FixedRandom(roll);
		hero.RollForLeader(enemy, defending);
		Assert.Equal(expected, hero.hasProducedLeader);
	}

	[Fact]
	public void ScientificLeaderBlocksMilitaryLeaderUntilUsed() {
		var (from, to, _) = Battlefield();
		var hero = Spawn(us, "Swordsman", from);
		MakeElite(hero);
		var enemy = Spawn(them, "Warrior", to);
		var scientist = Spawn(us, "Leader", from);
		scientist.isScientificLeader = true;
		C7GameData.GameData.rng = new FixedRandom(0);
		hero.RollForLeader(enemy, false);
		Assert.False(hero.hasProducedLeader);
		scientist.RemoveFromPlay();
		hero.RollForLeader(enemy, false);
		Assert.True(hero.hasProducedLeader);
	}

	[Fact]
	public void ArmyMembersRollForEveryPromotionAndPreventFastRetreat() {
		GiveCities(us, 1);
		var army = ArmyWith(us.cities[0], "Warrior");
		var fighter = army.ArmyMembers().Single();
		var enemy = Spawn(them, "Horseman", army.location.neighbors.Values.First(t => t.IsLand()));
		Assert.Equal(0, enemy.RetreatChance(army, true));
		var rank = fighter.experienceLevel;
		C7GameData.GameData.rng = new FixedRandom(.99);
		fighter.RollToPromote(enemy);
		fighter.RollToPromote(enemy);
		Assert.Same(rank, fighter.experienceLevel);
		C7GameData.GameData.rng = new FixedRandom(0);
		fighter.RollToPromote(enemy);
		Assert.NotSame(rank, fighter.experienceLevel);
	}

	[Fact]
	public void ArmyPillagesWithoutLosingMoves() {
		var (from, _, _) = Battlefield();
		var army = Spawn(us, "Army", from);
		Spawn(us, "Horseman", from).BoardTransport(army);
		army.OnBeginTurn();
		from.overlays.Add(gameData.terrainImprovements.Find(i => i.key == Tile.TileOverlays.ROAD));
		Assert.True(army.Pillage());
		Assert.Equal(3, army.movementPoints.remaining);
		Spawn(us, "Warrior", from).BoardTransport(army);
		Assert.Equal(2, army.movementPoints.remaining);
	}

	[Fact]
	public void ArmyMembersRecoverInForeignFields() {
		GiveCities(us, 1);
		GiveCities(them, 1);
		var member = ArmyWith(us.cities[0], "Warrior").ArmyMembers().Single();
		var field = them.cities[0].location.neighbors.Values.First(t => !t.HasCity() && t.OwningPlayer() == them);
		Assert.Equal(1, member.HealRateAt(field));
		us.cities[0].AddBuilding(gameData.Buildings.Find(b => b.HasWonderFlag(SaveBuilding.WonderFlag.AllowsEnemyTerritoryHealing)));
		Assert.Equal(2, member.HealRateAt(field));
	}

	[Fact]
	public async Task AnEliteUnitsVictoryCanProduceALeader() {
		(Tile from, Tile to, TileDirection direction) = Battlefield();
		MapUnit hero = Spawn(us, "Swordsman", from);
		MakeElite(hero);
		Spawn(them, "Warrior", to);
		C7GameData.GameData.rng = new FixedRandom(0);

		await hero.Move(direction);

		MapUnit leader = us.units.Single(u => u.unitType.isLeader);
		Assert.Equal(from, leader.location);
		Assert.Equal(us.civilization.greatLeaderNames.FirstOrDefault() ?? "Leader", leader.name);
		Assert.Equal(1, us.greatLeadersCreated);
		Assert.True(hero.hasProducedLeader);
	}

	[Fact]
	public async Task OnlyUnitsThatWereAlreadyEliteProduceLeaders() {
		(Tile from, Tile to, TileDirection direction) = Battlefield();
		MapUnit veteran = Spawn(us, "Swordsman", from);
		veteran.experienceLevel = gameData.experienceLevels[^2];
		veteran.experienceLevelKey = veteran.experienceLevel.key;
		Spawn(them, "Warrior", to);
		C7GameData.GameData.rng = new FixedRandom(0);

		await veteran.Move(direction);

		// The victory made it elite, but too late for a leader.
		Assert.Equal(gameData.experienceLevels.Last(), veteran.experienceLevel);
		Assert.DoesNotContain(us.units, u => u.unitType.isLeader);
	}

	[Fact]
	public async Task BeatingBarbariansProducesNoLeader() {
		(Tile from, Tile to, TileDirection direction) = Battlefield();
		MapUnit hero = Spawn(us, "Swordsman", from);
		MakeElite(hero);
		Spawn(barbarians, "Warrior", to);
		C7GameData.GameData.rng = new FixedRandom(0);

		await hero.Move(direction);

		Assert.DoesNotContain(us.units, u => u.unitType.isLeader);
	}

	[Fact]
	public async Task ACivilizationHasOneLeaderAtATime() {
		(Tile from, Tile to, TileDirection direction) = Battlefield();
		Spawn(us, "Leader", from);
		MapUnit hero = Spawn(us, "Swordsman", from);
		MakeElite(hero);
		Spawn(them, "Warrior", to);
		C7GameData.GameData.rng = new FixedRandom(0);

		await hero.Move(direction);

		Assert.Single(us.units, u => u.unitType.isLeader);
		Assert.False(hero.hasProducedLeader);
	}

	[Fact]
	public async Task AUnitOnlyProducesOneLeader() {
		(Tile from, Tile to, TileDirection direction) = Battlefield();
		MapUnit hero = Spawn(us, "Swordsman", from);
		MakeElite(hero);
		hero.hasProducedLeader = true;
		Spawn(them, "Warrior", to);
		C7GameData.GameData.rng = new FixedRandom(0);

		await hero.Move(direction);

		Assert.DoesNotContain(us.units, u => u.unitType.isLeader);
	}

	[Fact]
	public void ALeaderBuildsAnArmyWhenTheCivilizationCanSupportIt() {
		GiveCities(us, 4);
		City city = us.cities[0];
		MapUnit leader = Spawn(us, "Leader", city.location);
		Assert.Contains(UnitAction.BuildArmy, leader.GetAvailableActions());

		MapUnit army = leader.BuildArmy();

		Assert.NotNull(army);
		Assert.True(army.IsArmy());
		Assert.Equal(city.location, army.location);
		Assert.DoesNotContain(leader, us.units);
	}

	[Fact]
	public void ALeaderKeepsItselfWhenThereAreTooFewCitiesForAnArmy() {
		GiveCities(us, 3);
		MapUnit leader = Spawn(us, "Leader", us.cities[0].location);

		Assert.Null(leader.BuildArmy());
		Assert.Contains(leader, us.units);
		Assert.DoesNotContain(us.units, u => u.IsArmy());
	}

	[Fact]
	public void ALeaderOnlyActsInOurCities() {
		(Tile from, _, _) = Battlefield();
		MapUnit leader = Spawn(us, "Leader", from);

		Assert.DoesNotContain(UnitAction.BuildArmy, leader.GetAvailableActions());
		Assert.DoesNotContain(UnitAction.HurryBuilding, leader.GetAvailableActions());
	}

	[Fact]
	public void ALeaderFinishesABuildingButNotAGreatWonder() {
		GiveCities(us, 1);
		City city = us.cities[0];
		MapUnit leader = Spawn(us, "Leader", city.location);

		city.SetItemBeingProduced(gameData.Buildings.Find(b => b.IsGreatWonder()));
		Assert.False(leader.CanHurryBuilding());

		city.SetItemBeingProduced(Unit("Warrior"));
		Assert.False(leader.CanHurryBuilding());

		Building barracks = gameData.Buildings.Find(b => b.name == "Barracks");
		city.SetItemBeingProduced(barracks);
		Assert.True(leader.HurryBuilding());
		Assert.Equal(us.ShieldCost(barracks), city.shieldsStored);
		Assert.DoesNotContain(leader, us.units);
	}

	[Fact]
	public void TouchArmyCreationChecksSupportAndConsumesOnlyTheChosenLeader() {
		GiveCities(us, 3);
		var origin = us.cities[0].location;
		var leader = Spawn(us, "Leader", origin);
		Assert.False(TouchForces.Form(gameData, us, gameData.turn, leader, origin));
		GiveCities(us, 4);
		Assert.False(TouchForces.Form(gameData, us, gameData.turn - 1, leader, origin));
		Assert.True(TouchForces.Form(gameData, us, gameData.turn, leader, origin));
		Assert.DoesNotContain(leader, us.units);
		Assert.Single(us.units, u => u.IsArmy());
	}

	[Fact]
	public void TouchArmySuggestionsPreserveManualPicksAndOnlyPreviewEligibleRecruits() {
		var city = Found(us, "Frontier");
		var army = ArmyWith(city, "Horseman");
		var tile = city.location;
		var pick = Spawn(us, "Horseman", tile);
		var fast = Spawn(us, "Horseman", tile);
		var strong = Spawn(us, "Longbowman", tile);
		var guard = Spawn(us, "Pikeman", tile);
		var busy = Spawn(us, "Cavalry", tile);
		busy.isAutomated = true;
		MapUnit[] pool = [busy, Spawn(them, "Cavalry", tile), Spawn(us, "Worker", tile), pick, pick, fast, strong, guard];
		var chosen = new System.Collections.Generic.HashSet<MapUnit> { pick };
		MapUnit[] Suggest(TouchForces.Priority priority) => TouchForces.Suggest(army, pool, chosen, priority);
		Assert.Same(strong, Assert.Single(Suggest(TouchForces.Priority.Attack)));
		Assert.Same(guard, Assert.Single(Suggest(TouchForces.Priority.Defense)));
		Assert.Same(fast, Assert.Single(Suggest(TouchForces.Priority.Speed)));
		Assert.Single(chosen);
		Assert.Single(army.ArmyMembers());
		Assert.All(pool, u => Assert.False(u.IsLoaded()));
		chosen.Add(fast);
		Assert.Empty(Suggest(TouchForces.Priority.Attack));
		chosen.Clear();
		Assert.Equal(new[] { pick, fast }, Suggest(TouchForces.Priority.Speed));
	}

	[Fact]
	public void TouchReinforcementIsAllOrNothingAndUsesTheSelectedArmy() {
		var city = Found(us, "Frontier");
		var tile = city.location;
		var other = ArmyWith(city);
		var army = ArmyWith(city, "Swordsman");
		var members = army.ArmyMembers().ToArray();
		var first = Spawn(us, "Horseman", tile);
		var second = Spawn(us, "Warrior", tile);
		var spare = Spawn(us, "Archer", tile);
		first.isFortified = true;
		bool Add(params MapUnit[] units) => TouchForces.Reinforce(gameData, us, gameData.turn, army, tile,
			members, units.Select(u => new TouchForces.Recruit(u, u.unitType)).ToArray());
		Assert.False(Add(first, first));
		Assert.False(Add(first, second, spare));
		Assert.False(Add(first, Spawn(us, "Worker", tile)));
		Assert.False(Add(first, Spawn(them, "Warrior", tile)));
		spare.isAutomated = true;
		Assert.False(Add(first, spare));
		Assert.False(first.IsLoaded());
		Assert.True(Add(first, second));
		Assert.True(army.IsFull());
		Assert.True(first.IsLoadedIn(army));
		Assert.True(second.IsLoadedIn(army));
		Assert.Empty(other.ArmyMembers());
		Assert.False(TouchRoster.Listed(us, second));
	}

	[Fact]
	public void TouchReinforcementRejectsChangedMembersOrSpentMoves() {
		var city = Found(us, "Frontier");
		var army = ArmyWith(city);
		var candidate = Spawn(us, "Swordsman", city.location);
		var order = new TouchForces.Recruit(candidate, candidate.unitType);
		Assert.True(TouchForces.CanAdd(army, candidate));
		Spawn(us, "Warrior", city.location).BoardTransport(army);
		Assert.False(TouchForces.Reinforce(gameData, us, gameData.turn, army, city.location, [], [order]));
		candidate.movementPoints.onConsumeAll();
		Assert.False(TouchForces.CanAdd(army, candidate));
		Assert.False(candidate.IsLoaded());
	}

	[Fact]
	public void OnlyLandCombatUnitsJoinAnArmyAndOnlyInACity() {
		GiveCities(us, 1);
		City city = us.cities[0];
		MapUnit army = Spawn(us, "Army", city.location);

		Assert.Contains(army, Spawn(us, "Swordsman", city.location).GetTransportsToBoard(city.location));
		Assert.DoesNotContain(army, Spawn(us, "Settler", city.location).GetTransportsToBoard(city.location));
		Assert.DoesNotContain(army, Spawn(us, "Worker", city.location).GetTransportsToBoard(city.location));
		Assert.DoesNotContain(army, Spawn(us, "Catapult", city.location).GetTransportsToBoard(city.location));
		Assert.DoesNotContain(army, Spawn(us, "Leader", city.location).GetTransportsToBoard(city.location));

		(Tile from, _, _) = Battlefield();
		MapUnit fieldArmy = Spawn(us, "Army", from);
		Assert.DoesNotContain(fieldArmy, Spawn(us, "Swordsman", from).GetTransportsToBoard(from));
	}

	[Fact]
	public void AnArmyHoldsThreeUnitsOrFourWithThePentagon() {
		GiveCities(us, 1);
		City city = us.cities[0];
		MapUnit army = ArmyWith(city, "Swordsman", "Swordsman", "Swordsman");
		Assert.True(army.IsFull());
		Assert.DoesNotContain(army, Spawn(us, "Swordsman", city.location).GetTransportsToBoard(city.location));

		city.AddBuilding(gameData.Buildings.Find(b => b.HasWonderFlag(SaveBuilding.WonderFlag.AllowsLargerArmies)));
		Assert.Equal(4, army.Capacity());
		Assert.False(army.IsFull());
	}

	[Fact]
	public async Task UnitsInAnArmyMoveWithItAndNotAlone() {
		GiveCities(us, 1);
		City city = us.cities[0];
		MapUnit army = ArmyWith(city, "Swordsman", "Horseman");
		MapUnit swordsman = army.ArmyMembers()[0];

		Assert.False(swordsman.CanBeActive());
		Tile next = city.location.neighbors.Values.First(t => t.IsLand() && t.unitsOnTile.Count == 0 && !t.HasCity());
		Assert.False(swordsman.CanEnter(next));
		Assert.DoesNotContain(UnitAction.Unload, army.GetAvailableActions());

		// Conquests adds one move to the slowest unit.
		Assert.Equal(2, army.MaxMovementPoints());

		await army.Move(city.location.DirectionTo(next));

		Assert.Equal(next, army.location);
		Assert.All(army.ArmyMembers(), m => Assert.Equal(next, m.location));
		Assert.Equal(2, army.ArmyMembers().Count);
	}

	[Fact]
	public void AnArmyDefendsForItsUnits() {
		GiveCities(us, 1);
		City city = us.cities[0];
		MapUnit army = ArmyWith(city, "Swordsman", "Swordsman");
		MapUnit attacker = Spawn(them, "Warrior", city.location.neighbors.Values.First(t => t.IsLand()));

		Assert.Equal(army, city.location.FindTopDefender(attacker));
		Assert.Equal(army.ArmyMembers().Sum(m => m.hitPointsRemaining), army.CombatHitPoints());
	}

	[Fact]
	public async Task AnArmyFightsWithAllItsHitPointsAndDiesWithItsUnits() {
		(Tile from, Tile to, TileDirection direction) = Battlefield();
		MapUnit army = Spawn(us, "Army", from);
		var members = new List<MapUnit> { Spawn(us, "Swordsman", from), Spawn(us, "Swordsman", from) };
		members.ForEach(m => m.BoardTransport(army));
		army.Wake();
		Spawn(them, "Spearman", to);
		// The attacker loses every round.
		C7GameData.GameData.rng = new FixedRandom(0.999);

		await army.Move(direction);

		// Both swordsmen fought before the army fell, and went down with it.
		Assert.DoesNotContain(army, us.units);
		Assert.All(members, m => Assert.DoesNotContain(m, us.units));
		Assert.All(members, m => Assert.DoesNotContain(m, from.unitsOnTile));
	}

	[Fact]
	public async Task SameBattleAfterConquestsCheckpointConsumesTheSameRolls() {
		var (from, to, _) = Battlefield();
		var attacker = Spawn(us, "Swordsman", from);
		var defender = Spawn(them, "Spearman", to);
		var support = Spawn(them, "Catapult", to);
		var save = SaveGame.FromGameData(gameData);
		save.UseCiv3Random = true;
		save.VictoryConditions.PreserveRandomSeed = true;
		save.RandomState = unchecked((uint)-2063954779);
		var first = save.ToGameData(fixture.behaviors);
		EngineStorage.InitializeGameDataForTests(first);
		C7GameData.GameData.rng.Next(100);
		var checkpoint = SaveGame.FromGameData(first).Clone();
		async Task<(CombatResult result, int attackerHp, int defenderHp, int shots, ulong? state)> Battle(C7GameData.GameData game) {
			var a = game.GetUnit(attacker.id);
			var d = game.GetUnit(defender.id);
			// A surviving attacker may capture or destroy the catapult.
			var shooter = game.GetUnit(support.id);
			var result = await a.Fight(d);
			return (result, a.hitPointsRemaining, d.hitPointsRemaining, shooter.defensiveBombardsRemaining, game.RandomState);
		}
		var expected = await Battle(first);
		Assert.Equal(0, expected.shots);
		Assert.NotEqual(checkpoint.RandomState, expected.state);
		var loaded = checkpoint.ToGameData(fixture.behaviors);
		EngineStorage.InitializeGameDataForTests(loaded);
		Assert.Equal(expected, await Battle(loaded));
	}

	[Fact]
	public async Task DefensiveShotChecksTheSameMemberThatTakesDamage() {
		var (from, to, direction) = Battlefield();
		var army = Spawn(us, "Army", from);
		var attacker = Spawn(us, "Archer", from);
		var guard = Spawn(us, "Pikeman", from);
		attacker.BoardTransport(army);
		guard.BoardTransport(army);
		var defender = Spawn(them, "Spearman", to);
		var support = Spawn(them, "Catapult", to);
		double HitChance(MapUnit target) {
			double shot = support.StrengthVersus(target, CombatRole.DefensiveBombard, direction.Reversed());
			double defense = target.StrengthVersus(support, CombatRole.DefensiveBombardDefense, direction.Reversed());
			return shot / (shot + defense);
		}
		Assert.True(HitChance(guard) < HitChance(attacker));
		// A shot that would hit the archer but misses the pikeman, then a clean win.
		C7GameData.GameData.rng = new SequenceRandom((HitChance(guard) + HitChance(attacker)) / 2, 0);
		Assert.Equal(CombatResult.DefenderKilled, await army.Fight(defender));
		Assert.Equal(0, support.defensiveBombardsRemaining);
		Assert.Equal(army.CombatMaxHitPoints(), army.CombatHitPoints());
	}

	[Fact]
	public async Task OnlyMembersWhoFoughtAfterDefensiveFireRollForPromotion() {
		var (from, to, _) = Battlefield();
		var army = Spawn(us, "Army", from);
		var first = Spawn(us, "Swordsman", from);
		var second = Spawn(us, "Swordsman", from);
		first.BoardTransport(army);
		second.BoardTransport(army);
		var defender = Spawn(them, "Spearman", to);
		Spawn(them, "Catapult", to);
		var rank = first.experienceLevel;
		C7GameData.GameData.rng = new FixedRandom(0);
		Assert.Equal(CombatResult.DefenderKilled, await army.Fight(defender));
		Assert.Equal(first.maxHitPoints - 1, first.hitPointsRemaining);
		Assert.Same(rank, first.experienceLevel);
		Assert.Same(gameData.GetExperienceLevelAfter(rank), second.experienceLevel);
	}

	[Fact]
	public async Task AnArmyShiftsTheFightToItsHealthiestUnit() {
		(Tile from, Tile to, TileDirection direction) = Battlefield();
		MapUnit army = Spawn(us, "Army", from);
		MapUnit first = Spawn(us, "Swordsman", from);
		MapUnit second = Spawn(us, "Swordsman", from);
		first.BoardTransport(army);
		second.BoardTransport(army);
		army.Wake();
		MapUnit spearman = Spawn(them, "Spearman", to);
		// The army loses the first round, then wins the rest.
		C7GameData.GameData.rng = new SequenceRandom(0.999, 0);

		await army.Move(direction);

		// The first swordsman took the hit, then the healthier second one
		// fought on; both were promoted for the win.
		Assert.DoesNotContain(spearman, them.units);
		Assert.Equal(first.maxHitPoints - 1, first.hitPointsRemaining);
		Assert.Equal(second.maxHitPoints, second.hitPointsRemaining);
		Assert.Equal(army.CombatMaxHitPoints() - 1, army.CombatHitPoints());
		Assert.True(us.hasVictoriousArmy);
		Assert.DoesNotContain(us.units, u => u.unitType.isLeader);
	}

	[Fact]
	public async Task DisbandingAnArmyLetsItsUnitsGo() {
		GiveCities(us, 1);
		City city = us.cities[0];
		MapUnit army = ArmyWith(city, "Swordsman");
		MapUnit swordsman = army.ArmyMembers()[0];
		city.SetItemBeingProduced(gameData.Buildings.Find(b => b.name == "Barracks"));

		await army.Disband();

		Assert.Contains(swordsman, us.units);
		Assert.False(swordsman.IsLoaded());
	}

	[Fact]
	public void TheMilitaryAcademyBuildsArmiesThatNeedSupport() {
		GiveCities(us, 1);
		City city = us.cities[0];
		UnitPrototype armyType = Unit("Army");
		Assert.False(armyType.CanProduce(city, []));

		city.AddBuilding(gameData.Buildings.Find(b => b.HasWonderFlag(SaveBuilding.WonderFlag.AllowsBuildArmy)));
		Assert.True(armyType.CanProduce(city, []));

		// With one city the army can't be supported: the shields wait.
		city.SetItemBeingProduced(armyType);
		city.SetStoredShields(us.ShieldCost(armyType));
		Assert.Null(city.ComputeTurnProduction());
		Assert.Equal(us.ShieldCost(armyType), city.shieldsStored);

		GiveCities(us, 4);
		city.SetItemBeingProduced(armyType);
		city.SetStoredShields(us.ShieldCost(armyType));
		Assert.Equal(armyType, city.ComputeTurnProduction());
	}

	// The AI doesn't start an army whose shields would only wait.
	[Fact]
	public void TheAIBuildsNoArmyItCannotSupport() {
		GiveCities(us, 1);
		City city = us.cities[0];
		city.AddBuilding(gameData.Buildings.Find(b => b.HasWonderFlag(SaveBuilding.WonderFlag.AllowsBuildArmy)));
		UnitPrototype armyType = Unit("Army");
		// A city without a guard builds one first.
		Spawn(us, "Spearman", city.location);

		Assert.Equal(int.MinValue, C7Engine.ChooseProducible.Score(city, us, armyType));

		GiveCities(us, 4);
		Assert.True(C7Engine.ChooseProducible.Score(city, us, armyType) > int.MinValue);
	}

	[Theory]
	[InlineData(1, 3, 2, 3, 2)]
	[InlineData(2, 4, 2, 4, 3)]
	[InlineData(3, 4, 3, 5, 3)]
	public void ArmyBonusUsesWholeFormation(int count, int attack, int defense, int improvedAttack, int improvedDefense) {
		GiveCities(us, 1);
		City city = us.cities[0];
		MapUnit army = ArmyWith(city, Enumerable.Repeat("Swordsman", count).ToArray());
		MapUnit member = army.ArmyMembers()[0];
		MapUnit alone = Spawn(us, "Swordsman", city.location);
		Assert.Equal(attack, member.BaseCombatStrength(CombatRole.Attack));
		Assert.Equal(defense, member.BaseCombatStrength(CombatRole.Defense));

		city.AddBuilding(gameData.Buildings.Find(b => b.HasWonderFlag(SaveBuilding.WonderFlag.IncreasedArmyValue)));
		Assert.Equal(improvedAttack, member.BaseCombatStrength(CombatRole.Attack));
		Assert.Equal(improvedDefense, member.BaseCombatStrength(CombatRole.Defense));
		Assert.Equal(3, alone.BaseCombatStrength(CombatRole.Attack));
	}

	// An army has a zone of control and exerts it with its strongest unit.
	[Fact]
	public void AnArmyHasAZoneOfControl() {
		GiveCities(us, 1);
		City city = us.cities[0];
		MapUnit army = ArmyWith(city, "Spearman", "Swordsman");
		MapUnit enemy = Spawn(them, "Warrior", city.location.neighbors.Values.First(t => t.IsLand()));

		Assert.Equal(Unit("Swordsman").attack, army.ZoneOfControlStrength());
		Assert.True(army.ExertsZoneOfControlAgainst(enemy));
		Assert.All(army.ArmyMembers(), m => Assert.False(m.ExertsZoneOfControlAgainst(enemy)));
		Assert.Equal(0, Spawn(us, "Army", city.location).ZoneOfControlStrength());
	}

	// Conquests rounds the members' average attack (0x5be3f0), so one weak
	// attacker can't lead two units without any into an empty city.
	[Theory]
	[InlineData(true, 1)]
	[InlineData(true, 1, 0)]
	[InlineData(false, 1, 0, 0)]
	[InlineData(true, 2, 0, 0)]
	[InlineData(false, 0, 0)]
	[InlineData(false)]
	public void AnArmyAttacksWithItsAverage(bool can, params int[] attacks) {
		GiveCities(us, 1);
		City city = us.cities[0];
		Tile beyond = city.location.neighbors.Values.First(t => IsFree(t) && !t.IsImpassableTo(Unit("Swordsman")));
		string[] members = new[] { "Swordsman", "Warrior", "Archer" }.Take(attacks.Length).ToArray();
		MapUnit army = ArmyWith(city, members);
		foreach (var (name, attack) in members.Zip(attacks)) Unit(name).attack = attack;
		Assert.Equal(can, army.CanAttack());

		CityInteractions.BuildCity(beyond, them, "Empty");
		Assert.Equal(can, army.CanEnter(beyond));
	}
}
