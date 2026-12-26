using System.Linq;
using C7Engine;
using C7GameData;
using C7GameData.Save;
using Xunit;

namespace EngineTests.GameData;

public class CityProductionBonusTest {
	private static City MakeCity() {
		C7GameData.GameData gameData = new() {
			gameDifficulty = new Difficulty(),
		};
		EngineStorage.InitializeGameDataForTests(gameData);
		Player player = new() {
			civilization = new Civilization(),
		};
		City city = new City(Tile.NONE, player, "Factory Town", ID.None("city"));
		player.cities.Add(city);
		return city;
	}

	private static Building MakeBuilding(string name, double productionBonus, Building requiredBuilding = null, bool isPowerPlant = false) {
		SaveBuilding save = new() {
			name = name,
			productionBonus = productionBonus,
		};
		if (isPowerPlant) {
			save.flags.Add(SaveBuilding.Flag.ReplacesOtherBuildings);
		}
		Building building = new(save, EngineStorage.gameData);
		building.requiredBuilding = requiredBuilding;
		return building;
	}

	[Fact]
	public void NoProductionBuildings_NoBonus() {
		City city = MakeCity();

		Assert.Equal(1.0, city.ProductionMultiplier());
	}

	[Fact]
	public void Factory_AddsItsBonus() {
		City city = MakeCity();
		city.AddBuilding(MakeBuilding("Factory", 0.5));

		Assert.Equal(1.5, city.ProductionMultiplier());
	}

	[Fact]
	public void FactoryAndManufacturingPlant_Stack() {
		City city = MakeCity();
		Building factory = MakeBuilding("Factory", 0.5);
		city.AddBuilding(factory);
		city.AddBuilding(MakeBuilding("Manufacturing Plant", 0.5, requiredBuilding: factory));

		Assert.Equal(2.0, city.ProductionMultiplier());
	}

	[Fact]
	public void OnlyTheBestPowerPlantCounts() {
		City city = MakeCity();
		Building factory = MakeBuilding("Factory", 0.5);
		city.AddBuilding(factory);
		city.AddBuilding(MakeBuilding("Coal Plant", 0.5, requiredBuilding: factory, isPowerPlant: true));
		city.AddBuilding(MakeBuilding("Nuclear Plant", 1.0, requiredBuilding: factory, isPowerPlant: true));

		Assert.Equal(2.5, city.ProductionMultiplier());
	}

	[Fact]
	public void ReplacementRemovesOldPlantUpkeepAndPollutionEvenWhenTheNewPlantIsWeaker() {
		var city = MakeCity();
		var factory = MakeBuilding("Factory", 0.5);
		var manufacturing = MakeBuilding("Manufacturing Plant", 0.5, factory);
		var coal = MakeBuilding("Coal Plant", 0.5, factory, true);
		var nuclear = MakeBuilding("Nuclear Plant", 1, factory, true);
		var solar = MakeBuilding("Solar Plant", 0.5, factory, true);
		coal.maintenanceCost = nuclear.maintenanceCost = solar.maintenanceCost = 3;
		coal.pollution = 2;
		city.AddBuilding(factory);
		city.AddBuilding(manufacturing);
		city.AddBuilding(coal);
		Assert.Equal(2, CityPollution.BuildingPoints(city.ActiveBuildings()));
		Assert.Equal(0, city.AdditionalMaintenance(nuclear));
		Assert.Equal(2.5, city.ProductionMultiplier());
		city.AddBuilding(nuclear);
		Assert.Equal(3, city.MaintenanceCostsRaw());
		Assert.Equal(0, CityPollution.BuildingPoints(city.ActiveBuildings()));
		Assert.Equal(3.0, city.ProductionMultiplier());
		Assert.DoesNotContain(coal, city.ActiveBuildings());
		city.AddBuilding(solar);
		Assert.Equal(2.5, city.ProductionMultiplier());
		Assert.Equal(solar, city.ActiveBuildings().Single(b => b.replacesOtherBuildings));
	}

	[Fact]
	public void PowerPlantWithoutFactory_GivesNoBonus() {
		City city = MakeCity();
		Building factory = MakeBuilding("Factory", 0.5);
		city.AddBuilding(MakeBuilding("Coal Plant", 0.5, requiredBuilding: factory, isPowerPlant: true));

		Assert.Equal(1.0, city.ProductionMultiplier());
	}
}
