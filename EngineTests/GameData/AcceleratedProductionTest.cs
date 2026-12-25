using System;
using System.Text.Json;
using C7Engine;
using C7GameData;
using C7GameData.Save;
using Xunit;

namespace EngineTests.GameData;

public class AcceleratedProductionTest {
	private static (C7GameData.GameData game, Player player) Setup(bool? fast) {
		var rules = new Rules {
			AcceleratedProduction = fast,
			MaximumLevel1CitySize = 6, MaximumLevel2CitySize = 12,
			MinimumResearchTime = 4, MaximumResearchTime = 50
		};
		var game = new C7GameData.GameData {
			gameDifficulty = new Difficulty { AiCostFactor = 8 },
			rules = rules, map = new GameMap { techRate = 240 }
		};
		var player = new Player { id = ID.FromString("player-1"), isHuman = true, rules = rules,
			civilization = new Civilization("Test") };
		game.players.Add(player);
		EngineStorage.InitializeGameDataForTests(game);
		return (game, player);
	}

	[Theory]
	[InlineData(null)]
	[InlineData(false)]
	[InlineData(true)]
	public void ProductionUsesExistingDiscountsAndDoesNotMutatePrototypes(bool? fast) {
		var (game, player) = Setup(fast);
		int divisor = OperatingSystem.IsIOS() && fast == true ? 2 : 1;
		var worker = new UnitPrototype { shieldCost = 10 };
		var temple = new Building(new SaveBuilding { name = "Temple", shieldCost = 60,
			traits = [Civilization.Trait.Religious] }, game);
		Assert.Equal(10 / divisor, player.ShieldCost(worker));
		Assert.Equal(60 / divisor, player.ShieldCost(temple));
		player.civilization.traits.Add(Civilization.Trait.Religious);
		Assert.Equal(30 / divisor, player.ShieldCost(temple));
		Assert.Equal(1, player.ShieldCost(new UnitPrototype { shieldCost = 1 }));
		Assert.Equal(0, player.ShieldCost(new UnitPrototype()));
		Assert.Equal(int.MaxValue, player.ShieldCost(null));
		player.isHuman = false;
		Assert.Equal(8 / divisor, player.ShieldCost(worker));
		Assert.Equal(24 / divisor, player.ShieldCost(temple));
		Assert.Equal(10, worker.shieldCost);
		Assert.Equal(60, temple.shieldCost);
	}

	[Theory]
	[InlineData(1, 20)]
	[InlineData(6, 20)]
	[InlineData(7, 40)]
	[InlineData(12, 40)]
	[InlineData(13, 60)]
	public void GrowthUsesCitySizeAndKeepsStoredFood(int population, int normal) {
		var (_, player) = Setup(true);
		var city = new City(Tile.NONE, player, "Test", ID.None("city")) { foodStored = 7 };
		for (int i = 0; i < population; i++) city.residents.Add(new CityResident());
		Assert.Equal(OperatingSystem.IsIOS() ? normal / 2 : normal, city.FoodNeededToGrow());
		Assert.Equal(7, city.foodStored);
	}

	[Fact]
	public void TechnologyCostScalesBeforeExistingProgress() {
		var (game, player) = Setup(true);
		var tech = new Tech { id = ID.FromString("tech-1"), Cost = 4 };
		player.SetCurrentlyResearchedTech(tech.id);
		player.beakers = 8;
		int cost = OperatingSystem.IsIOS() ? 48 : 96;
		Assert.Equal(cost - 8, game.TechCostFor(tech, player));
		Assert.Equal((cost - 8) / 4, player.EstimateTurnsToResearch(game, tech, 4));
		Assert.Equal(4, player.EstimateTurnsToResearch(game, tech, 1000));
		Assert.Equal(8, player.beakers);
	}

	[Fact]
	public void IosCheckpointKeepsTheOptionWithoutHalvingBaseCostsAgain() {
		var save = new SaveGame();
		Assert.Null(save.Rules.AcceleratedProduction);
		save.Rules.AcceleratedProduction = true;
		for (int i = 0; i < 2; i++) {
			byte[] json = JsonSerializer.SerializeToUtf8Bytes(save, IosSaveJson.Options);
			save = JsonSerializer.Deserialize<SaveGame>(json, IosSaveJson.Options);
			Assert.True(save.Rules.AcceleratedProduction);
			Assert.Equal(20, save.Rules.FoodNeededToGrowForLevel1Cities);
		}
	}
}
