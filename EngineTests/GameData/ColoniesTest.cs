using System.Collections.Generic;
using System.Linq;
using C7Engine;
using C7GameData;
using C7GameData.AIData;
using C7GameData.Save;
using EngineTests.Utils;
using Xunit;

namespace EngineTests.GameData;

// Civ3's colonies, founded by a worker on a trade resource outside our
// territory, and joining a city, a worker adding one citizen and a settler
// two.
public class ColoniesTest : IClassFixture<SaveGameFixture>, System.IDisposable {
	private readonly SaveGameFixture fixture;
	private readonly C7GameData.GameData gameData;
	private readonly Player human;
	private readonly Player rival;
	private readonly Resource luxury;
	private readonly TerrainImprovement road;

	public ColoniesTest(SaveGameFixture fixture) {
		this.fixture = fixture;
		EngineStorage.animationsEnabled = false;
		gameData = fixture.saveGame.Clone().ToGameData(fixture.behaviors);
		EngineStorage.InitializeGameDataForTests(gameData);
		EngineStorage.messagesToUI.Clear();
		human = gameData.players.First(p => p.isHuman);
		rival = gameData.players.First(p => !p.isHuman && !p.isBarbarians);
		luxury = gameData.Resources.First(r => r.Category == ResourceCategory.LUXURY && r.Prerequisite == null);
		road = gameData.terrainImprovements.Find(i => i.key == Tile.TileOverlays.ROAD);
	}

	public void Dispose() {
		EngineStorage.messagesToUI.Clear();
	}

	private MapUnit Spawn(Player owner, string name, Tile tile) {
		gameData.SpawnUnit(owner, gameData.unitPrototypes.Find(u => u.name == name), tile);
		MapUnit unit = owner.units.Last();
		unit.OnBeginTurn();
		return unit;
	}

	[Fact]
	public async System.Threading.Tasks.Task AiKeepsItsLastWorkerAndUsesOnlySpareCaptives() {
		var city = CityInteractions.BuildCity(gameData.map.tiles.First(t => IsFree(t) && t.IsAllowCities()), rival, "Port");
		foreach (var u in rival.units.Where(u => u.unitType.isWorker).ToList()) gameData.RemoveUnit(u);
		var tech = gameData.techs.First();
		tech.PermitsSacrifice = true;
		rival.knownTechs.Add(tech.id);
		var captive = Spawn(rival, "Worker", city.location);
		captive.unitType.actions.Add(UnitAction.Sacrifice);
		captive.nationality = human.civilization;
		int before = city.GetCulture();
		await C7Engine.AI.ScenarioAI.UseCaptives(rival, []);
		Assert.Contains(captive, rival.units);
		var local = Spawn(rival, "Worker", city.location);
		await C7Engine.AI.ScenarioAI.UseCaptives(rival, []);
		Assert.DoesNotContain(captive, rival.units);
		Assert.Contains(local, rival.units);
		Assert.Equal(before + 20, city.GetCulture());
	}

	[Fact]
	public void SacrificeRequiresCaptiveTechAndUnchangedConfirmation() {
		var city = CityInteractions.BuildCity(gameData.map.tiles.First(t => IsFree(t) && t.IsAllowCities()), human, "Port");
		var worker = Spawn(human, "Worker", city.location);
		var tech = gameData.techs.First();
		human.knownTechs.Remove(tech.id);
		tech.PermitsSacrifice = true;
		worker.unitType.actions.Add(UnitAction.Sacrifice);
		Assert.Equal(0, Sacrifice.Culture(worker));
		worker.nationality = rival.civilization;
		Assert.Equal(0, Sacrifice.Culture(worker));
		human.knownTechs.Add(tech.id);
		Assert.Contains(UnitAction.Sacrifice, worker.GetAvailableActions());
		Assert.Equal(20, Sacrifice.Culture(worker));
		city.AddBuilding(new Building(new SaveBuilding { name = "Altar", flags = { SaveBuilding.Flag.DoublesSacrifice } }, gameData));
		Assert.False(Sacrifice.Execute(worker, city, 20));
		Assert.Equal(40, Sacrifice.Culture(worker));
		int before = city.GetCulture();
		Assert.True(Sacrifice.Execute(worker, city, 40));
		Assert.False(Sacrifice.Execute(worker, city, 40));
		Assert.Equal(before + 40, city.GetCulture());
		Assert.DoesNotContain(worker, human.units);
		Assert.DoesNotContain(worker, city.location.unitsOnTile);
	}

	private static bool IsFree(Tile t) => Tile.IsTileValid(t) && t.IsLand() && !t.HasCity() && t.unitsOnTile.Count == 0;

	// Our city, and a square of free colony land four squares from it with a
	// luxury on it, a road leading there.
	private (City, Tile) CityAndSite(bool withRoad = true) {
		foreach (Tile a in gameData.map.tiles.Where(t => IsFree(t) && t.IsAllowCities()
				&& gameData.cities.All(c => c.location.DistanceTo(t) >= 10))) {
			foreach (Tile b in gameData.map.tiles.Where(t => IsFree(t) && t.DistanceTo(a) == 4
					&& t.overlayTerrainType.allowColonies && t.overlays.ImprovementAtLayer(TerrainImprovement.Layer.Holdings) == null)) {
				List<Tile> path = LandPath(a, b);
				if (path == null) {
					continue;
				}
				City city = CityInteractions.BuildCity(a, human, "Homestead");
				if (b.OwningPlayer() != null) {
					continue;
				}
				b.Resource = luxury;
				if (withRoad) {
					foreach (Tile t in path.Where(t => !t.HasCity())) {
						t.overlays.Add(road);
					}
				}
				gameData.InvalidateCachedTradeNetwork();
				return (city, b);
			}
		}
		throw new System.Exception("No room for a colony");
	}

	private static List<Tile> LandPath(Tile from, Tile to) {
		List<Tile> path = new() { from };
		Tile current = from;
		while (current != to) {
			Tile next = current.neighbors.Values.Where(t => Tile.IsTileValid(t) && t.IsLand())
				.OrderBy(t => t.DistanceTo(to)).FirstOrDefault();
			if (next == null || next.DistanceTo(to) >= current.DistanceTo(to)) {
				return null;
			}
			path.Add(next);
			current = next;
		}
		return path;
	}

	private bool Has(City city, Resource resource) {
		gameData.InvalidateCachedTradeNetwork();
		return gameData.GetTradeNetwork().GetResourcesAvailableToCity(city.owner, city).ContainsKey(resource);
	}

	[Fact]
	public void TheRulesComeFromTheEditor() {
		UnitPrototype worker = gameData.unitPrototypes.Find(u => u.name == "Worker");
		UnitPrototype settler = gameData.unitPrototypes.Find(u => u.name == "Settler");
		Assert.Contains(UnitAction.BuildColony, worker.actions);
		Assert.Contains(UnitAction.JoinCity, worker.actions);
		Assert.Contains(UnitAction.JoinCity, settler.actions);
		Assert.DoesNotContain(UnitAction.BuildColony, settler.actions);
		Assert.True(gameData.terrainTypes.Find(t => t.Key == "grassland").allowColonies);
		Assert.False(gameData.terrainTypes.Find(t => t.Key == "marsh").allowColonies);
		Assert.False(gameData.terrainTypes.Find(t => t.Key == "coast").allowColonies);
		Assert.Contains(gameData.terrainImprovements, i => i.key == Tile.TileOverlays.COLONY && i.layer == TerrainImprovement.Layer.Holdings);
		Assert.Equal(C7Action.UnitBuildColony, C7Action.ToActionString(UnitAction.BuildColony));
		Assert.Equal(C7Action.UnitJoinCity, C7Action.ToActionString(UnitAction.JoinCity));
	}

	[Fact]
	public void AWorkerFoundsAColonyAndCarriesTheResourceHome() {
		(City city, Tile site) = CityAndSite();
		Assert.False(Has(city, luxury));
		MapUnit worker = Spawn(human, "Worker", site);

		Assert.Contains(UnitAction.BuildColony, worker.GetAvailableActions());
		Assert.True(Colonies.BuildColony(worker));

		Assert.True(site.IsColonyOf(human));
		Assert.Equal(Tile.TileOverlays.COLONY, site.overlays.ImprovementAtLayer(TerrainImprovement.Layer.Holdings).key);
		Assert.DoesNotContain(worker, human.units);
		Assert.True(Has(city, luxury));
	}

	[Fact]
	public void WithoutARoadTheResourceStaysThere() {
		(City city, Tile site) = CityAndSite(withRoad: false);

		Assert.True(Colonies.BuildColony(Spawn(human, "Worker", site)));

		Assert.False(Has(city, luxury));
	}

	[Fact]
	public void OnlyOnAKnownTradeResourceOnFreeColonyLand() {
		(City city, Tile site) = CityAndSite();
		MapUnit worker = Spawn(human, "Worker", site);
		Assert.False(Colonies.CanBuildColony(Spawn(human, "Settler", site)));

		site.Resource = gameData.Resources.First(r => r.Category == ResourceCategory.BONUS);
		Assert.False(Colonies.CanBuildColony(worker));
		site.Resource = Resource.NONE;
		Assert.False(Colonies.CanBuildColony(worker));

		Resource hidden = gameData.Resources.First(r => r.Category == ResourceCategory.STRATEGIC && r.Prerequisite != null);
		site.Resource = hidden;
		human.knownTechs.Remove(hidden.Prerequisite);
		Assert.False(Colonies.CanBuildColony(worker));

		site.Resource = luxury;
		Assert.True(Colonies.CanBuildColony(worker));
		site.owningCity = city;
		Assert.False(Colonies.CanBuildColony(worker));
		Assert.DoesNotContain(UnitAction.BuildColony, worker.GetAvailableActions());

		site.owningCity = null;
		TerrainType grassland = site.overlayTerrainType;
		site.overlayTerrainType = gameData.terrainTypes.Find(t => t.Key == "marsh");
		Assert.False(Colonies.CanBuildColony(worker));
		site.overlayTerrainType = grassland;

		worker.movementPoints.onConsumeAll();
		Assert.False(Colonies.CanBuildColony(worker));
	}

	[Fact]
	public void AColonyGoesWhenBordersReachIt() {
		(City city, Tile site) = CityAndSite();
		Colonies.BuildColony(Spawn(human, "Worker", site));

		Colonies.DoTurn(gameData);
		Assert.True(site.HasColony);

		site.owningCity = city;
		Colonies.DoTurn(gameData);

		Assert.False(site.HasColony);
		Assert.Null(site.overlays.ImprovementAtLayer(TerrainImprovement.Layer.Holdings));
	}

	[Fact]
	public void AColonyGoesWithItsOwner() {
		(City _, Tile site) = CityAndSite();
		Colonies.BuildColony(Spawn(human, "Worker", site));

		Colonies.RemoveAllOf(gameData, rival);
		Assert.True(site.HasColony);

		human.defeated = true;
		Colonies.DoTurn(gameData);
		Assert.False(site.HasColony);
	}

	[Fact]
	public void OnlyTheOwnerOrAnEnemyPillagesAColony() {
		(City _, Tile site) = CityAndSite(withRoad: false);
		Colonies.BuildColony(Spawn(human, "Worker", site));
		human.EnsureRelationshipExists(rival);

		MapUnit theirs = Spawn(rival, "Warrior", site);
		Assert.False(theirs.CanPillage());

		PlayerRelationship.DeclareWar(rival, human, false, gameData.turn, gameData.turn);
		Assert.True(theirs.Pillage());

		Assert.False(site.HasColony);
		Assert.Null(site.colonyOwner);
	}

	[Fact]
	public void AColonyIsSaved() {
		(City _, Tile site) = CityAndSite();
		Colonies.BuildColony(Spawn(human, "Worker", site));

		C7GameData.GameData loaded = SaveGame.FromGameData(gameData).ToGameData(fixture.behaviors);

		Tile again = loaded.map.tileAt(site.XCoordinate, site.YCoordinate);
		Assert.Equal(human.id, again.colonyOwner);
		Assert.Equal(Tile.TileOverlays.COLONY, again.overlays.ImprovementAtLayer(TerrainImprovement.Layer.Holdings).key);
	}

	[Fact]
	public void AWorkerAddsOneCitizenAndASettlerTwo() {
		(City city, Tile _) = CityAndSite();
		MapUnit worker = Spawn(human, "Worker", city.location);
		MapUnit settler = Spawn(human, "Settler", city.location);
		Assert.Contains(UnitAction.JoinCity, worker.GetAvailableActions());

		Assert.True(Colonies.JoinCity(worker));
		Assert.Equal(2, city.residents.Count);
		Assert.True(Colonies.JoinCity(settler));
		Assert.Equal(4, city.residents.Count);

		Assert.DoesNotContain(worker, human.units);
		Assert.DoesNotContain(settler, human.units);
	}

	[Fact]
	public void JoinedCitizensKeepTheirNationality() {
		(City city, Tile _) = CityAndSite();
		MapUnit captured = Spawn(human, "Worker", city.location);
		captured.nationality = rival.civilization;

		Assert.True(Colonies.JoinCity(captured));

		Assert.Equal(rival.civilization, city.residents.Last().nationality);
	}

	[Fact]
	public void OnlyInOurOwnCityAndWithRoom() {
		(City city, Tile site) = CityAndSite();
		Assert.False(Colonies.CanJoinCity(Spawn(human, "Worker", site)));
		Assert.DoesNotContain(UnitAction.JoinCity, Spawn(human, "Worker", site).GetAvailableActions());
		Assert.False(Colonies.CanJoinCity(Spawn(rival, "Worker", city.location)));
		Assert.False(Colonies.CanJoinCity(Spawn(human, "Warrior", city.location)));

		MapUnit worker = Spawn(human, "Worker", city.location);
		while (city.CanGrowPopulationBy(1, gameData)) {
			city.AddDefaultCitizen(gameData);
		}
		Assert.False(Colonies.CanJoinCity(worker));
		Assert.False(Colonies.JoinCity(worker));
		Assert.Contains(worker, human.units);
	}

	[Fact]
	public void TheAIFoundsAColonyOnAResourceItLacks() {
		(City _, Tile site) = CityAndSite();
		foreach (MapUnit old in human.units.Where(u => u.unitType.actions.Contains(UnitAction.BuildColony)).ToList()) {
			old.RemoveFromPlay();
		}
		MapUnit worker = Spawn(human, "Worker", site);
		// Not our last worker.
		Assert.False(WorkerAI.IsWorthAColony(worker, human, site));

		MapUnit other = Spawn(human, "Worker", site);
		Assert.True(WorkerAI.IsWorthAColony(worker, human, site));

		WorkerAIData plan = WorkerAI.GetPlanToFoundColony(worker, human);
		Assert.NotNull(plan);
		Assert.Equal(site, plan.destination);
	}

	[Fact]
	public void TheAIWorkerFoundsTheColonyOnARoad() {
		(City _, Tile site) = CityAndSite();
		Spawn(human, "Worker", site);
		MapUnit worker = Spawn(human, "Worker", site);
		C7GameData.UnitAI ai = new WorkerAI(WorkerAI.GetPlanToFoundColony(worker, human));

		ai.PlayTurn(human, worker).Wait();

		Assert.True(site.IsColonyOf(human));
		Assert.DoesNotContain(worker, human.units);
	}

	[Fact]
	public void TheAIStaysHomeWithTheResourceAlreadyInHand() {
		(City city, Tile site) = CityAndSite();
		Spawn(human, "Worker", city.location);
		MapUnit worker = Spawn(human, "Worker", city.location);
		Tile mine = city.location.neighbors.Values.First(t => t.IsLand() && t.OwningPlayer() == human);
		mine.Resource = luxury;
		mine.overlays.Add(road);
		gameData.InvalidateCachedTradeNetwork();

		Assert.False(WorkerAI.IsWorthAColony(worker, human, site));
	}

	[Fact]
	public void ASettlerWithNowhereToGoJoinsACity() {
		(City city, Tile _) = CityAndSite();
		MapUnit settler = Spawn(human, "Settler", city.location);
		C7GameData.UnitAI ai = new SettlerAI(new SettlerAIData { goal = SettlerAIData.SettlerGoal.JOIN_CITY });

		ai.PlayTurn(human, settler).Wait();

		Assert.Equal(3, city.residents.Count);
		Assert.DoesNotContain(settler, human.units);
	}
}
