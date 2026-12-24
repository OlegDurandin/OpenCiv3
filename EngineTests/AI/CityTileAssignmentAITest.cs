using System.Collections.Generic;
using C7Engine;
using C7Engine.AI;
using C7GameData;
using C7GameData.Save;
using EngineTests.Utils;
using Xunit;

namespace EngineTests.AI;

public class CityTileAssignmentAITest : MapBase {
	private readonly CitizenType laborer = new() { IsDefaultCitizen = true };
	private readonly CitizenType entertainer = new() { Luxuries = 2 };

	private (C7GameData.GameData gameData, City city, List<Tile> surroundings) MakeCity() {
		C7GameData.GameData gameData = new() {
			gameDifficulty = new Difficulty { NumberOfCitizensBornContent = 0 },
			rules = new Rules { MaximumLevel1CitySize = 6, MaximumLevel2CitySize = 12 },
		};
		gameData.citizenTypes.AddRange([laborer, entertainer]);
		EngineStorage.InitializeGameDataForTests(gameData);

		Player player = MakeTestPlayer([]);
		// The mood calculation looks up the player's cities in the trade network.
		gameData.players.Add(player);
		player.rules = new Rules { MaxRankOfWorkableTiles = 1, MaximumLevel1CitySize = 6, MaximumLevel2CitySize = 12 };

		InitilizeStartTile(MakeDesertTile(), new TileLocation(10, 10));
		Tile center = startTile;
		List<Tile> tiles = SurroundTile(center, MakeDesertTile);
		InitPartialGameMap(20, 20, tiles);

		City city = new City(center, player, "Ironton", ID.None("city"));
		center.cityAtTile = city;
		player.cities.Add(city);
		foreach (Tile t in tiles) {
			t.owningCity = city;
		}
		tiles.Remove(center);
		return (gameData, city, tiles);
	}

	private CityResident AddWorker(City city, Tile tile = null) {
		CityResident resident = new() { citizenType = laborer, city = city, nationality = city.owner.civilization };
		city.AddCitizen(resident);
		if (tile != null) {
			resident.tileWorked = tile;
			tile.personWorkingTile = resident;
		}
		return resident;
	}

	[Fact]
	public void GovernorValuesTheFoodProvidedByLocalBuildings() {
		var (game, city, tiles) = MakeCity();
		game.gameDifficulty.NumberOfCitizensBornContent = 2;
		tiles[0].overlayTerrainType.baseFoodProduction = 1;
		tiles[0].overlayTerrainType.baseCommerceProduction = 1;
		tiles[1].overlayTerrainType.baseFoodProduction = 2;
		var worker = AddWorker(city);
		city.SetGovernor(game, GovernorFocus.Balanced);
		Assert.Same(tiles[1], worker.tileWorked);
		var harbor = new Building(new SaveBuilding { name = "Harbor" }, game);
		harbor.tileModifier = y => {
			if (y.tile == tiles[0] && y.type == Tile.YieldType.Food)
				y.bonus++;
		};
		city.AddBuilding(harbor);
		city.ReassignCitizens(game, true);
		Assert.Same(tiles[0], worker.tileWorked);
		Assert.Equal(2, city.FoodGrowthPerTurn());
		Assert.Null(tiles[1].personWorkingTile);
	}

	[Fact]
	public void ProductionFocusFeedsTheWholeCityBeforeChoosingMines() {
		var (game, city, tiles) = MakeCity();
		game.gameDifficulty.NumberOfCitizensBornContent = 2;
		tiles[0].overlayTerrainType.baseFoodProduction = 2;
		tiles[1].overlayTerrainType.baseShieldProduction = 5;
		tiles[2].overlayTerrainType.baseShieldProduction = 4;
		AddWorker(city);
		AddWorker(city);
		city.SetGovernor(game, GovernorFocus.Production);
		Assert.Equal(0, city.FoodGrowthPerTurn());
		Assert.NotNull(tiles[0].personWorkingTile);
		Assert.NotNull(tiles[1].personWorkingTile);
	}

	[Fact]
	public void SpareSpecialistsFollowTheBudgetAndTechnologyWhileKeepingOrder() {
		var (game, city, tiles) = MakeCity();
		var scientist = new CitizenType { Research = 3, PrerequisiteTech = ID.FromString("tech-1") };
		var taxman = new CitizenType { Taxes = 2 };
		game.citizenTypes.AddRange([scientist, taxman]);
		city.owner.SetCurrentlyResearchedTech(ID.FromString("tech-2"));
		city.owner.gold = 100;
		var worker = AddWorker(city);
		city.SetGovernor(game, GovernorFocus.Balanced);
		Assert.Same(taxman, worker.citizenType);
		city.owner.knownTechs.Add(scientist.PrerequisiteTech);
		city.ReassignCitizens(game, true);
		Assert.Same(scientist, worker.citizenType);
		city.owner.gold = 0;
		city.ReassignCitizens(game, true);
		Assert.Same(taxman, worker.citizenType);
		tiles[0].overlayTerrainType.baseFoodProduction = 2;
		AddWorker(city);
		city.ReassignCitizens(game, true);
		Assert.Equal(City.Mood.Happy, city.RecalculateCitizenMoods(game));
		Assert.Contains(city.residents, r => r.citizenType == entertainer);
	}

	[Fact]
	public void BalancedTownAvoidsGrowingBeyondItsLastFoodSource() {
		var (game, city, tiles) = MakeCity();
		game.gameDifficulty.NumberOfCitizensBornContent = 2;
		tiles[0].overlayTerrainType.baseFoodProduction = 1;
		tiles[1].overlayTerrainType.baseShieldProduction = 1;
		var resident = AddWorker(city);
		city.SetGovernor(game, GovernorFocus.Balanced);
		Assert.Same(tiles[1], resident.tileWorked);
		city.SetGovernor(game, GovernorFocus.Growth);
		Assert.Same(tiles[0], resident.tileWorked);
		tiles[2].overlayTerrainType.baseFoodProduction = 1;
		city.SetGovernor(game, GovernorFocus.Balanced);
		Assert.Equal(1, city.FoodGrowthPerTurn());
	}

	[Fact]
	public void CappedCityPrefersShieldsOverSurplusFood() {
		var (game, city, tiles) = MakeCity();
		game.gameDifficulty.NumberOfCitizensBornContent = 1;
		game.rules.MaximumLevel1CitySize = city.owner.rules.MaximumLevel1CitySize = 1;
		tiles[0].overlayTerrainType.baseFoodProduction = 3;
		tiles[1].overlayTerrainType.baseShieldProduction = 1;
		var resident = AddWorker(city);
		city.SetGovernor(game, GovernorFocus.Balanced);
		Assert.Equal(0, city.FoodGrowthPerTurn());
		Assert.Same(tiles[1], resident.tileWorked);
	}

	[Theory]
	[InlineData(0, 0)]
	[InlineData(10, 1)]
	public void LuxurySpendingIsKeptOnlyWhenItFreesEnoughFarmers(int commerce, int expectedRate) {
		var (game, city, tiles) = MakeCity();
		city.owner.scienceRate = city.owner.luxuryRate = 0;
		for (int i = 0; i < 2; i++) {
			tiles[i].overlayTerrainType.baseFoodProduction = 1;
			tiles[i].overlayTerrainType.baseCommerceProduction = commerce;
			AddWorker(city);
		}
		city.ReassignCitizens(game, true);
		Assert.True(city.FoodGrowthPerTurn() < 0);
		PlayerAI.RelieveFoodShortages(city.owner, game, 5);
		Assert.Equal(expectedRate, city.owner.luxuryRate);
		Assert.Equal(expectedRate > 0, city.FoodGrowthPerTurn() >= 0);
		Assert.Equal(City.Mood.Happy, city.RecalculateCitizenMoods(game));
	}

	[Fact]
	public void GrowthEstimateRespectsSizeLimitsAndStoredFood() {
		var (game, city, tiles) = MakeCity();
		game.rules.MaximumLevel1CitySize = city.owner.rules.MaximumLevel1CitySize = 1;
		tiles[0].overlayTerrainType.baseFoodProduction = 2;
		AddWorker(city, tiles[0]);
		city.foodStored = city.FoodNeededToGrow();
		Assert.Equal(int.MaxValue, city.TurnsUntilGrowth());
		Assert.Equal(-2, CityTileAssignmentAI.TargetTileFoodAmount(city, 1));
		city.HandleCityGrowth(game);
		Assert.Single(city.residents);
		city.AddBuilding(new Building(new SaveBuilding { name = "Aqueduct" }, game) { allowsCitySize2 = true });
		Assert.Equal(1, city.TurnsUntilGrowth());
		city.HandleCityGrowth(game);
		Assert.Equal(2, city.residents.Count);
		game.rules.MaximumLevel2CitySize = city.owner.rules.MaximumLevel2CitySize = 2;
		city.foodStored = city.FoodNeededToGrow();
		Assert.Equal(int.MaxValue, city.TurnsUntilGrowth());
		city.AddBuilding(new Building(new SaveBuilding { name = "Hospital" }, game) { allowsCitySize3 = true });
		Assert.Equal(1, city.TurnsUntilGrowth());
	}

	[Fact]
	public void FoodTargetPlansForCitizensNotYetPlaced() {
		(_, City city, _) = MakeCity();
		AddWorker(city);

		// The city centre makes 2 food. One citizen needs 2 food plus the
		// desired surplus, so the unplaced citizen has to cover the rest.
		int surplus = CityTileAssignmentAI.DesiredFoodSurplusPerTurn;
		Assert.Equal(2 + surplus - 2, CityTileAssignmentAI.TargetTileFoodAmount(city, 0));

		// While rebuilding a 4 citizen city, the target must account for all
		// four rather than just the one added so far.
		Assert.Equal(4 * 2 + surplus - 2, CityTileAssignmentAI.TargetTileFoodAmount(city, 4));

		// Passing fewer citizens than the city already has can't lower the target.
		Assert.Equal(2 + surplus - 2, CityTileAssignmentAI.TargetTileFoodAmount(city, 1));
	}

	// An unhappy city needs an entertainer. It should come from the worker on
	// the least valuable tile, not whoever happened to be placed last, or the
	// citizen placed to cover the city's food gets undone while a worker on a
	// food-less hill stays and the city starves.
	[Fact]
	public void UnhappyCity_MakesEntertainerOfWorkerOnLeastValuableTile() {
		(C7GameData.GameData gameData, City city, List<Tile> surroundings) = MakeCity();
		Tile hill = surroundings[0];
		hill.overlayTerrainType.baseShieldProduction = 3;
		Tile grassland = surroundings[1];
		grassland.overlayTerrainType.baseFoodProduction = 2;

		CityResident hillWorker = AddWorker(city, hill);
		CityResident newResident = AddWorker(city);

		CityTileAssignmentAI.AssignNewCitizenToTile(gameData, newResident, manageMoods: true, totalResidents: 2);

		// The new citizen takes the grassland and keeps it.
		Assert.Same(grassland, newResident.tileWorked);
		Assert.Same(newResident, grassland.personWorkingTile);
		Assert.True(newResident.citizenType.IsDefaultCitizen);

		// The worker on the hill becomes the entertainer and frees the tile.
		Assert.Same(Tile.NONE, hillWorker.tileWorked);
		Assert.Null(hill.personWorkingTile);
		Assert.Same(entertainer, hillWorker.citizenType);
	}

	[Fact]
	public void UnhappyCity_MakesNewCitizenAnEntertainerWhenThereIsNoTileForThem() {
		(C7GameData.GameData gameData, City city, List<Tile> surroundings) = MakeCity();
		// Every surrounding tile yields nothing, so the new citizen finds no
		// tile worth working and is already a specialist before the mood check.
		CityResident newResident = AddWorker(city);

		CityTileAssignmentAI.AssignNewCitizenToTile(gameData, newResident, manageMoods: true, totalResidents: 1);

		Assert.Same(Tile.NONE, newResident.tileWorked);
		Assert.Same(entertainer, newResident.citizenType);
	}
}
