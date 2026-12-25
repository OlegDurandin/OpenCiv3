using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;
using C7Engine;
using C7GameData;
using C7GameData.Save;
using EngineTests.Utils;
using Xunit;

namespace EngineTests.GameData;

// End to end: destroying a capital in a real generated game moves the palace.
// The choice of city itself is tested in CapitalRelocationTest.
public class LosingCapitalTest : IClassFixture<SaveGameFixture> {
	private readonly SaveGameFixture fixture;
	private readonly C7GameData.GameData gameData;
	private readonly Player player;

	public LosingCapitalTest(SaveGameFixture fixture) {
		this.fixture = fixture;
		gameData = fixture.saveGame.ToGameData(fixture.behaviors);
		EngineStorage.InitializeGameDataForTests(gameData);
		player = gameData.players.First(p => p.isHuman);
	}

	// Founds a city on an empty land tile a few tiles from the player's start.
	private City Found(string name, int minDistance) {
		Tile start = player.units[0].location;
		Tile site = gameData.map.tiles
			.Where(t => t.IsLand() && t.cityAtTile == null && t.DistanceTo(start) >= minDistance)
			.Where(t => gameData.cities.All(c => c.location.DistanceTo(t) >= 3))
			.OrderBy(t => t.DistanceTo(start))
			.First();
		return CityInteractions.BuildCity(site, player, name);
	}

	private Building Palace => gameData.Buildings.Find(b => b.isCenterOfEmpire);

	[Fact]
	public void DestroyingTheCapitalMovesThePalaceToTheBestCity() {
		City capital = Found("Capital", 0);
		City small = Found("Small", 3);
		City big = Found("Big", 3);
		for (int i = 0; i < 4; i++) {
			big.AddCitizen(new CityResident { city = big, citizenType = gameData.citizenTypes.Find(x => x.IsDefaultCitizen) });
		}
		Assert.True(capital.IsCapital());

		CityInteractions.DestroyCity(capital);

		Assert.DoesNotContain(capital, player.cities);
		Assert.True(big.IsCapital());
		Assert.False(small.IsCapital());
		Assert.Contains(big.constructed_buildings, b => b.building == Palace);
		Assert.Single(player.cities, c => c.IsCapital());
		// Corruption is worked out from the new capital.
		Assert.Contains(big, player.citiesWithCorruptionWonders);
	}

	[Fact]
	public void CompletingThePalaceMovesTheCenterAndRecalculatesRemoteLosses() {
		City old = Found("Old", 0);
		City next = Found("New", 10);
		City third = Found("Third", 5);
		old.perPlayerCulture[player] = 90;
		var forbidden = gameData.Buildings.Single(b => b.name == "Forbidden Palace");
		third.AddBuilding(forbidden);
		player.government = gameData.governments.Single(g => g.name == "Despotism");
		if (Palace.requiredTech != null)
			player.knownTechs.Add(Palace.requiredTech.id);
		Assert.True(Palace.CanProduce(next, []));
		next.SetItemBeingProduced(Palace);
		Assert.False(Palace.CanProduce(third, []));
		Assert.True(next.corruption > 0);
		next.SetStoredShields(player.ShieldCost(Palace));
		next.HandleCityProduction(gameData);

		Assert.Same(next, Assert.Single(player.cities, c => c.IsCapital()));
		Assert.DoesNotContain(old.constructed_buildings, b => b.building.isCenterOfEmpire);
		Assert.Equal(90, old.GetCulture());
		Assert.Contains(third, player.citiesWithCorruptionWonders);
		Assert.DoesNotContain(old, player.citiesWithCorruptionWonders);
		Assert.Equal(0, next.rankIndex);
		Assert.Equal(0, next.corruption);
		Assert.True(old.corruption > 0);
		Assert.True(gameData.GetTradeNetwork().ConnectedToCapital(player, next));

		var loaded = SaveGame.FromGameData(gameData).Clone().ToGameData(fixture.behaviors);
		var capital = loaded.players.Single(p => p.id == player.id).cities.Single(c => c.IsCapital());
		Assert.Equal(next.id, capital.id);
		Assert.Contains(capital.constructed_buildings, b => b.building.isCenterOfEmpire);
	}

	[Fact]
	public void EqualDistanceRanksUseFoundingTurnThenCityIdEvenAfterTransfer() {
		City capital = Found("Capital", 0);
		var sites = gameData.map.tiles.Where(t => t.IsLand() && t.IsAllowCities() && !t.HasCity()
				&& t.unitsOnTile.Count == 0 && t.DistanceTo(capital.location) >= 4)
			.GroupBy(t => t.RankDistanceTo(capital.location))
			.First(g => g.Any(t => t.DistanceTo(g.First()) >= 4));
		var first = CityInteractions.BuildCity(sites.First(), player, "First");
		var last = CityInteractions.BuildCity(sites.First(t => t.DistanceTo(first.location) >= 4), player, "Last");
		first.foundedTurn = 5;
		last.foundedTurn = 2;
		player.DoCorruptionCalculations(gameData);
		Assert.Equal(1, last.rankIndex);
		Assert.Equal(2, first.rankIndex);

		first.foundedTurn = last.foundedTurn;
		player.cities.Reverse();
		player.DoCorruptionCalculations(gameData);
		Assert.Equal(1, first.rankIndex);
		Assert.Equal(2, last.rankIndex);
	}

	[Fact]
	public void DestroyingAnotherCityLeavesTheCapitalAlone() {
		City capital = Found("Capital", 0);
		City other = Found("Other", 3);

		CityInteractions.DestroyCity(other);

		Assert.True(capital.IsCapital());
		Assert.Single(player.cities, c => c.IsCapital());
	}

	[Fact]
	public void DestroyingTheLastCityLeavesNoCapital() {
		City capital = Found("Capital", 0);

		CityInteractions.DestroyCity(capital);

		Assert.Empty(player.cities);
	}

	[Fact]
	public void AFoundedCitysFirstCitizenIsOfItsOwnersNationality() {
		City city = Found("Capital", 0);
		Assert.Same(player.civilization, city.residents.Single().nationality);
	}

	[Fact]
	public void RulesetDefinesTheNeighborDistance() {
		// The value must come from ruleset.json, not just the Rules default.
		using JsonDocument ruleset = JsonDocument.Parse(File.ReadAllText(Path.Combine(PathUtils.GameModesDir, "civ3", "ruleset.json")));
		int rulesetDistance = ruleset.RootElement.GetProperty("rules").GetProperty("capitalNeighborDistance").GetInt32();

		Assert.Equal(8, rulesetDistance);
		Assert.Equal(rulesetDistance, fixture.saveGame.Rules.CapitalNeighborDistance);
		Assert.Equal(rulesetDistance, gameData.rules.CapitalNeighborDistance);
	}

	// Saves made before these existed have no neighbor distance rule, and their
	// cities' founding citizens have no nationality.
	[Fact]
	public void OlderSavesGetTheDefaultDistanceAndOwnFoundingCitizens() {
		City city = Found("Capital", 0);
		string path = Path.Combine(Path.GetTempPath(), "openciv3-capital-old-save.json");
		SaveGame.FromGameData(gameData).Save(path);
		JsonNode save = JsonNode.Parse(File.ReadAllText(path));
		Assert.True(save["rules"].AsObject().Remove("capitalNeighborDistance"));
		JsonObject founder = save["cities"].AsArray().Single(c => (string)c["name"] == "Capital")["residents"][0].AsObject();
		Assert.True(founder.Remove("nationality"));
		File.WriteAllText(path, save.ToJsonString());

		SaveGame oldSave = SaveGame.Load(path, s => s, s => s);
		File.Delete(path);
		C7GameData.GameData loaded = oldSave.ToGameData(fixture.behaviors);

		Assert.Equal(8, loaded.rules.CapitalNeighborDistance);
		City loadedCity = loaded.cities.Single(c => c.name == "Capital");
		Assert.Same(loadedCity.owner.civilization, loadedCity.residents.Single().nationality);
	}
}
