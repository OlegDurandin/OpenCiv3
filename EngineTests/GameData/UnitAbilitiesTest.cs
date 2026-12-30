using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using C7Engine;
using C7Engine.Pathing;
using C7GameData;
using EngineTests.Utils;
using Xunit;

namespace EngineTests.GameData;

// Civ3 unit abilities imported from the BIQ: amphibious attacks, moving
// through all terrain as if along roads, and transports that only carry foot
// soldiers.
public class UnitAbilitiesTest : IClassFixture<SaveGameFixture> {
	private readonly C7GameData.GameData gameData;
	private readonly Player ai;
	private readonly Player barbarians;

	public UnitAbilitiesTest(SaveGameFixture fixture) {
		EngineStorage.animationsEnabled = false;
		gameData = fixture.saveGame.Clone().ToGameData(fixture.behaviors);
		EngineStorage.InitializeGameDataForTests(gameData);
		// An AI player avoids the human-only "unexplored tile" movement rules.
		ai = gameData.players.First(p => !p.isHuman && !p.isBarbarians);
		barbarians = gameData.players.First(p => p.isBarbarians);
	}

	private UnitPrototype Unit(string name) => gameData.unitPrototypes.Find(u => u.name == name);

	private MapUnit Spawn(Player owner, string unitName, Tile tile) {
		gameData.SpawnUnit(owner, Unit(unitName), tile);
		MapUnit unit = owner.units.Last();
		unit.hitPointsRemaining = unit.maxHitPoints;
		unit.OnBeginTurn();
		return unit;
	}

	private static bool IsFree(Tile t) => t.unitsOnTile.Count == 0 && !t.HasCity();

	// A free water square next to a free land square.
	private (Tile sea, Tile shore) FindShore() {
		foreach (Tile sea in gameData.map.tiles.Where(t => t.IsWater() && IsFree(t))) {
			Tile shore = sea.neighbors.Values.FirstOrDefault(t => Tile.IsTileValid(t) && t.IsLand() && IsFree(t));
			if (shore != null) {
				return (sea, shore);
			}
		}
		throw new Exception("no shore on the map");
	}

	[Fact]
	public void AbilitiesAreImportedForTheRightUnits() {
		Assert.True(Unit("Marine").amphibious);
		Assert.False(Unit("Swordsman").amphibious);
		Assert.True(Unit("Explorer").allTerrainAsRoads);
		Assert.False(Unit("Scout").allTerrainAsRoads);
		Assert.True(Unit("Spearman").footSoldier);
		Assert.False(Unit("Horseman").footSoldier);
	}

	private (MapUnit passenger, Tile shore) PassengerNextToEnemy(string passengerName) {
		(Tile sea, Tile shore) = FindShore();
		MapUnit transport = Spawn(ai, "Galleon", sea);
		MapUnit passenger = Spawn(ai, passengerName, sea);
		passenger.loadedOnUnitId = transport.id;
		Spawn(barbarians, "Warrior", shore);
		return (passenger, shore);
	}

	[Fact]
	public void OnlyAmphibiousUnitsAttackFromAShip() {
		(MapUnit swordsman, Tile shore) = PassengerNextToEnemy("Swordsman");
		Assert.False(swordsman.CanEnter(shore));

		(MapUnit marine, Tile marineShore) = PassengerNextToEnemy("Marine");
		Assert.True(marine.CanEnter(marineShore, out MapUnit.Intent intent));
		Assert.Equal(MapUnit.Intent.Fight, intent);
	}

	[Fact]
	public async Task ARouteThroughFogCannotStartANonAmphibiousAssault() {
		var human = gameData.players.First(p => p.isHuman);
		var (sea, shore) = FindShore();
		var ship = Spawn(human, "Galleon", sea);
		var passenger = Spawn(human, "Swordsman", sea);
		passenger.loadedOnUnitId = ship.id;
		var guard = Spawn(barbarians, "Warrior", shore);
		human.tileKnowledge.activeTiles.Remove(shore);
		float moves = passenger.movementPoints.remaining;
		Assert.False(await passenger.Move(sea.DirectionTo(shore)));
		Assert.True(passenger.IsLoadedIn(ship));
		Assert.Same(sea, passenger.location);
		Assert.False(passenger.hasAttackedThisTurn);
		Assert.Equal(moves, passenger.movementPoints.remaining);
		Assert.Equal(guard.maxHitPoints, guard.hitPointsRemaining);
	}

	[Fact]
	public void MarinesGainAnExtraQuarterOfBaseAttackOnlyWhenLanding() {
		var (marine, shore) = PassengerNextToEnemy("Marine");
		var target = shore.unitsOnTile.Single();
		var inland = Spawn(ai, "Marine", gameData.map.tiles.First(t => t.IsLand() && IsFree(t)));
		var direction = marine.location.DirectionTo(shore);
		double normal = inland.StrengthVersus(target, CombatRole.Attack, direction);
		Assert.Equal(normal + marine.BaseCombatStrength(CombatRole.Attack) * 0.25,
			marine.StrengthVersus(target, CombatRole.Attack, direction), 8);
	}

	[Fact]
	public void UnitsOnLandStillAttackNormally() {
		Tile land = gameData.map.tiles.First(t => t.IsLand() && IsFree(t)
			&& t.neighbors.Values.Any(n => n.IsLand() && IsFree(n)));
		Tile target = land.neighbors.Values.First(n => n.IsLand() && IsFree(n));
		MapUnit swordsman = Spawn(ai, "Swordsman", land);
		Spawn(barbarians, "Warrior", target);

		Assert.True(swordsman.CanEnter(target, out MapUnit.Intent intent));
		Assert.Equal(MapUnit.Intent.Fight, intent);
	}

	private (MapUnit scout, Tile barrier, Tile beyond) BarricadeRoute() {
		static bool Open(Tile t) => Tile.IsTileValid(t) && t.IsLand() && IsFree(t) && t.IsAllowCities();
		Tile from = gameData.map.tiles.First(t => Open(t) && t.neighbors.TryGetValue(TileDirection.EAST, out Tile next)
			&& Open(next) && next.neighbors.TryGetValue(TileDirection.EAST, out Tile end) && Open(end));
		Tile barrier = from.neighbors[TileDirection.EAST];
		Tile beyond = barrier.neighbors[TileDirection.EAST];
		var scout = Spawn(ai, "Explorer", from);
		var foreign = gameData.players.First(p => p.isHuman);
		barrier.owningCity = new City(barrier, foreign, "Border", ID.None("city"));
		barrier.overlays.Add(gameData.terrainImprovements.Single(i => i.key == Tile.TileOverlays.BARRICADE));
		ai.tileKnowledge.knownTiles.Clear();
		ai.tileKnowledge.knownTiles.UnionWith([from, barrier, beyond]);
		ai.tileKnowledge.activeTiles.Add(barrier);
		return (scout, barrier, beyond);
	}

	[Fact]
	public async Task EmptyForeignBarricadeEndsTheTurnAndSplitsTheRoute() {
		var (scout, barrier, beyond) = BarricadeRoute();
		var path = new TilePath(beyond, new Queue<Tile>([barrier, beyond]));
		var range = new MovementRange(scout);
		Assert.True(range.Contains(barrier));
		Assert.False(range.Contains(beyond));
		Assert.Equal(2, path.PathCost(ai, scout.location, 2, 2, scout));
		Assert.True(await scout.Move(TileDirection.EAST));
		Assert.Same(barrier, scout.location);
		Assert.False(scout.movementPoints.canMove);
		scout.OnBeginTurn();
		Assert.True(await scout.Move(TileDirection.EAST));
		Assert.Same(beyond, scout.location);
		Assert.True(scout.movementPoints.canMove);
	}

	[Fact]
	public void PassageAndFriendlyTerritoryAllowTravelThroughBarricades() {
		var (scout, barrier, beyond) = BarricadeRoute();
		Player owner = barrier.OwningPlayer();
		ai.EnsureRelationshipExists(owner);
		owner.EnsureRelationshipExists(ai);
		PlayerRelationship.RegisterMultiTurnDeal(ai, owner, new MultiTurnDeal(DealType.DiplomaticAgreement,
			DealSubType.RightOfPassage, DealDetails.Exchange, 0, null, 20, gameData.turn, null));
		Assert.True(new MovementRange(scout).Contains(beyond));
		barrier.owningCity.owner = ai;
		Assert.True(new MovementRange(scout).Contains(beyond));
	}

	[Fact]
	public async Task UnseenBarricadeStopsEntryWithoutRevealingItselfInPlanning() {
		var (scout, barrier, beyond) = BarricadeRoute();
		ai.tileKnowledge.activeTiles.Remove(barrier);
		Assert.True(new MovementRange(scout).Contains(beyond));
		Assert.True(await scout.Move(TileDirection.EAST));
		Assert.False(scout.movementPoints.canMove);
	}

	[Fact]
	public async Task RememberedBarricadeNoLongerStopsEntryAfterPillaging() {
		var (scout, barrier, beyond) = BarricadeRoute();
		ai.tileKnowledge.activeTiles.Remove(barrier);
		ai.tileKnowledge.TileSeen(barrier);
		Assert.False(new MovementRange(scout).Contains(beyond));
		barrier.DestroyImprovement(barrier.overlays.ImprovementAtLayer(TerrainImprovement.Layer.Holdings), downgrade: true);
		Assert.True(barrier.HasFortress);
		Assert.False(new MovementRange(scout).Contains(beyond));
		Assert.True(await scout.Move(TileDirection.EAST));
		Assert.True(scout.movementPoints.canMove);
	}

	[Fact]
	public void ExplorersTreatAllTerrainAsRoads() {
		// Find a step onto roadless land that normally costs at least 1.
		foreach (Tile from in gameData.map.tiles.Where(t => t.IsLand() && IsFree(t))) {
			foreach (KeyValuePair<TileDirection, Tile> step in from.neighbors) {
				Tile to = step.Value;
				if (!to.IsLand() || !IsFree(to) || to.overlays.MovementCost() != -1 || from.overlays.MovementCost() != -1) {
					continue;
				}
				MapUnit explorer = Spawn(ai, "Explorer", from);
				MapUnit scout = Spawn(ai, "Scout", from);

				Assert.True(TilePath.GetMovementCost(scout, from, step.Key, to) >= 1);
				Assert.Equal(1f / 3, TilePath.GetMovementCost(explorer, from, step.Key, to), 3);
				return;
			}
		}
		throw new Exception("no roadless land on the map");
	}

	[Fact]
	public void FootOnlyTransportsCarryOnlyFootSoldiers() {
		(Tile sea, Tile shore) = FindShore();
		Unit("Galleon").canCarryFootUnitsOnly = true;
		Spawn(ai, "Galleon", sea);
		MapUnit spearman = Spawn(ai, "Spearman", shore);
		MapUnit horseman = Spawn(ai, "Horseman", shore);

		Assert.NotEmpty(spearman.GetTransportsToBoard(sea));
		Assert.Empty(horseman.GetTransportsToBoard(sea));
	}
}
