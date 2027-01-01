using System.Collections.Generic;
using System.Linq;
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

	[Theory]
	[InlineData(0, 1, true)]
	[InlineData(2, 3, true)]
	[InlineData(3, 3, false)]
	public void RevolutionChecksHowLongStoresCanCoverTheTilePenalty(int food, int duration, bool wait) {
		var (game, city, tiles) = MakeCity();
		// Isolate the tile penalty from the separate loss of public order.
		game.gameDifficulty.NumberOfCitizensBornContent = 4;
		var original = city.owner.government;
		var transition = new Government { transitionType = true, hasTilePenalty = true,
			corruptionType = Government.CorruptionType.Catastrophic };
		city.foodStored = food;
		tiles[0].overlayTerrainType.baseFoodProduction = 3;
		tiles[1].overlayTerrainType.baseFoodProduction = 3;
		tiles[2].overlayTerrainType.baseFoodProduction = 1;
		foreach (var tile in tiles.Take(4))
			AddWorker(city, tile);
		Assert.Equal(1, city.FoodGrowthPerTurn());
		Assert.Equal(wait, DomesticAI.NeedsFoodBeforeRevolution(city, transition, duration, game));
		Assert.Same(original, city.owner.government);
		Assert.Equal(food, city.foodStored);
		city.foodStored = city.FoodNeededToGrow() - 1;
		Assert.False(DomesticAI.NeedsFoodBeforeRevolution(city, transition, duration, game));
		tiles[2].overlayTerrainType.baseFoodProduction = 0;
		city.foodStored = 0;
		Assert.False(DomesticAI.NeedsFoodBeforeRevolution(city, transition, duration, game));
	}

	[Theory]
	[InlineData(1, 0, true)]
	[InlineData(1, 3, false)]
	[InlineData(3, 0, false)]
	public void RevolutionAllowsForLostLuxuryIncomeWithoutChangingTheCity(int content, int stored, bool wait) {
		var (game, city, tiles) = MakeCity();
		game.gameDifficulty.NumberOfCitizensBornContent = content;
		var player = city.owner;
		player.isHuman = false;
		city.capital = true; // without one there is nothing to lose
		player.luxuryRate = 2;
		player.scienceRate = 5;
		player.taxRate = 3;
		var original = player.government;
		var transition = new Government { transitionType = true, scienceRateCap = 0, hasTilePenalty = true,
			corruptionType = Government.CorruptionType.Catastrophic };
		city.foodStored = stored;
		for (int i = 0; i < 3; i++) {
			tiles[i].overlayTerrainType.baseFoodProduction = i == 0 ? 3 : 1;
			tiles[i].overlayTerrainType.baseCommerceProduction = 4;
			AddWorker(city, tiles[i]);
		}
		Assert.Equal(City.Mood.Happy, city.RecalculateCitizenMoods(game));
		city.residents[0].hasImportedMood = true;
		var before = city.residents.Select(r => (r.mood, r.hasImportedMood, r.tileWorked)).ToList();

		Assert.Equal(wait, DomesticAI.NeedsFoodBeforeRevolution(city, transition, 3, game));
		Assert.Same(original, player.government);
		Assert.Equal((2, 5, 3), (player.luxuryRate, player.scienceRate, player.taxRate));
		Assert.Equal(before, city.residents.Select(r => (r.mood, r.hasImportedMood, r.tileWorked)));
		Assert.Equal(stored, city.foodStored);
	}

	[Theory]
	[InlineData(3, true)]
	[InlineData(6, false)]
	public void TransitionCanRequireMoreThanOneEntertainer(int stores, bool wait) {
		var (game, city, tiles) = MakeCity();
		var owner = city.owner;
		city.capital = true; // without one there is nothing to lose
		owner.luxuryRate = 5;
		owner.scienceRate = 3;
		owner.taxRate = 2;
		var before = owner.government;
		city.foodStored = stores;
		foreach (var (tile, food) in tiles.Zip(new[] { 3, 3, 1, 0 })) {
			tile.overlayTerrainType.baseFoodProduction = food;
			tile.overlayTerrainType.baseCommerceProduction = 5;
			AddWorker(city, tile);
		}
		Assert.Equal(City.Mood.Happy, city.RecalculateCitizenMoods(game));
		var jobs = city.residents.Select(r => (r.citizenType, r.tileWorked, r.mood)).ToList();
		var anarchy = new Government { transitionType = true, hasTilePenalty = true, scienceRateCap = 0,
			corruptionType = Government.CorruptionType.Catastrophic };
		// Losing two fields leaves two farmers and the city centre feeding four.
		Assert.Equal(wait, DomesticAI.NeedsFoodBeforeRevolution(city, anarchy, 3, game));
		Assert.Equal(jobs, city.residents.Select(r => (r.citizenType, r.tileWorked, r.mood)));
		Assert.All(city.residents, r => Assert.Same(r, r.tileWorked.personWorkingTile));
		Assert.Same(before, owner.government);
		Assert.Equal((2, 3, 5), (owner.taxRate, owner.scienceRate, owner.luxuryRate));
	}

	[Fact]
	public void VoluntaryTransitionMustRepayLostOutputDuringTheCooldown() {
		var (_, city, tiles) = MakeCity();
		var player = city.owner;
		player.government.hasTilePenalty = false;
		tiles[0].overlayTerrainType.baseCommerceProduction = 4;
		tiles[0].overlayTerrainType.baseShieldProduction = 3;
		AddWorker(city, tiles[0]);
		Assert.False(DomesticAI.RecoversTransitionCost(player, 1.5, 6));
		Assert.True(DomesticAI.RecoversTransitionCost(player, 1.5, 2));
		Assert.True(DomesticAI.RecoversTransitionCost(player, double.PositiveInfinity, 6));
		player.government.hasTilePenalty = true;
		Assert.True(DomesticAI.RecoversTransitionCost(player, 1.5, 6));
	}

	[Theory]
	[InlineData(1, 0, 1, false, true)]
	[InlineData(10, 1, 1, false, true)]
	[InlineData(11, 0, 1, false, false)]
	[InlineData(1, 2, 1, false, false)]
	[InlineData(1, 0, 0, false, false)]
	[InlineData(1, 0, 1, true, false)]
	public void OccupationBuildsARealReserveOnlyForResidentsWhoCanReturn(int age, int stores,
			int law, bool human, bool prepare) {
		var (game, city, tiles) = MakeCity();
		city.owner.isHuman = human;
		game.turn = 20;
		game.gameDifficulty.NumberOfCitizensBornContent = 4;
		game.gameDifficulty.MilitaryLaw = law;
		city.lastConquestTurn = game.turn - age;
		city.foodStored = stores;
		tiles[0].overlayTerrainType.baseFoodProduction = 2;
		tiles[2].overlayTerrainType.baseFoodProduction = 1;
		AddWorker(city, tiles[0]);
		var farmer = AddWorker(city, tiles[1]);
		var returning = AddWorker(city);
		Resistance.StartResisting(returning);
		var guard = MakeLandUnit();
		guard.owner = city.owner;
		guard.unitType.attack = 1;
		city.location.unitsOnTile.Add(guard);

		Assert.Equal(0, city.FoodGrowthPerTurn());
		Assert.Equal(prepare, CityTileAssignmentAI.PrepareForReturningResidents(city, game));
		Assert.Equal(stores, city.foodStored);
		Assert.Same(prepare ? tiles[2] : tiles[1], farmer.tileWorked);
		Assert.Same(farmer, farmer.tileWorked.personWorkingTile);
		Assert.True(returning.isResisting);
		Assert.Same(Tile.NONE, returning.tileWorked);
		city.HandleCityGrowth(game);
		Assert.Equal(stores + (prepare ? 1 : 0), city.foodStored);
		if (!prepare) return;
		game.turn++;
		Resistance.QuellResisters(city, game);
		Assert.False(returning.isResisting);
		Assert.Equal(-1, city.FoodGrowthPerTurn());
		city.HandleCityGrowth(game);
		Assert.Equal(3, city.residents.Count);
		Assert.Equal(stores, city.foodStored);
	}

	[Theory]
	[InlineData(4, 1, true)]
	[InlineData(6, 1, false)]
	[InlineData(3, 0, false)]
	public void ReserveCoversExistingDeficitAsWellAsReturningCitizen(int stores, int law, bool prepare) {
		var (game, city, tiles) = MakeCity();
		city.owner.isHuman = false;
		city.lastConquestTurn = game.turn;
		game.gameDifficulty.NumberOfCitizensBornContent = 4;
		game.gameDifficulty.MilitaryLaw = law;
		var guard = MakeLandUnit();
		guard.owner = city.owner;
		guard.unitType.attack = 1;
		city.location.unitsOnTile.Add(guard);
		AddWorker(city, tiles[0]);
		AddWorker(city, tiles[1]);
		var returning = AddWorker(city);
		Resistance.StartResisting(returning);
		tiles[2].overlayTerrainType.baseFoodProduction = 1;
		city.foodStored = stores;
		Assert.Equal(-2, city.FoodGrowthPerTurn());
		Assert.Equal(prepare, CityTileAssignmentAI.PrepareForReturningResidents(city, game));
		Assert.Equal(stores, city.foodStored);
		Assert.Equal(prepare ? -1 : -2, city.FoodGrowthPerTurn());
		if (!prepare) return;
		city.HandleCityGrowth(game);
		Assert.Equal(3, city.foodStored);
		game.turn++;
		Resistance.QuellResisters(city, game);
		Assert.False(returning.isResisting);
		Assert.Equal(-3, city.FoodGrowthPerTurn());
		city.HandleCityGrowth(game);
		Assert.Equal(0, city.foodStored);
		Assert.Equal(3, city.residents.Count);
	}

	[Theory]
	[InlineData(2, true)]
	[InlineData(1, false)]
	public void ReserveNeedsTwoTradeFieldsToKeepOrder(int trade, bool prepare) {
		var (game, city, tiles) = MakeCity();
		var player = city.owner;
		player.isHuman = false;
		player.taxRate = 9;
		player.scienceRate = 0;
		player.luxuryRate = 1;
		player.government.militaryPoliceLimit = 0;
		game.gameDifficulty.NumberOfCitizensBornContent = 2;
		game.gameDifficulty.MilitaryLaw = 1;
		city.lastConquestTurn = game.turn;
		var guard = MakeLandUnit();
		guard.owner = player;
		guard.unitType.attack = 1;
		city.location.unitsOnTile.Add(guard);
		foreach (var tile in tiles.Take(3)) tile.overlayTerrainType.baseFoodProduction = 2;
		tiles[3].overlayTerrainType.baseFoodProduction = 1;
		foreach (var tile in tiles.Skip(2).Take(2)) tile.overlayTerrainType.baseCommerceProduction = trade;
		AddWorker(city, tiles[0]);
		AddWorker(city, tiles[1]);
		AddWorker(city).citizenType = entertainer;
		var returning = AddWorker(city);
		Resistance.StartResisting(returning);
		var original = city.residents.Select(r => (r.tileWorked, r.citizenType)).ToList();
		Assert.Equal(0, city.FoodGrowthPerTurn());
		Assert.Equal(prepare, CityTileAssignmentAI.PrepareForReturningResidents(city, game));
		Assert.Equal(prepare ? 1 : 0, city.FoodGrowthPerTurn());
		Assert.True(returning.isResisting);
		Assert.Equal(0, city.foodStored);
		Assert.Equal((9, 0, 1), (player.taxRate, player.scienceRate, player.luxuryRate));
		Assert.NotEqual(City.Mood.Unhappy, city.RecalculateCitizenMoods(game));
		if (!prepare) {
			Assert.Equal(original, city.residents.Select(r => (r.tileWorked, r.citizenType)));
			Assert.Null(tiles[2].personWorkingTile);
			Assert.Null(tiles[3].personWorkingTile);
			return;
		}
		Assert.All(tiles.Skip(2).Take(2), t => Assert.Same(t, t.personWorkingTile.tileWorked));
		city.HandleCityGrowth(game);
		Assert.Equal(1, city.foodStored);
	}

	[Theory]
	[InlineData(2, 0, 4, false, true)]
	[InlineData(1, 1, 4, false, true)]
	[InlineData(1, 0, 4, false, false)]
	[InlineData(2, 2, 4, false, false)]
	[InlineData(2, 0, 0, false, false)]
	[InlineData(2, 0, 4, true, false)]
	public void SpecialistPreparesFoodBeforeResistanceEnds(int food, int stores, int content, bool research, bool prepare) {
		var (game, city, tiles) = MakeCity();
		city.owner.isHuman = false;
		game.gameDifficulty.NumberOfCitizensBornContent = content;
		game.gameDifficulty.MilitaryLaw = 1;
		city.lastConquestTurn = game.turn;
		city.foodStored = stores;
		var guard = MakeLandUnit();
		guard.owner = city.owner;
		guard.unitType.attack = 1;
		city.location.unitsOnTile.Add(guard);
		tiles[0].overlayTerrainType.baseFoodProduction = food;
		tiles[1].overlayTerrainType.baseFoodProduction = 1;
		tiles[2].overlayTerrainType.baseFoodProduction = 2 - food;
		AddWorker(city, tiles[0]);
		var specialist = AddWorker(city);
		var job = research ? new CitizenType { Research = 3 } : entertainer;
		specialist.citizenType = job;
		var returning = AddWorker(city);
		Resistance.StartResisting(returning);
		int science = city.owner.AggregateFlows().beakers;
		Assert.Equal(prepare, CityTileAssignmentAI.PrepareForReturningResidents(city, game));
		Assert.Equal(stores, city.foodStored);
		Assert.True(returning.isResisting);
		Assert.Same(prepare ? laborer : job, specialist.citizenType);
		Assert.Same(prepare ? specialist : null, tiles[1].personWorkingTile);
		Assert.Equal(science, city.owner.AggregateFlows().beakers);
		if (prepare) {
			city.HandleCityGrowth(game);
			Assert.Equal(1, city.foodStored);
			game.turn++;
			Resistance.QuellResisters(city, game);
			Assert.False(returning.isResisting);
			Assert.Equal(-1, city.FoodGrowthPerTurn());
			city.HandleCityGrowth(game);
			Assert.Equal(0, city.foodStored);
			Assert.Equal(3, city.residents.Count);
		}
	}

	[Theory]
	[InlineData(false, false, false, true)]
	[InlineData(true, false, false, false)]
	[InlineData(false, true, false, false)]
	[InlineData(false, false, true, false)]
	public void RescueWithTwoFieldChangesOrKeepBothOriginalJobs(bool human, bool science, bool upkeep, bool saved) {
		var (game, city, tiles) = MakeCity();
		game.gameDifficulty.NumberOfCitizensBornContent = 4;
		var owner = city.owner;
		owner.isHuman = human;
		owner.luxuryRate = 0;
		owner.scienceRate = science ? 5 : 0;
		owner.taxRate = 10 - owner.scienceRate;
		if (upkeep)
			city.AddBuilding(new Building(new SaveBuilding { name = "Upkeep", maintenanceCost = 3 }, game));
		tiles[0].overlayTerrainType.baseFoodProduction = 2;
		tiles[1].overlayTerrainType.baseCommerceProduction = 5;
		tiles[3].overlayTerrainType.baseFoodProduction = 1;
		tiles[4].overlayTerrainType.baseFoodProduction = 1;
		AddWorker(city, tiles[0]);
		AddWorker(city, tiles[1]);
		AddWorker(city, tiles[2]);
		var original = city.residents.Select(r => r.tileWorked).ToList();
		Assert.Equal(-2, city.FoodGrowthPerTurn());
		Assert.Equal(saved, CityTileAssignmentAI.RescueHarvest(city, game));
		Assert.Equal(saved ? 0 : -2, city.FoodGrowthPerTurn());
		Assert.Equal(3, tiles.Count(t => t.personWorkingTile != null));
		Assert.All(city.residents, r => Assert.Same(r, r.tileWorked.personWorkingTile));
		if (saved) {
			Assert.Null(tiles[1].personWorkingTile);
			Assert.Null(tiles[2].personWorkingTile);
			city.HandleCityGrowth(game);
			Assert.Equal(3, city.residents.Count);
		} else {
			Assert.Equal(original, city.residents.Select(r => r.tileWorked));
		}
	}

	[Theory]
	[InlineData(false, false, false)]
	[InlineData(false, true, false)]
	[InlineData(true, false, false)]
	[InlineData(true, true, true)]
	public void OnlyAnarchyMayBorrowAScientistAndNeverTheLastOne(bool anarchy, bool second, bool saved) {
		var (game, city, tiles) = MakeCity();
		game.gameDifficulty.NumberOfCitizensBornContent = 4;
		var owner = city.owner;
		owner.isHuman = false;
		owner.government.transitionType = anarchy;
		owner.luxuryRate = owner.scienceRate = 0;
		owner.taxRate = 10;
		var scientist = new CitizenType { Research = 3 };
		game.citizenTypes.Add(scientist);
		if (second) {
			var neighbor = new City(tiles[7], owner, "Neighbor", ID.FromString("city-2"));
			neighbor.location.cityAtTile = neighbor;
			owner.cities.Add(neighbor);
			AddWorker(neighbor).citizenType = scientist;
		}
		tiles[0].overlayTerrainType.baseFoodProduction = 2;
		tiles[2].overlayTerrainType.baseFoodProduction = 1;
		tiles[3].overlayTerrainType.baseFoodProduction = 1;
		AddWorker(city, tiles[0]);
		AddWorker(city, tiles[1]);
		var resident = AddWorker(city);
		resident.citizenType = scientist;
		int science = owner.AggregateFlows().beakers;
		Assert.Equal(second ? 6 : 3, science);
		Assert.Equal(saved, CityTileAssignmentAI.RescueHarvest(city, game));
		Assert.Equal(saved ? science - 3 : science, owner.AggregateFlows().beakers);
		Assert.Equal(saved ? 0 : -2, city.FoodGrowthPerTurn());
		Assert.Same(saved ? laborer : scientist, resident.citizenType);
	}

	[Theory]
	[InlineData(0, 0, false)]
	[InlineData(1, 0, true)]
	[InlineData(0, 2, true)]
	[InlineData(0, 3, false)]
	public void NewFarmCanSupplyTheCommerceForItsOwnLuxurySpending(int commerce, int upkeep, bool saved) {
		var (game, city, tiles) = MakeCity();
		game.gameDifficulty.NumberOfCitizensBornContent = 2;
		var owner = city.owner;
		owner.isHuman = false;
		// With four commerce 20% funds a beaker, but 10% rounds down
		// to zero. The nominally positive rate must not fool the AI.
		int initialLuxury = upkeep > 0 ? 1 : 0;
		int science = upkeep > 0 ? 2 : 0;
		owner.luxuryRate = initialLuxury;
		owner.scienceRate = science;
		owner.taxRate = 10 - initialLuxury - science;
		if (upkeep > 0)
			city.AddBuilding(new Building(new SaveBuilding { name = "Upkeep", maintenanceCost = upkeep }, game));
		game.turn = 2;
		city.lastConquestTurn = 1;
		for (int i = 0; i < 2; ++i) {
			tiles[i].overlayTerrainType.baseFoodProduction = 1;
			tiles[i].overlayTerrainType.baseCommerceProduction = i + 1;
			AddWorker(city, tiles[i]);
		}
		var worker = AddWorker(city);
		worker.citizenType = entertainer;
		tiles[2].overlayTerrainType.baseFoodProduction = 2;
		tiles[2].overlayTerrainType.baseCommerceProduction = commerce;
		Assert.Equal(4, city.UsefulTileCommerce());
		Assert.Equal(saved, CityTileAssignmentAI.RescueHarvest(city, game));
		int luxury = initialLuxury + (saved ? 1 : 0);
		Assert.Equal((10 - luxury - science, luxury, science), (owner.taxRate, owner.luxuryRate, owner.scienceRate));
		if (science > 0) Assert.Equal(1, owner.AggregateFlows().beakers);
		Assert.Same(saved ? worker : null, tiles[2].personWorkingTile);
		Assert.Same(saved ? laborer : entertainer, worker.citizenType);
		Assert.Equal(City.Mood.Happy, city.RecalculateCitizenMoods(game));
	}

	[Theory]
	[InlineData(false, 4, 20, 0)]
	[InlineData(false, 5, 20, 1)]
	[InlineData(true, 9, 20, 0)]
	[InlineData(true, 10, 20, 2)]
	// Losing a scientist costs another three commerce. The entertainer
	// costs no beakers but needs two luxury steps to return to the fields.
	[InlineData(false, 5, 2, 0)]
	[InlineData(false, 5, 3, 1)]
	[InlineData(true, 10, 1, 0)]
	[InlineData(true, 10, 2, 2)]
	// Ordinary spending out of current income allows one step, never two.
	[InlineData(false, 0, 2, 1, 5)]
	[InlineData(true, 0, 1, 0, 5)]
	public void OccupiedCityLimitsHarvestSpendingToSavingsAndCitizenValue(
			bool atWar, int savings, int value, int steps, int surplus = 0) {
		var (game, city, tiles) = MakeCity();
		game.rules.CitizenValueInShields = value;
		game.gameDifficulty.NumberOfCitizensBornContent = 2;
		var owner = city.owner;
		owner.isHuman = false;
		owner.gold = savings;
		owner.luxuryRate = owner.scienceRate = 0;
		owner.taxRate = 10;
		game.turn = 20;
		city.lastConquestTurn = game.turn - 1;
		for (int i = 0; i < 2; ++i) {
			tiles[i].overlayTerrainType.baseFoodProduction = 1;
			tiles[i].overlayTerrainType.baseCommerceProduction = atWar ? 4 - i : 2;
			AddWorker(city, tiles[i]);
		}
		if (atWar) {
			owner.id = ID.FromString("player-1");
			var home = new Player { id = ID.FromString("player-2"), civilization = new Civilization("Other") };
			game.players.Add(home);
			owner.EnsureRelationshipExists(home);
			owner.playerRelationships[home.id].multiTurnDeals.Clear();
			city.residents[0].nationality = home.civilization;
			Assert.Equal(1, Resistance.HomeCountryUnhappiness(city, game));
		}
		var specialist = AddWorker(city);
		var job = atWar ? entertainer : new CitizenType { Research = 3 };
		specialist.citizenType = job;
		tiles[2].overlayTerrainType.baseFoodProduction = 2;
		city.AddBuilding(new Building(new SaveBuilding {
			name = "Upkeep", maintenanceCost = city.UsefulTileCommerce() - surplus
		}, game));
		Assert.Equal(surplus, owner.CalculateGoldPerTurn());
		var mood = city.RecalculateCitizenMoods(game);
		Assert.Equal(steps > 0, CityTileAssignmentAI.RescueHarvest(city, game));
		Assert.Equal((10 - steps, steps, 0), (owner.taxRate, owner.luxuryRate, owner.scienceRate));
		Assert.Equal(surplus - steps, owner.CalculateGoldPerTurn());
		Assert.Equal(savings, owner.gold);
		Assert.Same(steps > 0 ? specialist : null, tiles[2].personWorkingTile);
		Assert.Same(steps > 0 ? laborer : job, specialist.citizenType);
		Assert.Equal(steps > 0 ? 0 : -2, city.FoodGrowthPerTurn());
		Assert.Equal(steps > 0 ? City.Mood.Happy : mood, city.RecalculateCitizenMoods(game));
	}

	[Theory]
	[InlineData(3, 0, 2, 1, 2)]
	[InlineData(2, 0, 2, 10, 2)]
	[InlineData(1, 0, 2, 1, 0)]
	[InlineData(0, 0, 2, 1, 0)]
	[InlineData(3, 2, 2, 1, 0)]
	[InlineData(3, 0, 1, 1, 0)]
	[InlineData(3, 0, 2, 11, 0)]
	public void PoliceForecastRequiresEnoughFoodAndRestoresEveryJob(
			int limit, int stored, int food, int age, int expected) {
		var (game, city, tiles) = MakeCity();
		city.owner.isHuman = false;
		city.owner.government.militaryPoliceLimit = limit;
		city.owner.luxuryRate = 3;
		city.owner.taxRate = 7;
		city.owner.scienceRate = 0;
		tiles[0].overlayTerrainType.baseCommerceProduction = 3;
		game.gameDifficulty.NumberOfCitizensBornContent = 1;
		game.turn = 15;
		city.lastConquestTurn = game.turn - age;
		city.foodStored = stored;
		tiles[0].overlayTerrainType.baseFoodProduction = 1;
		tiles[1].overlayTerrainType.baseFoodProduction = 1;
		tiles[2].overlayTerrainType.baseFoodProduction = food;
		AddWorker(city, tiles[0]);
		AddWorker(city, tiles[1]);
		AddWorker(city).citizenType = entertainer;
		foreach (var r in city.residents) r.hasImportedMood = true;
		var jobs = city.residents.Select(r => (r.tileWorked, r.citizenType, r.mood, r.hasImportedMood)).ToList();
		var fields = tiles.Select(t => t.personWorkingTile).ToList();
		Assert.Equal(expected, CityTileAssignmentAI.PoliceForHarvest(city, game));
		Assert.Equal((3, 7, 0), (city.owner.luxuryRate, city.owner.taxRate, city.owner.scienceRate));
		Assert.Equal(jobs, city.residents.Select(r => (r.tileWorked, r.citizenType, r.mood, r.hasImportedMood)));
		Assert.Equal(fields, tiles.Select(t => t.personWorkingTile));
	}

	[Theory]
	[InlineData(0, 0)]
	[InlineData(1, 1)]
	[InlineData(2, 2)]
	[InlineData(3, 4)]
	[InlineData(4, 6)]
	[InlineData(5, 9)]
	[InlineData(6, 12)]
	[InlineData(7, 16)]
	[InlineData(8, 20)]
	public void MarketplaceCountsDistinctLuxuryTypes(int types, int faces) {
		Assert.Equal(types, City.LuxuryFaces(types, false));
		Assert.Equal(faces, City.LuxuryFaces(types, true));
	}

	[Theory]
	[InlineData(1, 1, true)]
	[InlineData(10, 1, true)]
	[InlineData(11, 1, false)]
	[InlineData(1, 0, false)]
	[InlineData(1, 2, false)]
	public void TempleForecastRequiresARealGainAndRestoresTheCity(int age, int content, bool helps) {
		var (game, city, tiles) = MakeCity();
		game.turn = 12;
		city.lastConquestTurn = game.turn - age;
		city.owner.isHuman = false;
		city.owner.luxuryRate = 0;
		game.gameDifficulty.NumberOfCitizensBornContent = content;
		tiles[0].overlayTerrainType.baseFoodProduction = tiles[1].overlayTerrainType.baseFoodProduction = 1;
		var farmer = AddWorker(city, tiles[0]);
		var artist = AddWorker(city);
		artist.citizenType = entertainer;
		farmer.hasImportedMood = true;
		var face = farmer.mood;
		var temple = new Building(new SaveBuilding { name = "Temple", contentFacesInCity = 1 }, game);
		Assert.Equal(helps, CityTileAssignmentAI.RestoresHarvest(city, game, temple));
		Assert.True(farmer.hasImportedMood);
		Assert.Equal(face, farmer.mood);
		Assert.Same(farmer, tiles[0].personWorkingTile);
		Assert.Null(tiles[1].personWorkingTile);
		Assert.Same(entertainer, artist.citizenType);
		Assert.Empty(city.constructed_buildings);
		if (!helps) return;
		Assert.False(CityTileAssignmentAI.RescueHarvest(city, game));
		city.AddBuilding(temple);
		Assert.True(CityTileAssignmentAI.RescueHarvest(city, game));
		Assert.Equal(0, city.FoodGrowthPerTurn());
		Assert.Equal(City.Mood.Happy, city.RecalculateCitizenMoods(game));
	}

	[Theory]
	[InlineData(1, 0, true)]
	[InlineData(0, 0, false)]
	[InlineData(100, 0, false)]
	[InlineData(1, 500, false)]
	[InlineData(1, 0, false, true)]
	public void RushTempleOnlyWithTimeAndSpareGold(int food, int reserve, bool buy, bool forced = false) {
		var (game, city, tiles) = MakeCity();
		game.turn = 20;
		city.lastConquestTurn = 18;
		var owner = city.owner;
		owner.isHuman = false;
		owner.luxuryRate = 0;
		owner.gold = 500;
		owner.government.hurryingType = forced ? Government.HurryProductionType.ForcedLabor : Government.HurryProductionType.PaidLabor;
		game.rules.ShieldValueInGold = 4;
		game.gameDifficulty.AiCostFactor = game.gameDifficulty.HumanCostFactor;
		game.gameDifficulty.NumberOfCitizensBornContent = 1;
		tiles[0].overlayTerrainType.baseFoodProduction = tiles[1].overlayTerrainType.baseFoodProduction = 1;
		tiles[0].overlayTerrainType.baseShieldProduction = 1;
		AddWorker(city, tiles[0]);
		AddWorker(city).citizenType = entertainer;
		city.foodStored = food;
		var temple = new Building(new SaveBuilding { name = "Temple", shieldCost = 40, contentFacesInCity = 1 }, game);
		city.SetItemBeingProduced(temple);
		city.SetStoredShields(5);
		int price = forced ? 0 : city.GetHurryProductionDetails().goldCost;
		if (!forced) Assert.Equal(140, price);
		Assert.Equal(buy, DomesticAI.ExpediteOrderBuilding(city, game, reserve));
		Assert.Equal(buy ? 500 - price : 500, owner.gold);
		Assert.Equal(buy ? owner.ShieldCost(temple) : 5, city.shieldsStored);
		Assert.Equal(2, city.residents.Count);
	}

	// Returning the entertainer adds a third laborer while one farmer's
	// homeland is at war. It takes two happy faces to keep the town calm.
	[Theory]
	[InlineData(6, 2, 20, 3)]
	[InlineData(4, 2, 20, 4)]
	[InlineData(3, 2, 20, 5)]
	[InlineData(2, 2, 20, 0)] // Even 50% buys only one face.
	[InlineData(6, 1, 20, 0)] // The treasury could cover the deficit, current income cannot.
	[InlineData(6, 2, 1, 0)] // Two coins exceed the resident's value.
	[InlineData(6, 1, 20, 0, 5)] // Cutting science would balance the budget.
	[InlineData(6, 2, 20, 3, 5)]
	public void OccupationReliefUsesTheLowestAffordableRateAfterRounding(
			int commerce, int income, int value, int rate, int science = 0) {
		var (game, city, tiles) = MakeCity();
		game.rules.CitizenValueInShields = value;
		game.gameDifficulty.NumberOfCitizensBornContent = 2;
		game.turn = 20;
		city.lastConquestTurn = game.turn - 1;
		var owner = city.owner;
		owner.isHuman = false;
		owner.gold = 100;
		owner.taxRate = 10 - science;
		owner.scienceRate = science;
		owner.luxuryRate = 0;
		owner.id = ID.FromString("player-1");
		var home = new Player { id = ID.FromString("player-2"), civilization = new Civilization("Other") };
		game.players.Add(home);
		owner.EnsureRelationshipExists(home);
		owner.playerRelationships[home.id].multiTurnDeals.Clear();
		tiles[0].overlayTerrainType.baseCommerceProduction = commerce - 1;
		tiles[0].overlayTerrainType.baseFoodProduction = tiles[1].overlayTerrainType.baseFoodProduction = 1;
		tiles[2].overlayTerrainType.baseFoodProduction = 2;
		var foreign = AddWorker(city, tiles[0]);
		foreign.nationality = home.civilization;
		var local = AddWorker(city, tiles[1]);
		var artist = AddWorker(city);
		artist.citizenType = entertainer;
		var beakers = owner.AggregateFlows().beakers;
		city.AddBuilding(new Building(new SaveBuilding { name = "Upkeep", maintenanceCost = commerce - beakers - income }, game));
		Assert.Equal(income, owner.CalculateGoldPerTurn());
		Assert.Equal(-2, city.FoodGrowthPerTurn());

		Assert.Equal(rate > 0, CityTileAssignmentAI.RescueHarvest(city, game));
		Assert.Equal((10 - rate - science, rate, science), (owner.taxRate, owner.luxuryRate, owner.scienceRate));
		Assert.Equal(beakers, owner.AggregateFlows().beakers);
		Assert.Equal(rate > 0 ? income - 2 : income, owner.CalculateGoldPerTurn());
		Assert.Equal(City.Mood.Happy, city.RecalculateCitizenMoods(game));
		if (rate == 0) {
			Assert.Same(foreign, tiles[0].personWorkingTile);
			Assert.Same(local, tiles[1].personWorkingTile);
			Assert.Null(tiles[2].personWorkingTile);
			Assert.Same(entertainer, artist.citizenType);
			return;
		}
		Assert.Equal(0, city.FoodGrowthPerTurn());
		Assert.All(city.residents, r => Assert.Same(r, r.tileWorked.personWorkingTile));
		city.HandleCityGrowth(game);
		Assert.Equal(3, city.residents.Count);
	}

	[Theory]
	[InlineData(1, 0, 2, 0, true, 0)]
	[InlineData(10, 0, 2, 0, true, 0)]
	[InlineData(11, 0, 2, 0, false, 0)]
	[InlineData(1, 5, 2, 0, false, 0)]
	[InlineData(1, 0, 1, 0, false, 0)]
	[InlineData(1, 0, 2, 3, true, 3)]
	[InlineData(1, 3, 2, 3, true, 2)]
	[InlineData(1, 4, 2, 2, false, 2)]
	[InlineData(1, 4, 2, 1, false, 1)]
	public void ReturningResidentsPreferTaxesAndKeepResearchActive(
			int age, int upkeep, int food, int science, bool saved, int finalScience) {
		var (game, city, tiles) = MakeCity();
		game.gameDifficulty.NumberOfCitizensBornContent = 2;
		var owner = city.owner;
		owner.isHuman = false;
		owner.luxuryRate = 0;
		owner.scienceRate = science;
		owner.taxRate = 10 - science;
		game.turn = 20;
		city.lastConquestTurn = game.turn - age;
		for (int i = 0; i < 2; i++) {
			tiles[i].overlayTerrainType.baseFoodProduction = 1;
			tiles[i].overlayTerrainType.baseCommerceProduction = 2;
			AddWorker(city, tiles[i]);
		}
		var worker = AddWorker(city);
		worker.citizenType = entertainer;
		tiles[2].overlayTerrainType.baseFoodProduction = food;
		city.AddBuilding(new Building(new SaveBuilding { name = "Maintenance", maintenanceCost = upkeep }, game));
		Assert.Equal(-2, city.FoodGrowthPerTurn());
		Assert.Equal(saved, CityTileAssignmentAI.RescueHarvest(city, game));
		int luxury = saved ? 1 : 0;
		Assert.Equal((10 - luxury - finalScience, luxury, finalScience), (owner.taxRate, owner.luxuryRate, owner.scienceRate));
		if (science > 0) Assert.True(owner.AggregateFlows().beakers > 0);
		Assert.Same(saved ? worker : null, tiles[2].personWorkingTile);
		Assert.Same(saved ? laborer : entertainer, worker.citizenType);
		Assert.Equal(saved ? 0 : -2, city.FoodGrowthPerTurn());
		Assert.Equal(City.Mood.Happy, city.RecalculateCitizenMoods(game));
	}

	[Fact]
	public void PopulationLimitedOrderFavorsGrowthOnlyForAI() {
		var (game, city, tiles) = MakeCity();
		game.gameDifficulty.NumberOfCitizensBornContent = 5;
		city.owner.isHuman = false;
		tiles[0].overlayTerrainType.baseFoodProduction = 3;
		tiles[1].overlayTerrainType.baseFoodProduction = 2;
		tiles[1].overlayTerrainType.baseShieldProduction = 1;
		AddWorker(city, tiles[1]);
		city.SetItemBeingProduced(new UnitPrototype { populationCost = 1 });
		Assert.Equal(CityRole.Growth, DomesticAI.RoleFor(city));
		city.ReassignCitizens(game, true);
		Assert.NotNull(tiles[0].personWorkingTile);
		city.owner.isHuman = true;
		Assert.Equal(CityRole.Balanced, DomesticAI.RoleFor(city));
	}

	[Theory]
	[InlineData(2, 0, false, true)]
	[InlineData(0, 0, false, false)]
	[InlineData(2, 1, false, false)]
	[InlineData(2, 0, true, false)]
	public void EmergencyHarvestPreservesOrderAndManualHumanJobs(int content, int stores, bool human, bool saved) {
		var (game, city, tiles) = MakeCity();
		game.gameDifficulty.NumberOfCitizensBornContent = content;
		city.owner.isHuman = human;
		city.foodStored = stores;
		tiles[0].overlayTerrainType.baseFoodProduction = 1;
		tiles[1].overlayTerrainType.baseFoodProduction = 1;
		AddWorker(city, tiles[0]);
		var resident = AddWorker(city);
		resident.citizenType = entertainer;
		Assert.Equal(-1, city.FoodGrowthPerTurn());
		Assert.Equal(saved, CityTileAssignmentAI.RescueHarvest(city, game));
		Assert.Same(saved ? laborer : entertainer, resident.citizenType);
		Assert.Same(saved ? resident : null, tiles[1].personWorkingTile);
		Assert.Same(saved ? tiles[1] : Tile.NONE, resident.tileWorked);
		city.HandleCityGrowth(game);
		Assert.Equal(saved || stores > 0 ? 2 : 1, city.residents.Count);
	}

	[Theory]
	[InlineData(2, 2, false, true)]
	[InlineData(1, 2, false, false)]
	[InlineData(2, 1, false, false)]
	[InlineData(2, 2, true, false)]
	public void EmergencyHarvestReassignsOnlyEnoughSpecialistsForACompleteRescue(int fields, int content, bool resisting, bool saved) {
		var (game, city, tiles) = MakeCity();
		game.gameDifficulty.NumberOfCitizensBornContent = content;
		city.owner.isHuman = false;
		foreach (var tile in tiles.Take(fields))
			tile.overlayTerrainType.baseFoodProduction = 1;
		var scientist = new CitizenType { Research = 3 };
		var first = AddWorker(city);
		first.citizenType = scientist;
		var second = AddWorker(city);
		second.citizenType = entertainer;
		second.isResisting = resisting;
		if (resisting)
			AddWorker(city, tiles[2]);
		Assert.Equal(-2, city.FoodGrowthPerTurn());
		Assert.Equal(saved, CityTileAssignmentAI.RescueHarvest(city, game));
		Assert.Same(saved ? laborer : scientist, first.citizenType);
		Assert.Same(saved ? laborer : entertainer, second.citizenType);
		Assert.Equal(saved ? 0 : -2, city.FoodGrowthPerTurn());
		Assert.Equal(saved ? 2 : 0, tiles.Take(2).Count(t => t.personWorkingTile != null));
		foreach (var resident in new[] { first, second }) {
			if (saved) Assert.Same(resident, resident.tileWorked.personWorkingTile);
			else Assert.Same(Tile.NONE, resident.tileWorked);
		}
	}

	[Theory]
	[InlineData(1, false, false, true)]
	[InlineData(10, false, false, true)]
	[InlineData(11, false, false, false)]
	[InlineData(1, true, false, false)]
	[InlineData(1, false, true, false)]
	public void ReturningResidentsCanTriggerPairedHarvestRelief(int age, bool research, bool upkeep, bool saved) {
		var (game, city, tiles) = MakeCity();
		game.gameDifficulty.NumberOfCitizensBornContent = 2;
		city.owner.isHuman = false;
		city.owner.scienceRate = city.owner.gold = 0;
		city.owner.taxRate = 10;
		game.turn = 25;
		city.lastConquestTurn = game.turn - age;
		if (research) {
			var tech = new Tech { id = ID.FromString("tech-1"), Cost = 10 };
			game.techs.Add(tech);
			city.owner.SetCurrentlyResearchedTech(tech.id);
		}
		if (upkeep)
			city.AddBuilding(new Building(new SaveBuilding { name = "Upkeep", maintenanceCost = 4 }, game));
		tiles[0].overlayTerrainType.baseFoodProduction = 4;
		tiles[1].overlayTerrainType.baseFoodProduction = 1;
		tiles[2].overlayTerrainType.baseFoodProduction = 1;
		AddWorker(city, tiles[0]);
		var specialist = upkeep ? new CitizenType { Taxes = 5 } : new CitizenType { Research = 3 };
		AddWorker(city).citizenType = specialist;
		AddWorker(city).citizenType = specialist;
		var returning = AddWorker(city);
		Resistance.StartResisting(returning);
		var guard = MakeLandUnit();
		guard.owner = city.owner;
		guard.unitType.attack = 1;
		city.location.unitsOnTile.Add(guard);
		Assert.Equal(0, city.FoodGrowthPerTurn());
		Resistance.QuellResisters(city, game);
		Assert.False(returning.isResisting);
		Assert.Equal(-1, city.FoodGrowthPerTurn());

		Assert.Equal(saved, CityTileAssignmentAI.RescueHarvest(city, game));
		Assert.Equal(saved ? 0 : -1, city.FoodGrowthPerTurn());
		Assert.Equal(saved ? 1 : 0, city.residents.Count(r => r.citizenType == entertainer));
		Assert.Equal(saved ? 0 : 2, city.residents.Count(r => r.citizenType == specialist));
		Assert.Equal(saved ? 3 : 2, tiles.Count(t => t.personWorkingTile != null));
		Assert.NotEqual(City.Mood.Unhappy, city.RecalculateCitizenMoods(game));
		city.HandleCityGrowth(game);
		Assert.Equal(saved ? 4 : 3, city.residents.Count);
	}

	[Theory]
	[InlineData(false, false, true)]
	[InlineData(true, false, false)]
	[InlineData(false, true, false)]
	public void TwoForeignSpecialistsCanReplaceALocalEntertainerOnTheFarm(bool researching, bool upkeep, bool saved) {
		var (game, city, tiles) = MakeCity();
		var owner = city.owner;
		owner.isHuman = false;
		owner.luxuryRate = owner.scienceRate = 0;
		owner.gold = 0;
		owner.taxRate = 10;
		game.turn = 10;
		city.lastConquestTurn = 8;
		if (researching) {
			var tech = new Tech { id = ID.FromString("tech-1"), Cost = 10 };
			game.techs.Add(tech);
			owner.SetCurrentlyResearchedTech(tech.id);
		}
		if (upkeep)
			city.AddBuilding(new Building(new SaveBuilding { name = "Upkeep", maintenanceCost = 4 }, game));
		game.gameDifficulty.NumberOfCitizensBornContent = 1;
		owner.id = ID.FromString("player-1");
		var home = new Player { id = ID.FromString("player-2"), civilization = new Civilization("Other") };
		game.players.Add(home);
		owner.EnsureRelationshipExists(home);
		owner.playerRelationships[home.id].multiTurnDeals.Clear();
		entertainer.Luxuries = 1;
		for (int i = 0; i < 2; ++i) {
			tiles[i].overlayTerrainType.baseFoodProduction = 2;
			AddWorker(city, tiles[i]);
		}
		var local = AddWorker(city);
		local.citizenType = entertainer;
		var specialist = upkeep ? new CitizenType { Taxes = 3 } : new CitizenType { Research = 3 };
		foreach (var visitor in new[] { AddWorker(city), AddWorker(city) }) {
			visitor.citizenType = specialist;
			visitor.nationality = home.civilization;
		}
		tiles[2].overlayTerrainType.baseFoodProduction = 4;
		Assert.Equal(-4, city.FoodGrowthPerTurn());
		Assert.Equal(saved, CityTileAssignmentAI.RescueHarvest(city, game));
		Assert.Same(saved ? local : null, tiles[2].personWorkingTile);
		Assert.Same(saved ? laborer : entertainer, local.citizenType);
		Assert.Equal(saved ? 2 : 1, city.residents.Count(r => r.citizenType == entertainer));
		Assert.Equal(saved ? 0 : 2, city.residents.Count(r => r.citizenType == specialist));
		Assert.Equal(saved ? 0 : -4, city.FoodGrowthPerTurn());
		Assert.Equal((10, 0, 0), (owner.taxRate, owner.luxuryRate, owner.scienceRate));
		Assert.NotEqual(City.Mood.Unhappy, city.RecalculateCitizenMoods(game));
	}

	[Theory]
	[InlineData(false, false, true)]
	[InlineData(true, false, false)]
	[InlineData(false, true, false)]
	public void AFormerOccupantCanKeepTheSpecialistJobWhileALocalFarms(bool debt, bool resisting, bool saved) {
		var (game, city, tiles) = MakeCity();
		var owner = city.owner;
		owner.isHuman = false;
		owner.luxuryRate = owner.scienceRate = owner.gold = 0;
		owner.taxRate = 10;
		game.turn = 30;
		city.lastConquestTurn = 10;
		game.gameDifficulty.NumberOfCitizensBornContent = 2;
		owner.id = ID.FromString("player-1");
		var home = new Player { id = ID.FromString("player-2"), civilization = new Civilization("Other") };
		game.players.Add(home);
		owner.EnsureRelationshipExists(home);
		owner.playerRelationships[home.id].multiTurnDeals.Clear();
		entertainer.Luxuries = 1;
		foreach (var tile in tiles.Take(3)) tile.overlayTerrainType.baseFoodProduction = 2;
		var foreign = AddWorker(city, tiles[0]);
		foreign.nationality = home.civilization;
		AddWorker(city, tiles[1]);
		var artist = AddWorker(city);
		artist.citizenType = entertainer;
		var collector = AddWorker(city);
		var taxes = new CitizenType { Taxes = 3 };
		collector.citizenType = taxes;
		if (resisting) {
			Resistance.StartResisting(collector);
			AddWorker(city).citizenType = entertainer;
			game.gameDifficulty.NumberOfCitizensBornContent = 1;
		}
		if (debt)
			city.AddBuilding(new Building(new SaveBuilding { name = "Upkeep", maintenanceCost = 3 }, game));
		Assert.Equal(1, Resistance.HomeCountryUnhappiness(city, game));
		Assert.Equal(-2, city.FoodGrowthPerTurn());
		Assert.Equal(saved, CityTileAssignmentAI.RescueHarvest(city, game));
		Assert.Equal(saved ? 0 : -2, city.FoodGrowthPerTurn());
		Assert.Same(saved ? artist : foreign, tiles[0].personWorkingTile);
		Assert.Same(saved ? collector : null, tiles[2].personWorkingTile);
		Assert.Equal(resisting, collector.isResisting);
		Assert.Same(home.civilization, foreign.nationality);
		Assert.Same(saved ? entertainer : laborer, foreign.citizenType);
		Assert.Equal(saved ? 0 : 1, Resistance.HomeCountryUnhappiness(city, game));
	}

	[Fact]
	public void EmergencyHarvestPreservesLastSourceOfActiveResearch() {
		var (game, city, tiles) = MakeCity();
		game.gameDifficulty.NumberOfCitizensBornContent = 2;
		city.owner.isHuman = false;
		city.owner.scienceRate = 0;
		city.owner.taxRate = 10;
		var tech = new Tech { id = ID.FromString("tech-1"), Cost = 10 };
		game.techs.Add(tech);
		city.owner.SetCurrentlyResearchedTech(tech.id);
		var scientist = new CitizenType { Research = 3 };
		AddWorker(city).citizenType = scientist;
		AddWorker(city, tiles[0]);
		tiles[0].overlayTerrainType.baseFoodProduction = 1;
		tiles[1].overlayTerrainType.baseFoodProduction = 1;
		Assert.False(CityTileAssignmentAI.RescueHarvest(city, game));
		Assert.Equal(3, city.owner.AggregateFlows().beakers);
		Assert.Null(tiles[1].personWorkingTile);
	}

	[Theory]
	[InlineData(0, false)]
	[InlineData(10, true)]
	public void EmergencyHarvestKeepsTaxesNeededToPayUpkeep(int treasury, bool saved) {
		var (game, city, tiles) = MakeCity();
		game.gameDifficulty.NumberOfCitizensBornContent = 2;
		city.owner.isHuman = false;
		city.owner.gold = treasury;
		var taxman = new CitizenType { Taxes = 5 };
		AddWorker(city).citizenType = taxman;
		AddWorker(city, tiles[0]);
		tiles[0].overlayTerrainType.baseFoodProduction = 1;
		tiles[1].overlayTerrainType.baseFoodProduction = 1;
		city.AddBuilding(new Building(new SaveBuilding { name = "Upkeep", maintenanceCost = 4 }, game));
		Assert.Equal(saved, CityTileAssignmentAI.RescueHarvest(city, game));
		Assert.True(city.owner.gold + city.owner.CalculateGoldPerTurn() >= 0);
		Assert.Same(saved ? laborer : taxman, city.residents.First(r => r.tileWorked != tiles[0]).citizenType);
	}

	[Theory]
	[InlineData(0, 1, 0, true)]
	[InlineData(2, 1, 0, true)]
	[InlineData(2, 2, 0, false)]
	[InlineData(2, 1, 10, false)]
	[InlineData(0, 1, 0, true, 2)]
	[InlineData(0, 1, 0, false, 1)]
	public void SpareSpecialistCanKeepResearchGoingAtZeroScience(int taxes, int upkeep, int reserve, bool switchJobs, int stores = -1) {
		var (game, city, _) = MakeCity();
		game.gameDifficulty.NumberOfCitizensBornContent = 2;
		var player = city.owner;
		player.isHuman = false;
		player.gold = player.luxuryRate = player.government.scienceRateCap = 0;
		game.gameDifficulty.AiCostFactor = 10;
		game.map.techRate = 160;
		var tech = new Tech { id = ID.FromString("tech-1"), Cost = 10 };
		game.techs.Add(tech);
		player.SetCurrentlyResearchedTech(tech.id);
		var scientist = new CitizenType { Research = 3 };
		game.citizenTypes.Add(scientist);
		var resident = AddWorker(city);
		var job = taxes == 0 ? entertainer : new CitizenType { Taxes = taxes };
		if (taxes > 0) game.citizenTypes.Add(job);
		resident.citizenType = job;
		if (stores >= 0) {
			city.foodStored = stores;
			AddWorker(city).citizenType = entertainer;
			Assert.Equal(-2, city.FoodGrowthPerTurn());
		}
		city.AddBuilding(new Building(new SaveBuilding { name = "Upkeep", maintenanceCost = upkeep }, game));
		DomesticAI.SetResearchBudget(player, game, reserve);
		Assert.Same(switchJobs ? scientist : job, resident.citizenType);
		Assert.Equal(switchJobs ? 3 : 0, player.AggregateFlows().beakers);
		Assert.True(player.CalculateGoldPerTurn() >= 0);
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

	[Theory]
	[InlineData(1, 2, 0, true)]
	[InlineData(10, 2, 0, true)]
	[InlineData(11, 2, 0, false)]
	[InlineData(1, 1, 0, false)]
	[InlineData(1, 2, 5, false)]
	// Giving up a rich tile costs four commerce including the luxury step.
	[InlineData(1, 2, 0, false, 2)]
	[InlineData(1, 2, 0, true, 3)]
	public void OccupiedTownCanFundAndReassignSeveralFarmersTogether(int age, int trade, int upkeep, bool saved,
			int value = 0) {
		var (game, city, tiles) = MakeCity();
		game.rules.CitizenValueInShields = value;
		game.gameDifficulty.NumberOfCitizensBornContent = 2;
		var owner = city.owner;
		owner.isHuman = false;
		owner.luxuryRate = owner.scienceRate = owner.gold = 0;
		owner.taxRate = 10;
		game.turn = 20;
		city.lastConquestTurn = game.turn - age;
		city.AddBuilding(new Building(new SaveBuilding { name = "Maintenance", maintenanceCost = upkeep }, game));
		tiles[0].overlayTerrainType.baseFoodProduction = 1;
		tiles[0].overlayTerrainType.baseCommerceProduction = 2;
		tiles[1].overlayTerrainType.baseCommerceProduction = value > 0 ? 5 : 0;
		tiles[2].overlayTerrainType.baseFoodProduction = 1;
		tiles[2].overlayTerrainType.baseCommerceProduction = trade;
		tiles[3].overlayTerrainType.baseFoodProduction = 2;
		var first = AddWorker(city, tiles[0]);
		var second = AddWorker(city, tiles[1]);
		var artist = AddWorker(city);
		artist.citizenType = entertainer;
		Assert.Equal(-3, city.FoodGrowthPerTurn());
		Assert.Equal(saved, CityTileAssignmentAI.RescueHarvest(city, game));
		Assert.Equal(saved ? (9, 1, 0) : (10, 0, 0), (owner.taxRate, owner.luxuryRate, owner.scienceRate));
		if (!saved) {
			Assert.Same(first, tiles[0].personWorkingTile);
			Assert.Same(second, tiles[1].personWorkingTile);
			Assert.Same(Tile.NONE, artist.tileWorked);
			Assert.Same(entertainer, artist.citizenType);
			Assert.Null(tiles[2].personWorkingTile);
			Assert.Null(tiles[3].personWorkingTile);
			return;
		}
		Assert.Equal(0, city.FoodGrowthPerTurn());
		Assert.Null(tiles[1].personWorkingTile);
		Assert.All(city.residents, r => Assert.Same(r, r.tileWorked.personWorkingTile));
		Assert.Equal(City.Mood.Happy, city.RecalculateCitizenMoods(game));
		city.HandleCityGrowth(game);
		Assert.Equal(3, city.residents.Count);
	}

	private static void OccupyField(City city, Tile field, bool visible) {
		field.unitsOnTile.Add(new MapUnit { owner = new Player { civilization = new Civilization { isBarbarian = true } },
			unitType = new UnitPrototype(), location = field });
		if (visible) city.owner.tileKnowledge.activeTiles.Add(field);
	}

	[Theory]
	[InlineData(10, 1, 0, true)]
	[InlineData(10, 2, 1, true)]
	[InlineData(10, 3, 0, false)]
	[InlineData(10, 1, 5, false)]
	[InlineData(9, 1, 0, false)]
	[InlineData(1, 1, 0, true, true)]
	[InlineData(1, 1, 5, false, true)]
	[InlineData(1, 3, 0, false, true)]
	[InlineData(1, 1, 0, true, false, true)]
	[InlineData(1, 1, 5, false, false, true)]
	[InlineData(1, 1, 1, true, false, true)]
	[InlineData(1, 2, 1, false, false, true)]
	[InlineData(1, 1, 1, true, false, false, 10)]
	[InlineData(1, 1, 1, false, false, false, 11)]
	[InlineData(1, 1, 5, false, false, false, 1)]
	public void PreventiveFoodReliefForProvincesAndMetropolises(int rank, int stored, int shields, bool swap,
			bool metropolis = false, bool besieged = false, int? occupationAge = null) {
		var (game, city, tiles) = MakeCity();
		game.gameDifficulty.NumberOfCitizensBornContent = 5;
		var player = city.owner;
		player.isHuman = false;
		if (metropolis)
			player.rules.MaximumLevel1CitySize = player.rules.MaximumLevel2CitySize = 1;
		city.rankIndex = rank;
		city.foodStored = stored;
		var neighbor = new City(tiles[1], player, "Neighbor", ID.FromString("city-2"));
		neighbor.location.cityAtTile = neighbor;
		player.cities.Add(neighbor);
		var shared = city.GetWorkableTiles().Intersect(neighbor.GetWorkableTiles()).ToList();
		shared[0].overlayTerrainType.baseFoodProduction = 2;
		shared[1].overlayTerrainType.baseFoodProduction = 1;
		shared[2].overlayTerrainType.baseFoodProduction = 1;
		// Moving a productive field to the province can turn useful shields into waste.
		city.waste = 0.8f;
		shared[0].overlayTerrainType.baseShieldProduction = shields;
		shared[2].overlayTerrainType.baseShieldProduction = shields;
		var donor = AddWorker(neighbor, shared[0]);
		AddWorker(neighbor, shared[2]);
		var farmer = AddWorker(city, shared[1]);
		AddWorker(city, city.GetWorkableTiles().Except(shared).First());
		if (besieged) OccupyField(city, city.GetWorkableTiles().Except(shared).Last(), true);
		if (occupationAge != null) city.lastConquestTurn = game.turn - occupationAge;
		Assert.Equal(1, neighbor.FoodGrowthPerTurn());
		Assert.Equal(-1, city.FoodGrowthPerTurn());
		CityTileAssignmentAI.ShareFoodTiles(player, game);
		Assert.Equal(swap ? 0 : -1, city.FoodGrowthPerTurn());
		Assert.Equal(swap ? 0 : 1, neighbor.FoodGrowthPerTurn());
		Assert.Same(swap ? farmer : donor, shared[0].personWorkingTile);
		Assert.Equal(stored, city.foodStored);
	}

	[Theory]
	[InlineData(0, false, false)]
	[InlineData(5, false, false)]
	[InlineData(6, true, false)]
	[InlineData(5, false, true)]
	[InlineData(6, true, true)]
	public void BorrowForOneHarvestOnlyWithAdequateNeighbourReserves(int stored, bool saved, bool settlement) {
		var (game, city, tiles) = MakeCity();
		game.gameDifficulty.NumberOfCitizensBornContent = 5;
		var player = city.owner;
		player.isHuman = false;
		var neighbor = new City(tiles[1], player, "Neighbor", ID.FromString("city-2"));
		neighbor.location.cityAtTile = neighbor;
		player.cities.Add(neighbor);
		var common = city.GetWorkableTiles().Intersect(neighbor.GetWorkableTiles()).ToList();
		common[0].overlayTerrainType.baseFoodProduction = 2;
		AddWorker(neighbor, common[0]);
		AddWorker(neighbor, common[1]);
		AddWorker(city, common[2]);
		AddWorker(city, city.GetWorkableTiles().Except(common).First());
		neighbor.foodStored = stored;
		if (settlement)
			Assert.Equal(saved, CityTileAssignmentAI.RescueHarvest(city, game));
		else
			CityTileAssignmentAI.ShareFoodTiles(player, game);
		Assert.Equal(saved ? 0 : -2, city.FoodGrowthPerTurn());
		Assert.Equal(saved ? -2 : 0, neighbor.FoodGrowthPerTurn());
		Assert.Equal(stored, neighbor.foodStored);
		Assert.True(neighbor.foodStored + neighbor.FoodGrowthPerTurn() >= 0);
	}

	[Theory]
	[InlineData(1, 2, 1, 0, true)]
	[InlineData(11, 2, 1, 0, false)]
	[InlineData(1, 1, 1, 0, false)]
	[InlineData(1, 2, 2, 0, false)]
	[InlineData(1, 2, 1, 5, false)]
	[InlineData(11, 2, 1, 0, true, true)]
	[InlineData(11, 2, 1, 0, false, false)]
	[InlineData(11, 2, 2, 0, false, true)]
	[InlineData(1, 2, 2, 0, true, null, 3)]
	[InlineData(1, 2, 2, 0, false, null, 2)]
	[InlineData(1, 1, 2, 0, false, null, 3)]
	[InlineData(1, 2, 2, 0, false, null, 3, true)]
	public void CapturedOrBesiegedTownNeedsBothASpareFieldAndAFreeSpecialist(int age, int content,
			int donorSize, int trade, bool saved, bool? enemyVisible = null, int stores = 0, bool recovering = false) {
		var (game, city, tiles) = MakeCity();
		game.gameDifficulty.NumberOfCitizensBornContent = content;
		var player = city.owner;
		player.isHuman = false;
		game.turn = 15;
		city.lastConquestTurn = game.turn - age;
		var neighbor = new City(tiles[1], player, "Neighbor", ID.FromString("city-2"));
		neighbor.location.cityAtTile = neighbor;
		player.cities.Add(neighbor);
		var common = city.GetWorkableTiles().Intersect(neighbor.GetWorkableTiles()).ToList();
		if (enemyVisible is bool visible)
			OccupyField(city, city.GetWorkableTiles().Except(common).Last(), visible);
		var field = common[0];
		field.overlayTerrainType.baseFoodProduction = 1;
		field.overlayTerrainType.baseCommerceProduction = trade;
		var donor = AddWorker(neighbor, field);
		neighbor.foodStored = stores;
		if (recovering) neighbor.lastConquestTurn = game.turn - 1;
		if (stores > 0) common[1].overlayTerrainType.baseFoodProduction = 1;
		if (donorSize == 2) AddWorker(neighbor, common[1]);
		common[2].overlayTerrainType.baseFoodProduction = 1;
		AddWorker(city, common[2]);
		var resident = AddWorker(city);
		resident.citizenType = entertainer;
		Assert.Equal(-1, city.FoodGrowthPerTurn());
		int before = neighbor.FoodGrowthPerTurn();
		Assert.Equal(saved, CityTileAssignmentAI.RescueHarvest(city, game));
		Assert.Same(saved ? resident : donor, field.personWorkingTile);
		Assert.Same(saved ? field : Tile.NONE, resident.tileWorked);
		Assert.Same(saved ? laborer : entertainer, resident.citizenType);
		Assert.Same(donor, donor.tileWorked.personWorkingTile);
		Assert.Equal(saved ? before - 1 : before, neighbor.FoodGrowthPerTurn());
		Assert.Equal(stores, neighbor.foodStored);
		Assert.Equal(saved ? 0 : -1, city.FoodGrowthPerTurn());
		Assert.Equal(donorSize + (saved ? 2 : 1), tiles.Count(t => t.personWorkingTile != null));
	}

	[Theory]
	[InlineData(6, true)]
	[InlineData(5, false)]
	[InlineData(6, false, true)]
	[InlineData(6, false, false, true)]
	[InlineData(6, false, false, false, true)]
	public void CapturedTownCombinesTwoFieldsWhileNeighborUsesStores(int stores, bool saved,
			bool recovering = false, bool finishing = false, bool besieged = false) {
		var (game, city, tiles) = MakeCity();
		var player = city.owner;
		player.isHuman = false;
		game.gameDifficulty.NumberOfCitizensBornContent = 4;
		game.turn = 20;
		city.lastConquestTurn = game.turn - 1;
		var neighbor = new City(tiles[1], player, "Neighbor", ID.FromString("city-2"));
		neighbor.location.cityAtTile = neighbor;
		player.cities.Add(neighbor);
		var common = city.GetWorkableTiles().Intersect(neighbor.GetWorkableTiles()).ToList();
		var local = city.GetWorkableTiles().Except(common).ToList();
		common[0].overlayTerrainType.baseFoodProduction = 1;
		local[0].overlayTerrainType.baseFoodProduction = 1;
		var farmer = AddWorker(neighbor, common[0]);
		AddWorker(neighbor, common[1]);
		neighbor.foodStored = stores;
		if (recovering) neighbor.lastConquestTurn = game.turn - 1;
		if (besieged) OccupyField(neighbor, common.Last(), true);
		if (finishing) {
			game.gameDifficulty.AiCostFactor = game.gameDifficulty.HumanCostFactor;
			common[0].overlayTerrainType.baseShieldProduction = 3;
			neighbor.SetItemBeingProduced(new UnitPrototype { shieldCost = 3 });
			Assert.Equal(1, neighbor.TurnsUntilProductionFinished());
		}
		foreach (var tile in local.Skip(1).Take(2)) AddWorker(city, tile);
		Assert.Equal(-2, city.FoodGrowthPerTurn());
		Assert.Equal(-1, neighbor.FoodGrowthPerTurn());
		Assert.Equal(saved, CityTileAssignmentAI.RescueHarvest(city, game));
		Assert.Same(saved ? city : neighbor, common[0].personWorkingTile.city);
		Assert.Same(saved ? city : null, local[0].personWorkingTile?.city);
		Assert.Same(farmer, farmer.tileWorked.personWorkingTile);
		Assert.Equal(stores, neighbor.foodStored);
		Assert.Equal(saved ? -2 : -1, neighbor.FoodGrowthPerTurn());
		Assert.Equal(saved ? 0 : -2, city.FoodGrowthPerTurn());
		if (!saved) return;
		city.HandleCityGrowth(game);
		neighbor.HandleCityGrowth(game);
		Assert.Equal(2, city.residents.Count);
		Assert.Equal(2, neighbor.residents.Count);
		Assert.Equal(stores - 2, neighbor.foodStored);
	}

	[Theory]
	[InlineData(1, 1, 4, true)]
	[InlineData(10, 1, 4, true)]
	[InlineData(11, 1, 4, false)]
	[InlineData(1, 0, 4, false)]
	[InlineData(1, 1, 0, false)]
	public void OccupiedTownCanCombineAnIdleAndASharedField(int age, int localFood, int content, bool saved) {
		var (game, city, tiles) = MakeCity();
		var owner = city.owner;
		owner.isHuman = false;
		game.gameDifficulty.NumberOfCitizensBornContent = content;
		game.turn = 20;
		city.lastConquestTurn = game.turn - age;
		var neighbor = new City(tiles[1], owner, "Neighbor", ID.FromString("city-2"));
		neighbor.location.cityAtTile = neighbor;
		owner.cities.Add(neighbor);
		var common = city.GetWorkableTiles().Intersect(neighbor.GetWorkableTiles()).ToList();
		var local = city.GetWorkableTiles().Except(common).First();
		local.overlayTerrainType.baseFoodProduction = localFood;
		common[0].overlayTerrainType.baseFoodProduction = 1;
		var donor = AddWorker(neighbor, common[0]);
		var original = city.GetWorkableTiles().Where(t => t != local && !common.Contains(t)).Take(2).ToList();
		foreach (var field in original) AddWorker(city, field);

		Assert.Equal(-2, city.FoodGrowthPerTurn());
		Assert.Equal(saved, CityTileAssignmentAI.RescueHarvest(city, game));
		Assert.Equal(saved ? 0 : -2, city.FoodGrowthPerTurn());
		Assert.Equal(saved ? 0 : 1, neighbor.FoodGrowthPerTurn());
		Assert.Same(donor, donor.tileWorked.personWorkingTile);
		Assert.All(city.residents, r => Assert.Same(r, r.tileWorked.personWorkingTile));
		if (saved) {
			Assert.Same(city, common[0].personWorkingTile.city);
			Assert.Same(city, local.personWorkingTile.city);
			city.HandleCityGrowth(game);
			neighbor.HandleCityGrowth(game);
			Assert.Equal(2, city.residents.Count);
			Assert.Equal(0, neighbor.foodStored);
		} else {
			Assert.Equal(original, city.residents.Select(r => r.tileWorked));
			Assert.Same(donor, common[0].personWorkingTile);
			Assert.Null(local.personWorkingTile);
		}
	}

	private (C7GameData.GameData game, City city, List<Tile> tiles, List<City> neighbors) MakeSharedFields() {
		var (game, city, tiles) = MakeCity();
		var owner = city.owner;
		owner.isHuman = false;
		game.gameDifficulty.NumberOfCitizensBornContent = 4;
		game.turn = 20;
		city.lastConquestTurn = game.turn - 1;
		var neighbors = new List<City>();
		foreach (int i in new[] { 0, 4 }) {
			var neighbor = new City(tiles[i + 1], owner, "Neighbor", ID.FromString($"city-{i + 2}"));
			neighbor.location.cityAtTile = neighbor;
			owner.cities.Add(neighbor);
			neighbors.Add(neighbor);
			tiles[i].overlayTerrainType.baseFoodProduction = 1;
			AddWorker(neighbor, tiles[i]);
			AddWorker(city, tiles[i + 3]);
		}
		return (game, city, tiles, neighbors);
	}

	[Theory]
	[InlineData(0, 2, true)]
	[InlineData(1, 2, false)]
	[InlineData(1, 3, true)]
	public void SharedHarvestMustFeedTheNextWorkforceWithoutDepletingStores(int law, int food, bool saved) {
		var (game, city, tiles, neighbors) = MakeSharedFields();
		game.gameDifficulty.MilitaryLaw = law;
		AddWorker(city, tiles[6]);
		Resistance.StartResisting(AddWorker(city));
		var guard = MakeLandUnit();
		guard.owner = city.owner;
		guard.unitType.attack = 1;
		city.location.unitsOnTile.Add(guard);
		// Five food can cover one more harvest using this turn's surplus,
		// but only six can support four active citizens every turn.
		tiles[0].overlayTerrainType.baseFoodProduction = 3;
		tiles[4].overlayTerrainType.baseFoodProduction = food;
		Assert.Equal(-4, city.FoodGrowthPerTurn());
		Assert.Equal(saved, CityTileAssignmentAI.RescueHarvest(city, game));
		Assert.Equal(saved ? food - 1 : -4, city.FoodGrowthPerTurn());
		Assert.Same(saved ? city : neighbors[0], tiles[0].personWorkingTile.city);
		Assert.Same(saved ? city : neighbors[1], tiles[4].personWorkingTile.city);
		Assert.All(neighbors, c => Assert.True(c.FoodGrowthPerTurn() >= 0));
	}

	[Theory]
	[InlineData(1, true)]
	[InlineData(10, true)]
	[InlineData(11, false)]
	[InlineData(1, false, true)]
	[InlineData(1, false, false, true)]
	[InlineData(1, false, false, false, true)]
	[InlineData(1, false, false, false, false, true)]
	public void CapturedTownNeedsTwoSharedFieldsTogether(int age, bool saved,
			bool shortOfFood = false, bool finishing = false, bool recovering = false, bool human = false) {
		var (game, city, tiles, neighbors) = MakeSharedFields();
		var owner = city.owner;
		owner.isHuman = human;
		city.lastConquestTurn = game.turn - age;
		var second = neighbors[1];
		if (shortOfFood) {
			AddWorker(second).citizenType = entertainer;
			second.foodStored = 20;
		}
		if (recovering) second.lastConquestTurn = game.turn - 1;
		if (finishing) {
			game.gameDifficulty.AiCostFactor = game.gameDifficulty.HumanCostFactor;
			tiles[4].overlayTerrainType.baseShieldProduction = 3;
			second.SetItemBeingProduced(new UnitPrototype { shieldCost = 3 });
			Assert.Equal(1, second.TurnsUntilProductionFinished());
		}
		Assert.Equal(-2, city.FoodGrowthPerTurn());
		Assert.Equal(saved, CityTileAssignmentAI.RescueHarvest(city, game));
		Assert.Equal(saved ? 0 : -2, city.FoodGrowthPerTurn());
		Assert.Same(saved ? city : neighbors[0], tiles[0].personWorkingTile.city);
		Assert.Same(saved ? city : second, tiles[4].personWorkingTile.city);
		Assert.Equal(4, tiles.Count(t => t.personWorkingTile != null));
		foreach (var town in owner.cities) {
			foreach (var r in town.residents.Where(r => r.IsLaborer)) {
				Assert.Contains(r.tileWorked, town.GetWorkableTiles());
				Assert.Same(r, r.tileWorked.personWorkingTile);
			}
			if (!saved) continue;
			Assert.Equal(0, town.FoodGrowthPerTurn());
			int count = town.residents.Count;
			town.HandleCityGrowth(game);
			Assert.Equal(count, town.residents.Count);
		}
	}

	[Theory]
	[InlineData(1, 2, true)]
	[InlineData(2, 2, true)]
	[InlineData(1, 1, false)]
	[InlineData(2, 1, false)]
	[InlineData(1, 2, false, true)]
	public void NeighborReplansBothJobsWithoutSpendingFoodOrResearch(int shared, int alternatives,
			bool saved, bool scientist = false) {
		var (game, city, tiles) = MakeCity();
		var owner = city.owner;
		owner.isHuman = false;
		game.gameDifficulty.NumberOfCitizensBornContent = 4;
		game.turn = 20;
		city.lastConquestTurn = game.turn - 1;
		var neighbor = new City(tiles[1], owner, "Neighbor", ID.FromString("city-2"));
		neighbor.location.cityAtTile = neighbor;
		owner.cities.Add(neighbor);
		var backup = new[] { TileDirection.NORTH, TileDirection.EAST }.Take(alternatives)
			.Select(d => AddNeighborsAndUpdateMap(neighbor.location, MakeDesertTile(), d)).ToList();
		foreach (var t in backup) {
			t.owningCity = neighbor;
			t.overlayTerrainType.baseFoodProduction = 1;
		}
		InitPartialGameMap(20, 20, [city.location, .. tiles, .. backup]);
		var common = city.GetWorkableTiles().Intersect(neighbor.GetWorkableTiles()).ToList();
		foreach (var field in common.Take(shared)) {
			field.overlayTerrainType.baseFoodProduction = 2 / shared;
			AddWorker(neighbor, field);
		}
		if (shared == 1) {
			var job = scientist ? new CitizenType { Research = 3 } : entertainer;
			if (scientist) game.citizenTypes.Add(job);
			AddWorker(neighbor).citizenType = job;
		}
		foreach (var field in city.GetWorkableTiles().Except(common).Take(2)) AddWorker(city, field);
		neighbor.residents[0].hasImportedMood = true;
		var original = neighbor.residents.Select(r => (r.tileWorked, r.citizenType, r.mood, r.hasImportedMood)).ToList();
		var events = new List<string>();
		game.scenarioTrace = (_, entry) => events.Add(entry);
		var before = owner.AggregateFlows();
		Assert.Equal(0, neighbor.FoodGrowthPerTurn());
		Assert.Equal(-2, city.FoodGrowthPerTurn());
		Assert.Equal(saved, CityTileAssignmentAI.RescueHarvest(city, game));
		Assert.Equal(0, neighbor.FoodGrowthPerTurn());
		Assert.Equal(saved ? 0 : -2, city.FoodGrowthPerTurn());
		Assert.Equal(before.beakers, owner.AggregateFlows().beakers);
		Assert.All(common.Take(shared), t => Assert.Same(saved ? city : neighbor, t.personWorkingTile.city));
		Assert.All(backup, t => Assert.Same(saved ? neighbor : null, t.personWorkingTile?.city));
		if (saved) {
			Assert.Contains(shared == 1 ? "harvest-neighbor" : "harvest-shared-pair", events);
			Assert.DoesNotContain("harvest-pair", events);
		} else {
			Assert.Empty(events);
			Assert.Equal(original, neighbor.residents.Select(r => (r.tileWorked, r.citizenType, r.mood, r.hasImportedMood)));
		}
	}

	[Theory]
	[InlineData(0, true)]
	[InlineData(5, false)]
	public void GivingUpAFieldMustPreserveResearchAcrossBothTowns(int trade, bool saved) {
		var (game, city, tiles) = MakeCity();
		var owner = city.owner;
		owner.isHuman = false;
		owner.scienceRate = 10;
		owner.taxRate = owner.luxuryRate = 0;
		game.gameDifficulty.NumberOfCitizensBornContent = 4;
		city.corruption = .8f;
		var neighbor = new City(tiles[1], owner, "Neighbor", ID.FromString("city-2"));
		neighbor.location.cityAtTile = neighbor;
		owner.cities.Add(neighbor);
		var common = city.GetWorkableTiles().Intersect(neighbor.GetWorkableTiles()).ToList();
		foreach (var tile in city.GetWorkableTiles().Except(common).Take(2)) AddWorker(city, tile);
		foreach (var tile in common.Skip(1)) tile.owningCity = null;
		var field = common[0];
		field.overlayTerrainType.baseFoodProduction = 2;
		field.overlayTerrainType.baseCommerceProduction = trade;
		var farmer = AddWorker(neighbor, field);
		farmer.hasImportedMood = true;
		var mood = farmer.mood;
		int before = owner.AggregateFlows().beakers;
		Assert.Equal(saved, CityTileAssignmentAI.RescueHarvest(city, game));
		Assert.Equal(before, owner.AggregateFlows().beakers);
		if (!saved) {
			Assert.True(farmer.hasImportedMood);
			Assert.Equal(mood, farmer.mood);
			Assert.Same(farmer, field.personWorkingTile);
			Assert.Same(field, farmer.tileWorked);
			Assert.Same(laborer, farmer.citizenType);
		}
	}

	[Theory]
	[InlineData(8, false)]
	[InlineData(9, true)]
	[InlineData(9, false, 4)]
	[InlineData(12, true, 4)]
	[InlineData(12, false, 0, true)]
	[InlineData(12, false, 0, false, true)]
	public void TwoHungryTownsTradeFieldsOnlyWhenTheLargerReserveWillLast(int stores, bool saved,
			int anarchy = 0, bool recovering = false, bool loseFood = false) {
		var (game, city, tiles) = MakeCity();
		var owner = city.owner;
		owner.isHuman = false;
		owner.government.transitionType = anarchy > 0;
		owner.inAnarchyUntilTurn = game.turn + anarchy;
		game.gameDifficulty.NumberOfCitizensBornContent = 5;
		var neighbor = new City(tiles[1], owner, "Neighbor", ID.FromString("city-2"));
		neighbor.location.cityAtTile = neighbor;
		owner.cities.Add(neighbor);
		if (recovering) neighbor.lastConquestTurn = game.turn;
		neighbor.foodStored = stores;
		var common = city.GetWorkableTiles().Intersect(neighbor.GetWorkableTiles()).ToList();
		var local = city.GetWorkableTiles().Except(common).ToList();
		var original = loseFood ? local[1] : common[1];
		common[0].overlayTerrainType.baseFoodProduction = 2;
		original.overlayTerrainType.baseFoodProduction = 1;
		var donor = AddWorker(neighbor, common[0]);
		AddWorker(neighbor).citizenType = entertainer;
		AddWorker(neighbor).citizenType = entertainer;
		var worker = AddWorker(city, original);
		AddWorker(city, local[0]);
		Assert.Equal(-1, city.FoodGrowthPerTurn());
		Assert.Equal(-2, neighbor.FoodGrowthPerTurn());
		Assert.Equal(saved, CityTileAssignmentAI.RescueHarvest(city, game));
		Assert.Same(saved ? original : common[0], donor.tileWorked);
		Assert.Same(saved ? common[0] : original, worker.tileWorked);
		Assert.Same(donor, donor.tileWorked.personWorkingTile);
		Assert.Same(worker, worker.tileWorked.personWorkingTile);
		Assert.Equal(-3, city.FoodGrowthPerTurn() + neighbor.FoodGrowthPerTurn());
		Assert.Equal(stores, neighbor.foodStored);
		if (saved) {
			city.HandleCityGrowth(game);
			neighbor.HandleCityGrowth(game);
			Assert.Equal(2, city.residents.Count);
			Assert.Equal(3, neighbor.residents.Count);
			Assert.Equal(stores - 3, neighbor.foodStored);
		}
	}

	[Theory]
	[InlineData(0, 0, true)]
	[InlineData(1, 5, false)]
	[InlineData(1, 6, true)]
	[InlineData(1, 6, false, true)]
	[InlineData(1, 6, false, false, true)]
	[InlineData(0, 0, false, false, false, true)]
	[InlineData(0, 0, false, false, false, false, true)]
	public void FullNeighborCanYieldItsLastField(int extraResidents, int stores, bool saved,
			bool recovering = false, bool besieged = false, bool finishing = false, bool human = false) {
		var (game, city, tiles) = MakeCity();
		var owner = city.owner;
		owner.isHuman = human;
		game.gameDifficulty.NumberOfCitizensBornContent = 4;
		var neighbor = new City(tiles[1], owner, "Neighbor", ID.FromString("city-2"));
		neighbor.location.cityAtTile = neighbor;
		owner.cities.Add(neighbor);
		var common = city.GetWorkableTiles().Intersect(neighbor.GetWorkableTiles()).ToList();
		var local = city.GetWorkableTiles().Except(common).Take(2).ToList();
		foreach (var tile in common.Skip(1)) tile.owningCity = null;
		if (besieged) {
			common[1].owningCity = neighbor;
			OccupyField(neighbor, common[1], true);
		}
		var field = common[0];
		field.overlayTerrainType.baseFoodProduction = 2;
		var farmer = AddWorker(neighbor, field);
		neighbor.foodStored = stores;
		if (recovering) neighbor.lastConquestTurn = game.turn;
		if (extraResidents > 0) AddWorker(neighbor).citizenType = entertainer;
		if (finishing) {
			game.gameDifficulty.AiCostFactor = game.gameDifficulty.HumanCostFactor;
			field.overlayTerrainType.baseShieldProduction = 3;
			neighbor.SetItemBeingProduced(new UnitPrototype { shieldCost = 3 });
			Assert.Equal(1, neighbor.TurnsUntilProductionFinished());
		}
		foreach (var tile in local) AddWorker(city, tile);
		Assert.Equal(-2, city.FoodGrowthPerTurn());
		Assert.Equal(saved, CityTileAssignmentAI.RescueHarvest(city, game));
		Assert.Same(saved ? city : neighbor, field.personWorkingTile.city);
		Assert.Same(saved ? entertainer : laborer, farmer.citizenType);
		Assert.Same(saved ? Tile.NONE : field, farmer.tileWorked);
		Assert.Equal(stores, neighbor.foodStored);
		if (saved) {
			Assert.Equal(0, city.FoodGrowthPerTurn());
			city.HandleCityGrowth(game);
			neighbor.HandleCityGrowth(game);
			Assert.Equal(2, city.residents.Count);
			Assert.Equal(1 + extraResidents, neighbor.residents.Count);
			Assert.Equal(stores - 2 * extraResidents, neighbor.foodStored);
		} else {
			Assert.Equal(local, city.residents.Select(r => r.tileWorked));
			Assert.Same(farmer, field.personWorkingTile);
		}
	}

	[Theory]
	[InlineData(2, 1, false, true)]
	[InlineData(1, 1, false, false)]
	[InlineData(2, 2, false, false)]
	[InlineData(2, 1, true, false)]
	[InlineData(2, 1, false, false, 0)]
	[InlineData(2, 1, false, false, 4, true)]
	public void EnclosedTownExchangesJobsOnlyForAFullSurplusHarvest(int food, int donorSize, bool human, bool saved,
			int content = 4, bool finishing = false) {
		var (game, city, tiles) = MakeCity();
		var owner = city.owner;
		owner.isHuman = human;
		game.gameDifficulty.NumberOfCitizensBornContent = content;
		var neighbor = new City(tiles[1], owner, "Neighbor", ID.FromString("city-2"));
		neighbor.location.cityAtTile = neighbor;
		owner.cities.Add(neighbor);
		var common = city.GetWorkableTiles().Intersect(neighbor.GetWorkableTiles()).ToList();
		var field = common[0];
		field.overlayTerrainType.baseFoodProduction = food;
		var farmer = AddWorker(neighbor, field);
		if (donorSize == 2) AddWorker(neighbor, common[1]);
		if (finishing) {
			game.gameDifficulty.AiCostFactor = game.gameDifficulty.HumanCostFactor;
			field.overlayTerrainType.baseShieldProduction = 3;
			neighbor.SetItemBeingProduced(new UnitPrototype { shieldCost = 3 });
			Assert.Equal(3, owner.ShieldCost(neighbor.itemBeingProduced));
			Assert.Equal(1, neighbor.TurnsUntilProductionFinished());
		}
		neighbor.foodStored = 10;
		var scientist = new CitizenType { Research = 3 };
		game.citizenTypes.Add(scientist);
		var local = AddWorker(city);
		local.citizenType = scientist;
		local.hasImportedMood = true;
		AddWorker(city).citizenType = scientist;
		Assert.Equal(-2, city.FoodGrowthPerTurn());
		int before = neighbor.FoodGrowthPerTurn();
		int science = owner.AggregateFlows().beakers;
		Assert.Equal(saved, CityTileAssignmentAI.RescueHarvest(city, game));
		Assert.Same(saved ? local : farmer, field.personWorkingTile);
		Assert.Same(saved ? field : Tile.NONE, local.tileWorked);
		Assert.Same(saved ? Tile.NONE : field, farmer.tileWorked);
		Assert.Same(saved ? laborer : scientist, local.citizenType);
		Assert.Same(saved ? scientist : laborer, farmer.citizenType);
		Assert.Equal(!saved, local.hasImportedMood);
		Assert.Equal(science, owner.AggregateFlows().beakers);
		Assert.Equal(before - (saved ? food : 0), neighbor.FoodGrowthPerTurn());
		Assert.Equal(10, neighbor.foodStored);
		Assert.Equal(saved ? 0 : -2, city.FoodGrowthPerTurn());
		if (saved) {
			city.HandleCityGrowth(game);
			neighbor.HandleCityGrowth(game);
			Assert.Equal(2, city.residents.Count);
			Assert.Equal(10, neighbor.foodStored);
		}
	}

	[Theory]
	[InlineData(false, 1, true)]
	[InlineData(false, 0, false)]
	[InlineData(true, 1, false)]
	public void HungryTownCanBorrowOnlyASpareField(bool human, int replacementFood, bool share) {
		var (game, city, tiles) = MakeCity();
		game.gameDifficulty.NumberOfCitizensBornContent = 5;
		var player = city.owner;
		player.isHuman = human;
		var neighbor = new City(tiles[1], player, "Neighbor", ID.FromString("city-2"));
		neighbor.location.cityAtTile = neighbor;
		player.cities.Add(neighbor);
		var common = city.GetWorkableTiles().Intersect(neighbor.GetWorkableTiles()).ToList();
		var field = common[0];
		var replacement = common[1];
		field.overlayTerrainType.baseFoodProduction = 2;
		replacement.overlayTerrainType.baseFoodProduction = replacementFood;
		var donor = AddWorker(neighbor, field);
		AddWorker(neighbor, common[2]);
		var farmer = AddWorker(city, replacement);
		var local = city.GetWorkableTiles().Except(common).First();
		AddWorker(city, local);
		// Only the first scenario has enough food for both towns under AI control.
		common[2].overlayTerrainType.baseFoodProduction = replacementFood;
		Assert.True(city.FoodGrowthPerTurn() < 0);
		CityTileAssignmentAI.ShareFoodTiles(player, game);

		Assert.Same(share ? farmer : donor, field.personWorkingTile);
		Assert.Same(share ? donor : farmer, replacement.personWorkingTile);
		Assert.Same(share ? field : replacement, farmer.tileWorked);
		Assert.Same(share ? replacement : field, donor.tileWorked);
		Assert.Equal(share ? 0 : replacementFood - 2, city.FoodGrowthPerTurn());
		Assert.True(neighbor.FoodGrowthPerTurn() >= 0);
	}

	[Theory]
	[InlineData(false, 0, 1, true)]
	[InlineData(false, 0, 1, false, 1)]
	[InlineData(false, 0, 0, false)]
	[InlineData(false, 1, 1, false)]
	[InlineData(true, 0, 1, false)]
	public void StockpileRequiresASpareMealWithoutTriggeringGrowth(bool human, int space, int spare, bool move, int trade = 0) {
		var (game, city, tiles) = MakeCity();
		game.gameDifficulty.NumberOfCitizensBornContent = 5;
		city.owner.isHuman = human;
		city.foodStored = space == 0 ? 0 : city.FoodNeededToGrow() - space;
		int before = city.foodStored;
		tiles[0].overlayTerrainType.baseFoodProduction = 2;
		city.owner.scienceRate = 10;
		city.owner.taxRate = city.owner.luxuryRate = 0;
		tiles[1].overlayTerrainType.baseCommerceProduction = trade;
		tiles[2].overlayTerrainType.baseFoodProduction = spare;
		AddWorker(city, tiles[0]);
		var farmer = AddWorker(city, tiles[1]);
		Assert.Equal(0, city.FoodGrowthPerTurn());
		Assert.Equal(move, CityTileAssignmentAI.Stockpile(city, game));
		Assert.Equal(before, city.foodStored);
		Assert.Same(move ? tiles[2] : tiles[1], farmer.tileWorked);
		Assert.Same(farmer, farmer.tileWorked.personWorkingTile);
		city.HandleCityGrowth(game);
		Assert.Equal(before + (move ? 1 : 0), city.foodStored);
		Assert.Equal(2, city.residents.Count);
	}

	[Theory]
	[InlineData(true)]
	[InlineData(false)]
	public void OnlyPlannedReserveIsRestoredAfterReturningToSubsistence(bool planned) {
		var (game, city, tiles) = MakeCity();
		game.gameDifficulty.NumberOfCitizensBornContent = 5;
		var player = city.owner;
		player.isHuman = false;
		tiles[0].overlayTerrainType.baseFoodProduction = 2;
		tiles[1].overlayTerrainType.baseShieldProduction = 1;
		tiles[2].overlayTerrainType.baseFoodProduction = 1;
		AddWorker(city, tiles[0]);
		AddWorker(city, tiles[1]);

		PlayerAI.AdjustSliders(player, 0, planned ? city : null);
		Assert.Equal(planned ? 1 : 0, city.FoodGrowthPerTurn());
		Assert.Equal(0, city.foodStored);
		city.HandleCityGrowth(game);
		Assert.Equal(planned ? 1 : 0, city.foodStored);
	}

	[Theory]
	[InlineData(2, 4, true)]
	[InlineData(2, 3, false)]
	[InlineData(4, 6, false)]
	[InlineData(4, 8, true)]
	public void SharingInAnarchyProtectsTheDonorThroughTheLastHarvest(int turns, int stored, bool share) {
		var (game, city, tiles) = MakeCity();
		game.gameDifficulty.NumberOfCitizensBornContent = 5;
		var player = city.owner;
		player.isHuman = false;
		player.government.transitionType = true;
		player.inAnarchyUntilTurn = game.turn + turns;
		var neighbor = new City(tiles[1], player, "Neighbor", ID.FromString("city-2"));
		neighbor.location.cityAtTile = neighbor;
		player.cities.Add(neighbor);
		var common = city.GetWorkableTiles().Intersect(neighbor.GetWorkableTiles()).ToList();
		common[0].overlayTerrainType.baseFoodProduction = 2;
		var donor = AddWorker(neighbor, common[0]);
		AddWorker(neighbor, common[1]);
		neighbor.foodStored = stored;
		var farmer = AddWorker(city, common[2]);
		AddWorker(city, city.GetWorkableTiles().Except(common).First());
		Assert.Equal(-2, city.FoodGrowthPerTurn());
		Assert.Equal(0, neighbor.FoodGrowthPerTurn());
		CityTileAssignmentAI.ShareFoodTiles(player, game);
		Assert.Same(share ? farmer : donor, common[0].personWorkingTile);
		Assert.Same(donor, donor.tileWorked.personWorkingTile);
		Assert.Equal(share ? 0 : -2, city.FoodGrowthPerTurn());
		Assert.Equal(share ? -2 : 0, neighbor.FoodGrowthPerTurn());
		Assert.True(neighbor.foodStored + turns * neighbor.FoodGrowthPerTurn() >= 0);
	}

	[Theory]
	[InlineData(2, false)]
	[InlineData(1, true)]
	public void AnarchyUsesStoredFoodOnlyIfItWillLastUntilTheNewGovernment(int stored, bool move) {
		var (game, city, tiles) = MakeCity();
		game.gameDifficulty.NumberOfCitizensBornContent = 5;
		city.owner.isHuman = false;
		city.owner.government.transitionType = true;
		city.owner.inAnarchyUntilTurn = game.turn + 2;
		city.foodStored = stored;
		tiles[0].overlayTerrainType.baseFoodProduction = 1;
		tiles[2].overlayTerrainType.baseFoodProduction = 1;
		AddWorker(city, tiles[0]);
		var farmer = AddWorker(city, tiles[1]);
		Assert.Equal(-1, city.FoodGrowthPerTurn());

		CityTileAssignmentAI.ShareFoodTiles(city.owner, game);

		Assert.Same(move ? tiles[2] : tiles[1], farmer.tileWorked);
		Assert.Equal(move ? 0 : -1, city.FoodGrowthPerTurn());
	}

	[Theory]
	[InlineData(0, true)]
	[InlineData(1, false)]
	public void KeepsProductiveTilesUntilTheReserveRunsOut(int stored, bool move) {
		var (game, city, tiles) = MakeCity();
		game.gameDifficulty.NumberOfCitizensBornContent = 5;
		city.owner.isHuman = false;
		city.foodStored = stored;
		tiles[0].overlayTerrainType.baseFoodProduction = 1;
		tiles[1].overlayTerrainType.baseCommerceProduction = 5;
		tiles[2].overlayTerrainType.baseFoodProduction = 1;
		AddWorker(city, tiles[0]);
		var farmer = AddWorker(city, tiles[1]);
		CityTileAssignmentAI.ShareFoodTiles(city.owner, game);
		Assert.Same(move ? tiles[2] : tiles[1], farmer.tileWorked);
		Assert.Equal(move ? 0 : -1, city.FoodGrowthPerTurn());
	}

	[Fact]
	public void FailedExchangeRestoresBothWorkersAndTheDonorsLuxuryIncome() {
		var (game, city, tiles) = MakeCity();
		var player = city.owner;
		player.isHuman = false;
		player.luxuryRate = 2;
		player.taxRate = 8;
		player.scienceRate = 0;
		var neighbor = new City(tiles[1], player, "Neighbor", ID.FromString("city-2"));
		neighbor.location.cityAtTile = neighbor;
		player.cities.Add(neighbor);
		var shared = city.GetWorkableTiles().Intersect(neighbor.GetWorkableTiles()).ToList();
		var local = city.GetWorkableTiles().Except(shared).First();
		local.overlayTerrainType.baseCommerceProduction = 30;
		shared[0].overlayTerrainType.baseFoodProduction = 2;
		shared[0].overlayTerrainType.baseCommerceProduction = 10;
		var donor = AddWorker(neighbor, shared[0]);
		var farmer = AddWorker(city, shared[1]);
		AddWorker(city, local);
		Assert.Equal(City.Mood.Happy, neighbor.RecalculateCitizenMoods(game));
		Assert.Equal(City.Mood.Happy, city.RecalculateCitizenMoods(game));

		CityTileAssignmentAI.ShareFoodTiles(player, game);

		Assert.Same(donor, shared[0].personWorkingTile);
		Assert.Same(shared[0], donor.tileWorked);
		Assert.Same(farmer, shared[1].personWorkingTile);
		Assert.Same(shared[1], farmer.tileWorked);
		Assert.NotEqual(CityResident.Mood.Unhappy, donor.mood);
		Assert.Equal(-2, city.FoodGrowthPerTurn());
	}

	[Theory]
	[InlineData(false, false)]
	[InlineData(false, true)]
	[InlineData(true, false)]
	[InlineData(false, false, 2)]
	[InlineData(false, false, 1)]
	[InlineData(false, true, 2)]
	public void OnlyAiPausesImminentGrowthWhenNoFarmCanFeedTheNextCitizen(bool human, bool extraFarm, int anarchy = 0) {
		var (game, city, tiles) = MakeCity();
		game.gameDifficulty.NumberOfCitizensBornContent = 5;
		city.owner.isHuman = human;
		city.owner.government.transitionType = anarchy > 0;
		city.owner.inAnarchyUntilTurn = game.turn + anarchy;
		city.foodStored = city.FoodNeededToGrow() - 1;
		tiles[0].overlayTerrainType.baseFoodProduction = 2;
		tiles[1].overlayTerrainType.baseFoodProduction = 1;
		tiles[1].overlayTerrainType.baseShieldProduction = 1;
		tiles[2].overlayTerrainType.baseFoodProduction = extraFarm ? 1 : 0;
		AddWorker(city);
		AddWorker(city);

		city.ReassignCitizens(game, true);
		bool grow = human || extraFarm || anarchy == 1;
		Assert.Equal(grow ? 1 : 0, city.FoodGrowthPerTurn());
		city.HandleCityGrowth(game);
		Assert.Equal(grow ? 3 : 2, city.residents.Count);
		if (!grow) {
			Assert.Null(tiles[1].personWorkingTile);
			tiles[2].overlayTerrainType.baseFoodProduction = 1;
			city.ReassignCitizens(game, true);
			Assert.Equal(1, city.FoodGrowthPerTurn());
		}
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

	[Theory]
	[InlineData(0, 0, 0)]
	[InlineData(3, 0, 1)]
	[InlineData(3, 1, 0)]
	public void AScientistCanBeKeepingOrderInAHungryTown(int commerce, int foodStored, int expectedRate) {
		var (game, city, tiles) = MakeCity();
		game.gameDifficulty.NumberOfCitizensBornContent = 1;
		var scientist = new CitizenType { Research = 3 };
		game.citizenTypes.Add(scientist);
		city.foodStored = foodStored;
		city.owner.isHuman = false;
		city.owner.SetCurrentlyResearchedTech(ID.FromString("tech-1"));
		city.owner.scienceRate = city.owner.luxuryRate = 0;
		city.owner.taxRate = 10;
		for (int i = 0; i < 2; i++) {
			tiles[i].overlayTerrainType.baseFoodProduction = 1;
			tiles[i].overlayTerrainType.baseCommerceProduction = commerce;
			AddWorker(city);
		}
		city.ReassignCitizens(game, true);
		Assert.Equal(-1, city.FoodGrowthPerTurn());
		Assert.Contains(city.residents, r => r.citizenType == scientist);
		Assert.DoesNotContain(city.residents, r => r.citizenType == entertainer);
		PlayerAI.RelieveFoodShortages(city.owner, game, 5);
		Assert.Equal(expectedRate, city.owner.luxuryRate);
		Assert.Equal(10 - expectedRate, city.owner.taxRate);
		Assert.Equal(expectedRate == 0 ? -1 : 0, city.FoodGrowthPerTurn());
		Assert.Equal(City.Mood.Happy, city.RecalculateCitizenMoods(game));
	}

	[Theory]
	[InlineData(0, 0, 2)]
	[InlineData(1, 1, 3)]
	[InlineData(2, 0, 3)]
	public void AStoredMealCanMakePartialReliefEnoughForTheHarvest(int stored, int luxuryRate, int survivors) {
		var (game, city, tiles) = MakeCity();
		game.gameDifficulty.NumberOfCitizensBornContent = 2;
		var player = city.owner;
		player.isHuman = false;
		player.scienceRate = player.luxuryRate = 0;
		player.taxRate = 10;
		city.foodStored = stored;
		for (int i = 0; i < 3; i++) {
			tiles[i].overlayTerrainType.baseFoodProduction = 1;
			tiles[i].overlayTerrainType.baseCommerceProduction = 3;
			AddWorker(city);
		}
		city.ReassignCitizens(game, true);
		Assert.Equal(-2, city.FoodGrowthPerTurn());
		PlayerAI.RelieveFoodShortages(player, game, 5);
		Assert.Equal(luxuryRate, player.luxuryRate);
		Assert.Equal(10 - luxuryRate, player.taxRate);
		Assert.Equal(City.Mood.Happy, city.RecalculateCitizenMoods(game));
		city.HandleCityGrowth(game);
		Assert.Equal(survivors, city.residents.Count);
		Assert.Equal(0, city.foodStored);
	}

	[Fact]
	public void FactorySpecializationRespectsFoodAndPopulationLimits() {
		var (game, city, tiles) = MakeCity();
		city.owner.isHuman = false;
		for (int i = 0; i < 3; i++) {
			tiles[i].overlayTerrainType.baseFoodProduction = 3;
			tiles[i].overlayTerrainType.baseShieldProduction = 2;
			tiles[i].overlayTerrainType.baseCommerceProduction = 5;
			AddWorker(city, tiles[i]);
		}
		Assert.Equal(CityRole.Growth, DomesticAI.RoleFor(city));
		city.AddBuilding(new Building(new SaveBuilding { name = "Mill", productionBonus = .5 }, game));
		Assert.Equal(CityRole.Production, DomesticAI.RoleFor(city));
		city.SetItemBeingProduced(new UnitPrototype { populationCost = 3 });
		Assert.Equal(CityRole.Growth, DomesticAI.RoleFor(city));
		city.SetItemBeingProduced(new UnitPrototype());
		for (int i = 0; i < 3; i++)
			tiles[i].overlayTerrainType.baseFoodProduction = 0;
		Assert.Equal(CityRole.Growth, DomesticAI.RoleFor(city));
	}

	[Fact]
	public void EconomicRolesFollowUsableOutputWithoutChangingHumanOrders() {
		var (game, city, tiles) = MakeCity();
		game.gameDifficulty.NumberOfCitizensBornContent = 5;
		var player = city.owner;
		player.isHuman = false;
		player.gold = 100;
		player.SetCurrentlyResearchedTech(ID.FromString("tech-1"));
		for (int i = 0; i < 3; i++) {
			tiles[i].overlayTerrainType.baseFoodProduction = 2;
			tiles[i].overlayTerrainType.baseCommerceProduction = 1;
			AddWorker(city, tiles[i]);
		}
		tiles[3].overlayTerrainType.baseFoodProduction = 2;
		tiles[3].overlayTerrainType.baseShieldProduction = 1;
		Assert.Equal(CityRole.Research, DomesticAI.RoleFor(city));
		city.ReassignCitizens(game, true);
		Assert.Null(tiles[3].personWorkingTile);
		Assert.Equal(GovernorFocus.Manual, city.Governor);
		player.gold = 0;
		Assert.Equal(CityRole.Trade, DomesticAI.RoleFor(city));
		city.corruption = .8f;
		Assert.Equal(CityRole.Balanced, DomesticAI.RoleFor(city));
		tiles[0].overlayTerrainType.baseShieldProduction = 4;
		Assert.Equal(CityRole.Production, DomesticAI.RoleFor(city));
		city.ReassignCitizens(game, true);
		Assert.NotNull(tiles[3].personWorkingTile);
		player.isHuman = true;
		Assert.Equal(CityRole.Balanced, DomesticAI.RoleFor(city));
	}

	[Fact]
	public void BudgetReclaimsExcessLuxuryButKeepsTheLastHappyFaceAfterRounding() {
		var (game, city, tiles) = MakeCity();
		var player = city.owner;
		tiles[0].overlayTerrainType.baseCommerceProduction = 4;
		AddWorker(city, tiles[0]);
		player.scienceRate = 0;
		player.luxuryRate = player.taxRate = 5;
		DomesticAI.TrimLuxuryBudget(player, game);
		Assert.Equal(1, player.luxuryRate);
		Assert.Equal(9, player.taxRate);
		var tech = new Tech { id = ID.FromString("tech-1"), Cost = 10 };
		player.id = ID.FromString("player-1");
		game.techs.Add(tech);
		game.map.techRate = 160;
		game.gameDifficulty.HumanCostFactor = 10;
		player.rules.MaximumResearchTime = 50;
		player.SetCurrentlyResearchedTech(tech.id);
		DomesticAI.SetResearchBudget(player, game, 0);
		Assert.Equal(8, player.scienceRate);
		Assert.Equal(1, player.taxRate);
		Assert.Equal(City.Mood.Happy, city.RecalculateCitizenMoods(game));
	}

	[Fact]
	public void EmptyTreasuryDoesNotCutLuxuryNeededToKeepTheOnlyTraderWorking() {
		var (game, city, tiles) = MakeCity();
		var player = city.owner;
		player.gold = 0;
		player.scienceRate = 0;
		player.luxuryRate = 1;
		player.taxRate = 9;
		tiles[0].overlayTerrainType.baseCommerceProduction = 4;
		var worker = AddWorker(city, tiles[0]);
		city.AddBuilding(new Building(new SaveBuilding { name = "Upkeep", maintenanceCost = 5 }, game));
		Assert.Equal(-1, player.CalculateGoldPerTurn());
		DomesticAI.TrimLuxuryBudget(player, game);
		Assert.Equal(-1, player.CalculateGoldPerTurn());
		Assert.Same(tiles[0], worker.tileWorked);
		Assert.Equal(City.Mood.Happy, city.RecalculateCitizenMoods(game));
	}

	[Theory]
	[InlineData(0, 0, true)]
	[InlineData(1, 0, false)]
	[InlineData(0, 1, false)]
	[InlineData(0, 1, true, 1)]
	[InlineData(0, 1, false, 2)]
	public void ScientistCanKeepResearchAliveWithoutDelayingProduction(int food, int shields, bool reassign, int unitCost = 0) {
		var (game, city, tiles) = MakeCity();
		game.gameDifficulty.NumberOfCitizensBornContent = 2;
		var player = city.owner;
		player.isHuman = false;
		player.id = ID.FromString("player-1");
		player.gold = 0;
		player.luxuryRate = 0;
		game.gameDifficulty.AiCostFactor = 10;
		game.map.techRate = 160;
		var tech = new Tech { id = ID.FromString("tech-1"), Cost = 10 };
		game.techs.Add(tech);
		player.SetCurrentlyResearchedTech(tech.id);
		var scientist = new CitizenType { Research = 3 };
		game.citizenTypes.Add(scientist);
		tiles[0].overlayTerrainType.baseFoodProduction = food;
		tiles[0].overlayTerrainType.baseShieldProduction = shields;
		var worker = AddWorker(city, tiles[0]);
		city.AddBuilding(new Building(new SaveBuilding { name = "Upkeep", maintenanceCost = 1 }, game));
		if (unitCost > 0) {
			game.gameDifficulty.HumanCostFactor = 10;
			city.SetItemBeingProduced(new UnitPrototype { shieldCost = unitCost });
		}
		DomesticAI.SetResearchBudget(player, game, 0);
		if (unitCost > 0) Assert.NotNull(city.ComputeTurnProduction());
		Assert.Equal(0, player.CalculateGoldPerTurn());
		Assert.Equal(reassign ? 3 : 0, player.AggregateFlows().beakers);
		Assert.Same(reassign ? scientist : laborer, worker.citizenType);
		Assert.Same(reassign ? Tile.NONE : tiles[0], worker.tileWorked);
		Assert.Same(reassign ? null : worker, tiles[0].personWorkingTile);
	}

	[Theory]
	[InlineData(0, 0, true)]
	[InlineData(1, 0, false)]
	[InlineData(0, 1, false)]
	[InlineData(1, 0, true, 3)]
	public void ScientistMaySpendSpareCommerceWhileKeepingGrowthAndProduction(int food, int shields, bool expected, int extraFood = 0) {
		var (game, city, tiles) = MakeCity();
		game.gameDifficulty.NumberOfCitizensBornContent = 2;
		game.gameDifficulty.AiCostFactor = 10;
		game.map.techRate = 160;
		var player = city.owner;
		player.isHuman = false;
		player.gold = player.luxuryRate = player.government.scienceRateCap = 0;
		var tech = new Tech { id = ID.FromString("tech-1"), Cost = 10 };
		game.techs.Add(tech);
		player.SetCurrentlyResearchedTech(tech.id);
		var scientist = new CitizenType { Research = 3 };
		game.citizenTypes.Add(scientist);
		tiles[0].overlayTerrainType.baseFoodProduction = food;
		tiles[0].overlayTerrainType.baseShieldProduction = shields;
		tiles[0].overlayTerrainType.baseCommerceProduction = 1;
		var worker = AddWorker(city, tiles[0]);
		if (extraFood > 0) {
			tiles[1].overlayTerrainType.baseFoodProduction = extraFood;
			AddWorker(city, tiles[1]);
		}
		DomesticAI.SetResearchBudget(player, game, 0);
		Assert.Same(expected ? scientist : laborer, worker.citizenType);
		Assert.Equal(expected ? 3 : 0, player.AggregateFlows().beakers);
		Assert.True(player.CalculateGoldPerTurn() >= 0);
	}

	[Theory]
	[InlineData(0, 0, 0, 1, true)]
	[InlineData(1, 0, 0, 1, false)]
	[InlineData(0, 1, 0, 1, false)]
	[InlineData(0, 0, 2, 1, false)]
	[InlineData(0, 0, 1, 2, false)]
	public void EmergencyTaxesMustCoverTheShortfall(int treasury, int shields, int commerce, int deficit, bool reassign) {
		var (game, city, tiles) = MakeCity();
		game.gameDifficulty.NumberOfCitizensBornContent = 2;
		var player = city.owner;
		player.isHuman = false;
		player.gold = treasury;
		player.scienceRate = player.luxuryRate = 0;
		var collector = new CitizenType { Taxes = 2 };
		game.citizenTypes.Add(collector);
		tiles[0].overlayTerrainType.baseFoodProduction = 1;
		tiles[0].overlayTerrainType.baseShieldProduction = shields;
		tiles[0].overlayTerrainType.baseCommerceProduction = commerce;
		var worker = AddWorker(city, tiles[0]);
		city.AddBuilding(new Building(new SaveBuilding { name = "Upkeep", maintenanceCost = commerce + 1 + deficit }, game));
		Assert.Equal(-deficit, player.CalculateGoldPerTurn());
		DomesticAI.SetResearchBudget(player, game, 0);
		Assert.Equal(reassign ? 1 : -deficit, player.CalculateGoldPerTurn());
		Assert.Same(reassign ? collector : laborer, worker.citizenType);
		Assert.Same(reassign ? null : worker, tiles[0].personWorkingTile);
		Assert.True(city.FoodGrowthPerTurn() >= 0);
	}

	[Theory]
	[InlineData(false, 1, true)]
	[InlineData(false, 3, false)]
	[InlineData(true, 1, false)]
	public void LastMinuteLossAtZeroScienceCanStillUseATaxCollector(bool human, int deficit, bool rescue) {
		var (game, city, tiles) = MakeCity();
		game.gameDifficulty.NumberOfCitizensBornContent = 1;
		var player = city.owner;
		player.isHuman = human;
		player.gold = player.scienceRate = player.luxuryRate = 0;
		player.taxRate = 10;
		var collector = new CitizenType { Taxes = 2 };
		game.citizenTypes.Add(collector);
		var worker = AddWorker(city, tiles[0]);
		city.AddBuilding(new Building(new SaveBuilding { name = "Upkeep", maintenanceCost = 1 + deficit }, game));
		Assert.Equal(-deficit, player.CalculateGoldPerTurn());
		DomesticAI.CoverUnexpectedLoss(player, game);
		Assert.Equal((0, 0, 10), (player.scienceRate, player.luxuryRate, player.taxRate));
		Assert.Equal(rescue ? 1 : -deficit, player.CalculateGoldPerTurn());
		Assert.Same(rescue ? collector : laborer, worker.citizenType);
		Assert.Same(rescue ? null : worker, tiles[0].personWorkingTile);
	}

	[Theory]
	[InlineData(5, 1, false)]
	[InlineData(6, 1, true)]
	[InlineData(6, 3, false)]
	public void EmergencyTaxCollectionUsesReservesOnlyToSettleTheEntireBill(int stored, int deficit, bool rescued) {
		var (game, city, tiles) = MakeCity();
		game.gameDifficulty.NumberOfCitizensBornContent = 2;
		var player = city.owner;
		player.isHuman = false;
		player.gold = player.luxuryRate = player.scienceRate = 0;
		player.taxRate = 10;
		city.foodStored = stored;
		var collector = new CitizenType { Taxes = 2 };
		game.citizenTypes.Add(collector);
		tiles[0].overlayTerrainType.baseFoodProduction = 2;
		tiles[1].overlayTerrainType.baseShieldProduction = 1;
		var farmer = AddWorker(city, tiles[0]);
		AddWorker(city, tiles[1]);
		city.AddBuilding(new Building(new SaveBuilding { name = "Upkeep", maintenanceCost = 1 + deficit }, game));
		Assert.Equal(0, city.FoodGrowthPerTurn());
		DomesticAI.CoverUnexpectedLoss(player, game);
		Assert.Same(rescued ? collector : laborer, farmer.citizenType);
		Assert.Same(rescued ? null : farmer, tiles[0].personWorkingTile);
		Assert.Equal(rescued ? -2 : 0, city.FoodGrowthPerTurn());
		Assert.Equal(rescued ? 2 - deficit : -deficit, player.CalculateGoldPerTurn());
		city.HandleCityGrowth(game);
		Assert.Equal(2, city.residents.Count);
		Assert.Equal(rescued ? stored - 2 : stored, city.foodStored);
	}

	[Theory]
	[InlineData(4, true)]
	[InlineData(5, false)]
	public void CombineACollectorWithATradeTileOnlyForACompleteRescue(int debt, bool paid) {
		var (game, city, tiles) = MakeCity();
		game.gameDifficulty.NumberOfCitizensBornContent = 2;
		game.difficulties.AddRange([new Difficulty(), new Difficulty(), game.gameDifficulty]);
		var player = city.owner;
		player.isHuman = false;
		player.gold = player.luxuryRate = player.scienceRate = 0;
		player.taxRate = 10;
		var collector = new CitizenType { Taxes = 2 };
		game.citizenTypes.Add(collector);
		foreach (var tile in tiles.Take(2)) {
			tile.overlayTerrainType.baseFoodProduction = 2;
			tile.overlayTerrainType.baseShieldProduction = 1;
		}
		tiles[1].overlayTerrainType.baseCommerceProduction = 2;
		var farmer = AddWorker(city, tiles[0]);
		var second = AddWorker(city, tiles[2]);
		city.AddBuilding(new Building(new SaveBuilding { name = "Upkeep", maintenanceCost = 1 + debt }, game));

		DomesticAI.CoverUnexpectedLoss(player, game);
		Assert.Equal(paid ? 0 : -debt, player.CalculateGoldPerTurn());
		Assert.Equal(0, city.FoodGrowthPerTurn());
		Assert.Same(paid ? collector : laborer, second.citizenType);
		Assert.Same(paid ? Tile.NONE : tiles[2], second.tileWorked);
		Assert.Same(paid ? null : second, tiles[2].personWorkingTile);
		Assert.Same(paid ? tiles[1] : tiles[0], farmer.tileWorked);
		Assert.Same(farmer, farmer.tileWorked.personWorkingTile);
		Assert.Null(tiles[paid ? 0 : 1].personWorkingTile);
	}

	[Theory]
	[InlineData(2, 6, true)]
	[InlineData(2, 3, false)]
	[InlineData(3, 6, false)]
	public void TradeFieldsShareOneReserveAndMustCoverTheWholeDeficit(int debt, int stores, bool paid) {
		var (game, city, tiles) = MakeCity();
		game.gameDifficulty.NumberOfCitizensBornContent = 2;
		game.difficulties.AddRange([new Difficulty(), new Difficulty(), game.gameDifficulty]);
		var player = city.owner;
		player.isHuman = false;
		player.gold = player.luxuryRate = player.scienceRate = 0;
		player.taxRate = 10;
		city.foodStored = stores;
		for (int i = 0; i < 2; ++i) {
			tiles[i].overlayTerrainType.baseFoodProduction = 1;
			tiles[i + 2].overlayTerrainType.baseCommerceProduction = 1;
			AddWorker(city, tiles[i]);
		}
		city.AddBuilding(new Building(new SaveBuilding { name = "Upkeep", maintenanceCost = 1 + debt }, game));
		DomesticAI.CoverUnexpectedLoss(player, game);
		Assert.Equal(paid ? 0 : -debt, player.CalculateGoldPerTurn());
		Assert.Equal(paid ? -2 : 0, city.FoodGrowthPerTurn());
		foreach (var worker in city.residents)
			Assert.Same(worker, worker.tileWorked.personWorkingTile);
		for (int i = 0; i < 4; ++i)
			Assert.Equal(paid == (i >= 2), tiles[i].personWorkingTile != null);
	}

	[Theory]
	[InlineData(1, 3, 1, true)]
	[InlineData(1, 2, 1, false)]
	[InlineData(1, 3, 0, false)]
	[InlineData(4, 3, 1, false)]
	public void EmergencyTradeTileMustCoverTheBillAndKeepTwoHarvests(int debt, int stores, int shields, bool paid) {
		var (game, city, tiles) = MakeCity();
		game.gameDifficulty.NumberOfCitizensBornContent = 2;
		game.difficulties.AddRange([new Difficulty(), new Difficulty(), game.gameDifficulty]);
		var player = city.owner;
		player.isHuman = false;
		player.gold = player.luxuryRate = player.scienceRate = 0;
		player.taxRate = 10;
		city.foodStored = stores;
		tiles[0].overlayTerrainType.baseFoodProduction = 1;
		tiles[0].overlayTerrainType.baseShieldProduction = 1;
		tiles[2].overlayTerrainType.baseFoodProduction = 1;
		tiles[2].overlayTerrainType.baseShieldProduction = 1;
		tiles[1].overlayTerrainType.baseShieldProduction = shields;
		tiles[1].overlayTerrainType.baseCommerceProduction = 2;
		var worker = AddWorker(city, tiles[0]);
		AddWorker(city, tiles[2]);
		city.AddBuilding(new Building(new SaveBuilding { name = "Upkeep", maintenanceCost = 1 + debt }, game));
		Assert.Equal(0, city.FoodGrowthPerTurn());
		Assert.Equal(-debt, player.CalculateGoldPerTurn());
		DomesticAI.CoverUnexpectedLoss(player, game);
		Assert.Same(paid ? tiles[1] : tiles[0], worker.tileWorked);
		Assert.Same(worker, worker.tileWorked.personWorkingTile);
		Assert.Null(tiles[paid ? 0 : 1].personWorkingTile);
		Assert.Equal(paid ? 2 - debt : -debt, player.CalculateGoldPerTurn());
		Assert.Equal(paid ? -1 : 0, city.FoodGrowthPerTurn());
	}

	[Theory]
	[InlineData(4, true)]
	[InlineData(5, false)]
	public void EmergencyLuxuryCutCanSpendOneShieldOnlyForACompletePayment(int upkeep, bool paid) {
		var (game, city, tiles) = MakeCity();
		game.gameDifficulty.NumberOfCitizensBornContent = 1;
		game.gameDifficulty.AiCostFactor = game.gameDifficulty.HumanCostFactor = 10;
		game.difficulties.AddRange([new Difficulty(), new Difficulty(), game.gameDifficulty]);
		var owner = city.owner;
		owner.isHuman = false;
		owner.gold = owner.scienceRate = 0;
		owner.luxuryRate = 2;
		owner.taxRate = 8;
		tiles[0].overlayTerrainType.baseShieldProduction = 1;
		tiles[1].overlayTerrainType.baseFoodProduction = 2;
		tiles[1].overlayTerrainType.baseCommerceProduction = 3;
		var worker = AddWorker(city, tiles[0]);
		AddWorker(city, tiles[1]);
		city.SetItemBeingProduced(new UnitPrototype { shieldCost = 20 });
		city.AddBuilding(new Building(new SaveBuilding { name = "Maintenance", maintenanceCost = upkeep }, game));
		Assert.Equal(3 - upkeep, owner.CalculateGoldPerTurn());
		DomesticAI.CoverUnexpectedLoss(owner, game);
		// At ten percent the four commerce still round to zero luxuries.
		Assert.Equal(paid ? 1 : 2, owner.luxuryRate);
		Assert.Equal(paid ? 0 : 3 - upkeep, owner.CalculateGoldPerTurn());
		Assert.Same(paid ? entertainer : laborer, worker.citizenType);
		Assert.Equal(City.Mood.Happy, city.RecalculateCitizenMoods(game));
		Assert.True(city.FoodGrowthPerTurn() >= 0);
	}

	[Theory]
	[InlineData(1, 1, 20, 2, true)]
	[InlineData(1, 3, 20, 2, false)]
	[InlineData(2, 1, 20, 2, false)]
	[InlineData(1, 1, 2, 2, false)]
	[InlineData(1, 1, 20, 0, false)]
	public void OnlyOneSpareShieldCanCloseAnImminentShortfall(int shields, int deficit, int unitCost,
			int difficulty, bool rescue) {
		var (game, city, tiles) = MakeCity();
		game.gameDifficulty.NumberOfCitizensBornContent = 1;
		game.gameDifficulty.AiCostFactor = game.gameDifficulty.HumanCostFactor = 10;
		game.difficulties.AddRange(Enumerable.Range(0, difficulty).Select(i => new Difficulty()));
		game.difficulties.Add(game.gameDifficulty);
		var player = city.owner;
		player.isHuman = false;
		player.gold = player.luxuryRate = player.scienceRate = 0;
		player.taxRate = 10;
		var collector = new CitizenType { Taxes = 2 };
		game.citizenTypes.Add(collector);
		tiles[0].overlayTerrainType.baseShieldProduction = shields;
		var worker = AddWorker(city, tiles[0]);
		city.SetItemBeingProduced(new UnitPrototype { shieldCost = unitCost });
		city.AddBuilding(new Building(new SaveBuilding { name = "Upkeep", maintenanceCost = 1 + deficit }, game));
		Assert.Equal(-deficit, player.CalculateGoldPerTurn());
		Assert.Equal(1 + shields, city.CurrentProductionYield().useful);
		DomesticAI.CoverUnexpectedLoss(player, game);
		Assert.Same(rescue ? collector : laborer, worker.citizenType);
		Assert.Same(rescue ? null : worker, tiles[0].personWorkingTile);
		Assert.Equal(rescue ? 2 - deficit : -deficit, player.CalculateGoldPerTurn());
		Assert.True(city.FoodGrowthPerTurn() >= 0);
	}

	[Fact]
	public void EmergencyCollectorCanChangeJobsWithoutWorseningAHungryTown() {
		var (game, city, tiles) = MakeCity();
		game.gameDifficulty.NumberOfCitizensBornContent = 3;
		var player = city.owner;
		player.isHuman = false;
		player.gold = player.luxuryRate = player.scienceRate = 0;
		player.taxRate = 10;
		var collector = new CitizenType { Taxes = 2 };
		game.citizenTypes.Add(collector);
		tiles[0].overlayTerrainType.baseFoodProduction = 1;
		var farmer = AddWorker(city, tiles[0]);
		var specialist = AddWorker(city);
		specialist.citizenType = entertainer;
		city.AddBuilding(new Building(new SaveBuilding { name = "Upkeep", maintenanceCost = 3 }, game));
		Assert.Equal(-2, player.CalculateGoldPerTurn());
		DomesticAI.CoverUnexpectedLoss(player, game);
		Assert.Equal(0, player.CalculateGoldPerTurn());
		Assert.Equal(-1, city.FoodGrowthPerTurn());
		Assert.Same(collector, specialist.citizenType);
		Assert.Same(farmer, tiles[0].personWorkingTile);
	}

	[Theory]
	[InlineData(4, true)]
	[InlineData(5, false)]
	public void EmergencyCollectorsCoverTheEntirePaymentOrReturnToTheirFields(int deficit, bool success) {
		var (game, city, tiles) = MakeCity();
		game.gameDifficulty.NumberOfCitizensBornContent = 3;
		var player = city.owner;
		player.isHuman = false;
		player.gold = 0;
		player.scienceRate = player.luxuryRate = 0;
		var collector = new CitizenType { Taxes = 2 };
		game.citizenTypes.Add(collector);
		tiles[0].overlayTerrainType.baseFoodProduction = 4;
		var farmer = AddWorker(city, tiles[0]);
		var first = AddWorker(city, tiles[1]);
		var second = AddWorker(city, tiles[2]);
		city.AddBuilding(new Building(new SaveBuilding { name = "Upkeep", maintenanceCost = 1 + deficit }, game));

		DomesticAI.SetResearchBudget(player, game, 0);

		Assert.Equal(success ? 0 : -deficit, player.CalculateGoldPerTurn());
		Assert.Same(tiles[0], farmer.tileWorked);
		Assert.Equal(0, city.FoodGrowthPerTurn());
		foreach (var (worker, tile) in new[] { (first, tiles[1]), (second, tiles[2]) }) {
			Assert.Same(success ? collector : laborer, worker.citizenType);
			Assert.Same(success ? Tile.NONE : tile, worker.tileWorked);
			Assert.Same(success ? null : worker, tile.personWorkingTile);
		}
	}

	[Fact]
	public void ExpensiveLuxurySpendingRequiresWidespreadUnrest() {
		var (game, city, tiles) = MakeCity();
		var player = city.owner;
		player.isHuman = false;
		player.scienceRate = 0;
		for (int i = 0; i < 2; i++) {
			var town = new City(tiles[i], player, "Neighbor", ID.FromString($"city-{i + 2}"));
			town.location.cityAtTile = town;
			player.cities.Add(town);
		}
		AddWorker(city, tiles[2]);
		player.luxuryRate = 2;
		player.taxRate = 8;
		Assert.True(PlayerAI.NeedsMoreLuxuries(player));
		player.luxuryRate = 3;
		player.taxRate = 7;
		Assert.False(PlayerAI.NeedsMoreLuxuries(player));
		AddWorker(player.cities[1], tiles[3]);
		Assert.True(PlayerAI.NeedsMoreLuxuries(player));
	}

	[Theory]
	[InlineData(0, true)]
	[InlineData(1, false)]
	public void RoutineLuxurySavingsPreserveGrowthEvenWithCashInTheBank(int food, bool cut) {
		var (game, city, tiles) = MakeCity();
		game.gameDifficulty.NumberOfCitizensBornContent = 1;
		var player = city.owner;
		player.isHuman = false;
		player.gold = 100;
		player.scienceRate = 0;
		player.luxuryRate = 1;
		player.taxRate = 9;
		tiles[0].overlayTerrainType.baseFoodProduction = 2;
		tiles[0].overlayTerrainType.baseCommerceProduction = 4;
		tiles[1].overlayTerrainType.baseFoodProduction = food;
		AddWorker(city, tiles[0]);
		var worker = AddWorker(city, tiles[1]);

		DomesticAI.TrimLuxuryBudget(player, game);

		Assert.Equal(cut ? 0 : 1, player.luxuryRate);
		Assert.Equal(cut ? 5 : 4, player.CalculateGoldPerTurn());
		Assert.Same(cut ? entertainer : laborer, worker.citizenType);
		Assert.Equal(food, city.FoodGrowthPerTurn());
		Assert.Equal(City.Mood.Happy, city.RecalculateCitizenMoods(game));
	}

	[Theory]
	[InlineData(false, 0, 5, true)]
	[InlineData(false, 0, 6, false)]
	[InlineData(false, 1, 5, false)]
	[InlineData(true, 0, 5, false)]
	public void LocalEntertainmentCanPayTheBillsWithoutLosingProduction(bool human, int shields, int upkeep, bool cut) {
		var (game, city, tiles) = MakeCity();
		game.gameDifficulty.NumberOfCitizensBornContent = 1;
		var player = city.owner;
		player.isHuman = human;
		player.gold = player.scienceRate = 0;
		player.luxuryRate = 1;
		player.taxRate = 9;
		tiles[0].overlayTerrainType.baseFoodProduction = 2;
		tiles[0].overlayTerrainType.baseCommerceProduction = 4;
		tiles[1].overlayTerrainType.baseShieldProduction = shields;
		var trader = AddWorker(city, tiles[0]);
		var worker = AddWorker(city, tiles[1]);
		city.AddBuilding(new Building(new SaveBuilding { name = "Upkeep", maintenanceCost = upkeep }, game));
		Assert.Equal(City.Mood.Happy, city.RecalculateCitizenMoods(game));
		Assert.Equal(4 - upkeep, player.CalculateGoldPerTurn());

		DomesticAI.SetResearchBudget(player, game, 0);

		Assert.Equal(cut ? 0 : 1, player.luxuryRate);
		Assert.Equal(10, player.taxRate + player.luxuryRate + player.scienceRate);
		Assert.Equal(cut ? 0 : 4 - upkeep, player.CalculateGoldPerTurn());
		Assert.Same(cut ? entertainer : laborer, worker.citizenType);
		Assert.Same(cut ? null : worker, tiles[1].personWorkingTile);
		Assert.Same(tiles[0], trader.tileWorked);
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
	public void QuickCivDoublesConsumptionAndPlansForUnassignedCitizens() {
		var (game, city, _) = MakeCity();
		city.owner.rules.FoodPerCitizen = 4;
		AddWorker(city);
		var second = AddWorker(city);
		Assert.Equal(8, city.FoodConsumedPerTurn());
		Assert.Equal(city.CurrentFoodYield() - 8, city.FoodGrowthPerTurn());
		Assert.Equal(12 + CityTileAssignmentAI.DesiredFoodSurplusPerTurn - city.CurrentFoodYield(),
			CityTileAssignmentAI.TargetTileFoodAmount(city, 3));
		second.isResisting = true;
		Assert.Equal(4, city.FoodConsumedPerTurn());
		city.foodStored = 0;
		city.HandleCityGrowth(game);
		Assert.Single(city.residents);
		Assert.Equal(0, city.ResisterCount());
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

	[Theory]
	[InlineData(true)]
	[InlineData(false)]
	public void GovernorCountsLuxuryIncomeFromTheLastAssignmentBeforeHiringEntertainers(bool human) {
		var (game, city, tiles) = MakeCity();
		city.owner.isHuman = human;
		city.owner.scienceRate = 0;
		city.owner.luxuryRate = 4;
		city.owner.taxRate = 6;
		tiles[0].overlayTerrainType.baseFoodProduction = 2;
		tiles[1].overlayTerrainType.baseCommerceProduction = 5;
		AddWorker(city);
		AddWorker(city);

		city.SetGovernor(game, GovernorFocus.Balanced);

		Assert.Equal(0, city.FoodGrowthPerTurn());
		Assert.NotNull(tiles[0].personWorkingTile);
		Assert.NotNull(tiles[1].personWorkingTile);
		Assert.Equal(City.Mood.Happy, city.RecalculateCitizenMoods(game));
	}

	[Fact]
	public void ManualCityKeepsItsFarmWhenTheNewResidentIsUnhappy() {
		var (game, city, tiles) = MakeCity();
		city.owner.isHuman = true;
		tiles[0].overlayTerrainType.baseFoodProduction = 2;
		tiles[1].overlayTerrainType.baseShieldProduction = 3;
		var farmer = AddWorker(city, tiles[0]);
		var worker = AddWorker(city);
		CityTileAssignmentAI.AssignNewCitizenToTile(game, worker);
		Assert.Same(tiles[0], farmer.tileWorked);
		Assert.Same(tiles[1], worker.tileWorked);
		Assert.Equal(City.Mood.Unhappy, city.RecalculateCitizenMoods(game));
	}

	[Theory]
	[InlineData(true)]
	[InlineData(false)]
	public void GovernorRestoresOrderWhenOneEntertainerIsNotEnough(bool human) {
		var (game, city, tiles) = MakeCity();
		city.owner.isHuman = human;
		city.Governor = GovernorFocus.Balanced;
		for (int i = 0; i < 4; ++i) {
			tiles[i].overlayTerrainType.baseFoodProduction = 2;
			AddWorker(city, tiles[i]);
		}
		tiles[4].overlayTerrainType.baseFoodProduction = 2;
		var last = AddWorker(city);
		CityTileAssignmentAI.AssignNewCitizenToTile(game, last, manageMoods: true, totalResidents: 5);
		Assert.Equal(City.Mood.Happy, city.RecalculateCitizenMoods(game));
		Assert.Equal(2, city.residents.FindAll(r => r.citizenType == entertainer).Count);
		Assert.Equal(3, tiles.FindAll(t => t.personWorkingTile != null).Count);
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
