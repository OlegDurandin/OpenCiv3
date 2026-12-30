using System;
using System.Linq;
using C7Engine;
using C7Engine.Pathing;
using C7GameData;
using C7GameData.AIData;
using C7GameData.Save;
using EngineTests.Utils;
using Xunit;

namespace EngineTests.GameData;

// Civ3's "Sink in Sea" and "Sink in Ocean": a Galley that ends its turn on a
// sea or an ocean square, or a Caravel on an ocean square, is lost half the
// time (the manual). The Great Lighthouse makes sea squares safe, Seafaring
// civilizations sink less often, and ship wonders add movement.
public class ShipSinkingTest : IClassFixture<SaveGameFixture>, IDisposable {
	private readonly C7GameData.GameData gameData;
	private readonly SaveGameFixture fixture;
	private readonly Player us;
	private readonly Random originalRng = C7GameData.GameData.rng;

	private class FixedRandom(double value) : Random {
		public override double NextDouble() => value;
	}

	public ShipSinkingTest(SaveGameFixture fixture) {
		this.fixture = fixture;
		EngineStorage.animationsEnabled = false;
		// Engine message queue is static; parallelization is disabled repo-wide (XunitSettings.cs)
		EngineStorage.messagesToUI.Clear();
		gameData = fixture.saveGame.Clone().ToGameData(fixture.behaviors);
		EngineStorage.InitializeGameDataForTests(gameData);
		// An AI player avoids the human-only "unexplored tile" pathing rules.
		us = gameData.players.First(p => !p.isHuman && !p.isBarbarians);
		us.civilization.traits.Remove(Civilization.Trait.Seafaring);
	}

	public void Dispose() {
		C7GameData.GameData.rng = originalRng;
		EngineStorage.messagesToUI.Clear();
	}

	private UnitPrototype Unit(string name) => gameData.unitPrototypes.Find(u => u.name == name);
	private Building Wonder(string name) => gameData.Buildings.Find(b => b.name == name);

	private MapUnit Spawn(Player owner, string unitName, Tile tile) {
		MapUnit unit = gameData.SpawnUnit(owner, Unit(unitName), tile);
		unit.OnBeginTurn();
		return unit;
	}

	private Tile FreeTile(Func<Tile, bool> where) =>
		gameData.map.tiles.First(t => where(t) && t.unitsOnTile.Count == 0);

	private Tile Sea() => FreeTile(t => t.IsSea());
	private Tile Ocean() => FreeTile(t => t.IsOcean());
	private Tile Coast() => FreeTile(t => t.IsCoast());

	private bool Alive(MapUnit unit) => gameData.mapUnits.Contains(unit);

	private void EndTurn(Player player, double roll) {
		C7GameData.GameData.rng = new FixedRandom(roll);
		TurnHandling.OnEndTurn(player);
	}

	private City Found(Player owner) {
		Tile site = gameData.map.tiles
			.Where(t => t.IsLand() && t.unitsOnTile.Count == 0 && t.cityAtTile == null)
			.First(t => gameData.cities.All(c => c.location.DistanceTo(t) >= 3));
		return CityInteractions.BuildCity(site, owner, "Port");
	}

	[Fact]
	public void TheRulesetMarksTheShipsThatSink() {
		Assert.True(Unit("Galley").sinksInSea);
		Assert.True(Unit("Galley").sinksInOcean);
		Assert.False(Unit("Caravel").sinksInSea);
		Assert.True(Unit("Caravel").sinksInOcean);
		Assert.True(Unit("Curragh").sinksInSea);
		Assert.True(Unit("Dromon").sinksInOcean);
		Assert.False(Unit("Galleon").sinksInSea);
		Assert.False(Unit("Galleon").sinksInOcean);
	}

	[Fact]
	public void AGalleyAtSeaSinksHalfTheTime() {
		MapUnit lost = Spawn(us, "Galley", Sea());
		Assert.Equal(0.5, lost.SinkingChanceAt(lost.location), 3);
		EndTurn(us, 0.49);
		Assert.False(Alive(lost));

		MapUnit lucky = Spawn(us, "Galley", Sea());
		EndTurn(us, 0.5);
		Assert.True(Alive(lucky));
	}

	[Fact]
	public void AGalleyOnTheCoastIsSafe() {
		MapUnit galley = Spawn(us, "Galley", Coast());
		Assert.Equal(0, galley.SinkingChanceAt(galley.location));
		EndTurn(us, 0);
		Assert.True(Alive(galley));
	}

	[Fact]
	public void ACaravelIsSafeAtSeaButNotOnTheOcean() {
		MapUnit atSea = Spawn(us, "Caravel", Sea());
		MapUnit onOcean = Spawn(us, "Caravel", Ocean());
		EndTurn(us, 0);
		Assert.True(Alive(atSea));
		Assert.False(Alive(onOcean));
	}

	[Fact]
	public void LaterShipsNeverSink() {
		MapUnit galleon = Spawn(us, "Galleon", Ocean());
		EndTurn(us, 0);
		Assert.True(Alive(galleon));
	}

	[Fact]
	public void TheShipsCargoGoesDownWithIt() {
		MapUnit galley = Spawn(us, "Galley", Sea());
		MapUnit warrior = Spawn(us, "Warrior", galley.location);
		warrior.loadedOnUnitId = galley.id;

		EndTurn(us, 0);
		Assert.False(Alive(galley));
		Assert.False(Alive(warrior));
	}

	[Fact]
	public void OnlyTheShipsOfThePlayerEndingItsTurnRoll() {
		Player them = gameData.players.First(p => p != us && !p.isHuman && !p.isBarbarians);
		MapUnit theirs = Spawn(them, "Galley", Sea());
		EndTurn(us, 0);
		Assert.True(Alive(theirs));
	}

	[Fact]
	public void SeafaringShipsSinkLessOften() {
		us.civilization.traits.Add(Civilization.Trait.Seafaring);
		MapUnit lucky = Spawn(us, "Galley", Sea());
		Assert.Equal(0.25, lucky.SinkingChanceAt(lucky.location), 3);
		EndTurn(us, 0.3);
		Assert.True(Alive(lucky));

		EndTurn(us, 0.2);
		Assert.False(Alive(lucky));
	}

	[Fact]
	public void TheGreatLighthouseMakesTheSeaButNotTheOceanSafe() {
		Found(us).AddBuilding(Wonder("The Great Lighthouse"));
		MapUnit atSea = Spawn(us, "Galley", Sea());
		MapUnit onOcean = Spawn(us, "Galley", Ocean());

		EndTurn(us, 0);
		Assert.True(Alive(atSea));
		Assert.False(Alive(onOcean));
	}

	[Fact]
	public void TheHumanIsToldAboutALostShip() {
		Player human = gameData.players.First(p => p.isHuman);
		human.civilization.traits.Remove(Civilization.Trait.Seafaring);
		Spawn(human, "Galley", Sea());
		EndTurn(human, 0);

		Assert.Contains(EngineStorage.messagesToUI, m => m is MsgUnitLostAtSea lost && lost.controllerId == human.id && lost.unitName == "Galley");
	}

	[Fact]
	public void ShipWondersAddMovement() {
		MapUnit galley = Spawn(us, "Galley", Coast());
		int baseMovement = Unit("Galley").movement;
		Assert.Equal(baseMovement, galley.MaxMovementPoints());

		City port = Found(us);
		port.AddBuilding(Wonder("The Great Lighthouse"));
		Assert.Equal(baseMovement + 1, galley.MaxMovementPoints());

		port.AddBuilding(Wonder("Magellan's Voyage"));
		Assert.Equal(baseMovement + 2, galley.MaxMovementPoints());

		MapUnit warrior = Spawn(us, "Warrior", port.location);
		Assert.Equal(Unit("Warrior").movement, warrior.MaxMovementPoints());
	}

	[Theory]
	[InlineData(0, 5)]
	[InlineData(12, 1)]
	[InlineData(15, 0)]
	[InlineData(18, 0)]
	public void ImportedShipSpendsMovesAfterTraitAndWonderBonuses(int used, int left) {
		us.civilization.traits.Add(Civilization.Trait.Seafaring);
		Found(us).AddBuilding(Wonder("The Great Lighthouse"));
		var galley = Spawn(us, "Galley", Coast());
		var save = SaveGame.FromGameData(gameData);
		var saved = save.Units.Single(u => u.id == galley.id);
		saved.hasAttackedThisTurn = true;
		var prototype = new QueryCiv3.Biq.PRTO { Movement = 3, Type = QueryCiv3.Biq.PRTO.TYPE_SEA };
		ImportCiv3.ImportMovement(saved, prototype, used, 3);

		var loaded = save.Clone().ToGameData(fixture.behaviors);
		var ship = loaded.mapUnits.Single(u => u.id == galley.id);
		Assert.True(ship.hasAttackedThisTurn);
		Assert.Equal(left, ship.movementPoints.remaining);

		ship.movementPoints.onUnitMove(1);
		var native = SaveGame.FromGameData(loaded).Clone();
		Assert.Null(native.Units.Single(u => u.id == galley.id).civ3MovementSpent);
		var resumed = native.ToGameData(fixture.behaviors).mapUnits.Single(u => u.id == galley.id);
		Assert.Equal(Math.Max(0, left - 1), resumed.movementPoints.remaining);
	}

	// A path to a coast square some way off: the Galley's route never stops
	// on a sea or an ocean square on the way, while a Galleon may take one.
	[Fact]
	public void AGalleyIsRoutedAlongTheCoast() {
		int checkedPaths = 0;
		foreach (Tile start in gameData.map.tiles.Where(t => t.IsCoast() && t.unitsOnTile.Count == 0)) {
			if (checkedPaths >= 5) {
				break;
			}
			Tile destination = gameData.map.tiles.FirstOrDefault(t => t.IsCoast() && t.DistanceTo(start) == 6 && t.unitsOnTile.Count == 0);
			if (destination == null) {
				continue;
			}
			MapUnit galley = Spawn(us, "Galley", start);
			TilePath path = PathingAlgorithmChooser.GetAlgorithm(galley).PathFrom(start, destination, galley);
			gameData.RemoveUnit(galley);
			if (path.PathLength() <= 0) {
				continue;
			}
			Assert.All(path.path, t => Assert.False(galley.RisksSinkingAt(t), $"{t} is not safe"));
			++checkedPaths;
		}
		Assert.True(checkedPaths > 0, "no coast-to-coast path found to check");
	}

	[Fact]
	public void TheGalleyCanStillBeSentOutToSea() {
		Tile sea = gameData.map.tiles.First(t => t.IsSea() && t.unitsOnTile.Count == 0 && t.neighbors.Values.Any(n => n.IsCoast() && n.unitsOnTile.Count == 0));
		Tile coast = sea.neighbors.Values.First(n => n.IsCoast() && n.unitsOnTile.Count == 0);
		MapUnit galley = Spawn(us, "Galley", coast);
		TilePath path = PathingAlgorithmChooser.GetAlgorithm(galley).PathFrom(coast, sea, galley);
		Assert.Equal(1, path.PathLength());
	}
}
