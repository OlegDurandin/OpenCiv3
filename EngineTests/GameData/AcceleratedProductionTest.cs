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

	[Fact]
	public void ResearchDiscountCountsOnlyLivingContactsAndTruncatesIntermediateCosts() {
		var (game, player) = Setup(false);
		var tech = new Tech { id = ID.FromString("tech-1"), Cost = 4 };
		for (int i = 2; i <= 6; i++) {
			var rival = new Player { id = ID.FromString($"player-{i}"), defeated = i == 5, civilization = new Civilization("Rival") { isBarbarian = i == 6 } };
			game.players.Add(rival);
			if (i != 3) player.playerRelationships[rival.id] = new PlayerRelationship();
			if (i != 4) rival.knownTechs.Add(tech.id);
		}
		// Four living nations, one known source. Floor(40 * 6/7) = 34.
		Assert.Equal(OperatingSystem.IsIOS() ? 81 : 54, game.TechCostFor(tech, player));
	}

	[Fact]
	public void OnlyCurrentResearchUsesElapsedTurnsAndPausedTurnsDoNotCount() {
		var (game, player) = Setup(false);
		var current = new Tech { id = ID.FromString("tech-1"), Cost = 4 };
		var next = new Tech { id = ID.FromString("tech-2"), Cost = 4 };
		game.techs.Add(current);
		player.SetCurrentlyResearchedTech(current.id);
		player.turnsResearched = 3;
		player.beakers = 10;
		Assert.Equal(1, player.EstimateTurnsToResearch(game, current, 100));
		Assert.Equal(OperatingSystem.IsIOS() ? 4 : 1, player.EstimateTurnsToResearch(game, next, 100));
		Assert.Equal(OperatingSystem.IsIOS() ? 50 : 47, player.EstimateTurnsToResearch(game, next, 1));
		player.DoPerTurnScienceUpdates(game, 0);
		Assert.Equal(OperatingSystem.IsIOS() ? 3 : 4, player.turnsResearched);
		Assert.Equal(10, player.beakers);
	}
}
