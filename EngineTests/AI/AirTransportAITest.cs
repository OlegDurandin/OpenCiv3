using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using C7Engine;
using C7Engine.AI;
using C7Engine.AI.UnitAI;
using C7GameData;
using EngineTests.Utils;
using Xunit;

namespace EngineTests.AI;

// Reserves the AI airlifts to the front, and its paratroopers.
public class AirTransportAITest : IClassFixture<SaveGameFixture> {
	private readonly C7GameData.GameData game;
	private readonly Player ai;
	private readonly Player enemy;
	private readonly City rear;
	private readonly City hostile;

	public AirTransportAITest(SaveGameFixture fixture) {
		EngineStorage.animationsEnabled = false;
		EngineStorage.messagesToUI.Clear();
		game = fixture.saveGame.Clone().ToGameData(fixture.behaviors);
		EngineStorage.InitializeGameDataForTests(game);
		ai = game.players.First(p => !p.isHuman && !p.isBarbarians);
		enemy = game.players.Single(p => p.isHuman);
		ai.EnsureRelationshipExists(enemy);
		hostile = CityInteractions.BuildCity(Site(t => true), enemy, "Hostile");
		rear = CityInteractions.BuildCity(Site(t => t.DistanceTo(hostile.location) >= 10), ai, "Rear");
		ai.tileKnowledge.AddTilesToKnown(game.map.tiles.ToArray(), true);
		ai.DeclareWarOn(enemy, game.turn);
	}

	private Tile Site(System.Func<Tile, bool> where) => game.map.tiles.First(t => t.IsLand() && t.IsAllowCities()
		&& t.GetTilesWithinRankDistance(2).All(n => Tile.IsTileValid(n) && n.IsLand() && !n.HasCity()
			&& !n.unitsOnTile.Any() && n.OwningPlayer() == null) && where(t));

	private MapUnit Spawn(Player owner, string name, Tile tile) {
		game.SpawnUnit(owner, game.unitPrototypes.Find(u => u.name == name), tile);
		MapUnit unit = owner.units.Last();
		unit.hitPointsRemaining = unit.maxHitPoints;
		unit.OnBeginTurn();
		return unit;
	}

	private void Airport(City city) => city.AddBuilding(game.Buildings.Find(b => b.name == "Airport"));
	private void SeeAll() => ai.tileKnowledge.activeTiles.UnionWith(game.map.tiles);

	private HashSet<MapUnit> Execute() {
		HashSet<MapUnit> assigned = [];
		AirTransportAI.Execute(ai, assigned, game);
		return assigned;
	}

	[Fact]
	public void ReservesFlyToTheFrontOneATurnAndTheRearStaysGuarded() {
		City front = CityInteractions.BuildCity(Site(t => t.continent == hostile.location.continent
			&& t.DistanceTo(hostile.location) is >= 4 and <= 6 && t.DistanceTo(rear.location) > 6), ai, "Front");
		Airport(rear);
		var troops = Enumerable.Range(0, 4).Select(_ => Spawn(ai, "Infantry", rear.location)).ToList();
		Assert.Empty(Execute());
		Airport(front);

		MapUnit passenger = Assert.Single(Execute());
		Assert.Same(front.location, passenger.location);
		Assert.Empty(Execute());

		for (int turn = 0; turn < 3; turn++) {
			game.turn++;
			ai.units.ForEach(u => u.OnBeginTurn());
			Execute();
		}
		Assert.Equal(2, troops.Count(u => u.location == rear.location));
		Assert.Equal(2, troops.Count(u => u.location == front.location));
	}

	private MapUnit PrepareDrop() {
		Airport(rear);
		Spawn(ai, "Infantry", rear.location);
		Spawn(ai, "Infantry", rear.location);
		MapUnit jumper = Spawn(ai, "Paratrooper", rear.location);
		jumper.unitType.operationalRange = rear.location.DistanceTo(hostile.location);
		return jumper;
	}

	[Fact]
	public async Task ParatroopersTakeACitySeenEmpty() {
		MapUnit jumper = PrepareDrop();
		// Nothing is dropped into the fog.
		Assert.Empty(Execute());
		SeeAll();
		Assert.Contains(jumper, Execute());
		Assert.Equal(1, jumper.location.DistanceTo(hostile.location));
		Assert.False(LandWarAI.CanMobilize(jumper));

		jumper.OnBeginTurn();
		SeeAll();
		await jumper.currentAI.PlayTurn(ai, jumper);
		Assert.True(hostile.owner == ai || !enemy.cities.Contains(hostile));
	}

	[Fact]
	public void ADefendedCityOrABareTownIsNoReasonToJump() {
		MapUnit jumper = PrepareDrop();
		Spawn(enemy, "Infantry", hostile.location);
		SeeAll();
		Assert.Empty(Execute());

		enemy.units.Last().RemoveFromPlay();
		ai.units.Where(u => u != jumper && u.location == rear.location).First().RemoveFromPlay();
		Assert.Empty(Execute());
		Assert.Same(rear.location, jumper.location);
	}

	[Fact]
	public async Task ParatroopersCutTheRoadToAResource() {
		MapUnit jumper = PrepareDrop();
		Spawn(enemy, "Infantry", hostile.location);
		game.UpdateTileOwners();
		// The enemy's own land two squares out, on a resource we know.
		foreach (Tile t in hostile.location.GetTilesWithinRankDistance(2)) t.owningCity = hostile;
		Tile supply = hostile.location.GetTilesWithinRankDistance(2).First(t => t.DistanceTo(hostile.location) == 2
			&& t.DistanceTo(rear.location) <= jumper.unitType.operationalRange);
		supply.Resource = game.Resources.First(r => r.Category == ResourceCategory.STRATEGIC && ai.KnowsAboutResource(r)
			|| r.Category == ResourceCategory.STRATEGIC && Teach(r));
		supply.overlays.Add(game.terrainImprovements.Find(i => i.key == Tile.TileOverlays.ROAD));
		SeeAll();

		Assert.Contains(jumper, Execute());
		Assert.Same(supply, jumper.location);
		jumper.OnBeginTurn();
		await jumper.currentAI.PlayTurn(ai, jumper);
		Assert.False(supply.IsRoaded());
	}

	private bool Teach(Resource r) {
		if (r.Prerequisite != null) ai.knownTechs.Add(r.Prerequisite);
		return ai.KnowsAboutResource(r);
	}

	[Fact]
	public void AHelicopterCarriesFootSoldiersAndComesHome() {
		var guards = Enumerable.Range(0, 4).Select(_ => Spawn(ai, "Infantry", rear.location)).ToList();
		MapUnit helicopter = Spawn(ai, "Helicopter", rear.location);
		helicopter.unitType.operationalRange = rear.location.DistanceTo(hostile.location);
		SeeAll();

		Assert.Contains(helicopter, Execute());

		Assert.Same(rear.location, helicopter.location);
		Assert.Equal(2, guards.Count(u => u.location == rear.location));
		var landed = guards.Where(u => u.location != rear.location).ToList();
		Assert.Equal(2, landed.Count);
		Assert.All(landed, u => Assert.False(u.IsLoaded()));
		Assert.All(landed, u => Assert.Equal(1, u.location.DistanceTo(hostile.location)));
	}
}
