using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using C7Engine;
using C7GameData;
using C7GameData.Save;
using EngineTests.Utils;
using Xunit;

namespace EngineTests.GameData;

// The great wonders' flags (WonderEffects) and the Conquests specialists,
// the policeman and the civil engineer.
public class WonderEffectsTest : IClassFixture<SaveGameFixture>, System.IDisposable {
	private readonly C7GameData.GameData gameData;
	private readonly Player human;
	private readonly List<Player> rivals;

	public WonderEffectsTest(SaveGameFixture fixture) {
		EngineStorage.animationsEnabled = false;
		gameData = fixture.saveGame.Clone().ToGameData(fixture.behaviors);
		EngineStorage.InitializeGameDataForTests(gameData);
		EngineStorage.messagesToUI.Clear();
		human = gameData.players.First(p => p.isHuman);
		rivals = gameData.players.Where(p => !p.isHuman && !p.isBarbarians).ToList();
	}

	public void Dispose() {
		EngineStorage.messagesToUI.Clear();
	}

	[Theory]
	[InlineData("The Pyramids", true)]
	[InlineData("Heroic Epic", true)]
	[InlineData("Barracks", false)]
	public void CompletionNoticeOnlyForConstructedWonders(string name, bool celebrate) {
		var city = Found(human, "Memphis");
		var building = Named(name);
		city.SetItemBeingProduced(building);
		city.SetStoredShields(human.ShieldCost(building));
		city.HandleCityProduction(gameData);
		var notices = EngineStorage.messagesToUI.OfType<MsgWonderCompleted>();
		if (!celebrate) {
			Assert.Empty(notices);
			return;
		}
		var notice = Assert.Single(notices);
		Assert.Equal(city.name, notice.cityName);
		Assert.Same(building, notice.building);
		Assert.Equal(human.id, notice.controllerId);
		Assert.Same(city.location, notice.location);
	}

	private Building Named(string name) => gameData.Buildings.Find(b => b.name == name);
	private Tech TechNamed(string name) => gameData.techs.Find(t => t.Name == name);
	private CitizenType Specialist(string name) => gameData.citizenTypes.Find(c => c.SingularName == name);

	private City Found(Player owner, string name, int size = 1) {
		Tile tile = gameData.map.tiles.Where(t => t.IsLand() && t.IsAllowCities() && !t.HasCity() && t.unitsOnTile.Count == 0
			&& t.GetTilesWithinRankDistance(2).All(n => Tile.IsTileValid(n) && n.IsLand() && !n.HasCity() && n.unitsOnTile.Count == 0))
			.First(t => gameData.cities.All(c => c.location.DistanceTo(t) >= 6));
		City city = CityInteractions.BuildCity(tile, owner, name);
		while (city.residents.Count < size) {
			city.residents.Add(new CityResident { nationality = owner.civilization, city = city, citizenType = city.residents[0].citizenType });
		}
		return city;
	}

	[Theory]
	[InlineData(false, 0, 1)]
	[InlineData(true, 0, 2)]
	[InlineData(false, 2, 3)]
	[InlineData(true, 2, 4)]
	public void HarborFoodDoesNotStackWithFreshWater(bool lake, int fish, int before) {
		human.government = gameData.governments.Single(g => g.name == "Republic");
		var city = Found(human, "Port");
		var water = gameData.map.tiles.First(t => t.overlayTerrainType.Key == "coast" && !t.HasPollution());
		water.isFreshWater = lake;
		water.Resource = new Resource { FoodBonus = fish };
		Assert.Equal(before, water.FoodYield(city).yield);
		var harbor = Named("Harbor");
		Assert.Equal(2 + fish, water.FoodWithBuilding(city, harbor));
		city.AddBuilding(harbor);
		Assert.Equal(2 + fish, water.FoodYield(city).yield);
	}

	[Fact]
	public void TheRulesComeFromTheEditor() {
		Assert.Equal(Named("Temple"), Named("The Oracle").greatWonderProperties.buildingWithDoubledHappiness);
		Assert.Equal("Ancient Cavalry", Named("The Statue of Zeus").unitProduced.name);
		Assert.Equal(5, Named("The Statue of Zeus").unitFrequency);
		Assert.Equal("Crusader", Named("Knights Templar").unitProduced.name);
		Assert.Equal(1, Specialist("Policeman").Corruption);
		Assert.Equal(2, Specialist("Civil Engineer").Construction);
	}

	[Fact]
	public void TheOracleDoublesTemples() {
		City city = Found(human, "Templeton", size: 10);
		city.AddBuilding(Named("Temple"));
		int Unhappy() {
			city.RecalculateCitizenMoods(gameData);
			return city.residents.Count(r => r.mood == CityResident.Mood.Unhappy);
		}
		int withTemple = Unhappy();
		Assert.True(withTemple >= 1);

		Found(human, "Delphi").AddBuilding(Named("The Oracle"));

		Assert.Equal(withTemple - 1, Unhappy());
	}

	[Fact]
	public void TheGreatWallDoublesStrengthAgainstBarbarians() {
		City city = Found(human, "Wallburg");
		Player barbarians = gameData.players.First(p => p.isBarbarians);
		UnitPrototype warrior = gameData.unitPrototypes.Find(u => u.name == "Warrior");
		MapUnit ours = gameData.SpawnUnit(human, warrior, city.location);
		Tile next = city.location.neighbors.Values.First(t => t.IsLand());
		MapUnit barbarian = gameData.SpawnUnit(barbarians, warrior, next);
		MapUnit rival = gameData.SpawnUnit(rivals[0], warrior, next);

		Assert.DoesNotContain(WonderEffects.VersusBarbariansBonus, ours.ListStrengthBonusesVersus(barbarian, CombatRole.Attack, null));

		Building wall = Named("The Great Wall");
		city.AddBuilding(wall);
		Assert.Contains(WonderEffects.VersusBarbariansBonus, ours.ListStrengthBonusesVersus(barbarian, CombatRole.Attack, null));
		Assert.Contains(WonderEffects.VersusBarbariansBonus, ours.ListStrengthBonusesVersus(barbarian, CombatRole.Defense, null));
		Assert.DoesNotContain(WonderEffects.VersusBarbariansBonus, ours.ListStrengthBonusesVersus(rival, CombatRole.Attack, null));
		Assert.DoesNotContain(WonderEffects.VersusBarbariansBonus, barbarian.ListStrengthBonusesVersus(ours, CombatRole.Defense, null));

		// Not once the wall is obsolete.
		human.knownTechs.Add(wall.renderedObsoleteBy.id);
		Assert.DoesNotContain(WonderEffects.VersusBarbariansBonus, ours.ListStrengthBonusesVersus(barbarian, CombatRole.Attack, null));
	}

	[Fact]
	public void TheColossusAddsTradeToSquaresThatHaveSome() {
		City city = Found(human, "Rhodes");
		Tile poor = city.GetWorkableTiles().FirstOrDefault(t => t.CommerceYield(city).yield == 0);
		int center = city.location.CommerceYield(city).yield;
		Assert.True(center >= 1);

		city.AddBuilding(Named("The Colossus"));

		Assert.Equal(center + 1, city.location.CommerceYield(city).yield);
		if (poor != null) {
			Assert.Equal(0, poor.CommerceYield(city).yield);
		}
		// Only in the wonder's city.
		Assert.False(WonderEffects.IncreasesTileTrade(Found(human, "Elsewhere")));
	}

	[Fact]
	public void SmithsTradingCompanyPaysForTradeInstallations() {
		City city = Found(human, "Glasgow");
		Building market = Named("Marketplace");
		Building temple = Named("Temple");
		city.AddBuilding(market);
		city.AddBuilding(temple);
		Assert.Equal(market.maintenanceCost + temple.maintenanceCost, city.MaintenanceCostsRaw());

		Found(human, "Kirkcaldy").AddBuilding(Named("Smith's Trading Company"));

		Assert.Equal(0, city.MaintenanceOf(market));
		Assert.Equal(temple.maintenanceCost, city.MaintenanceCostsRaw());
		Assert.Equal(0, city.MaintenanceOf(Named("Harbor")));
		Assert.Equal(0, city.MaintenanceOf(Named("Bank")));
	}

	[Fact]
	public void LongevityGrowsCitiesByTwo() {
		City city = Found(human, "Methuselah");
		void Grow() {
			city.foodStored = city.FoodNeededToGrow() + 100;
			city.HandleCityGrowth(gameData);
		}
		Grow();
		Assert.Equal(2, city.residents.Count);

		Found(human, "Elixir").AddBuilding(Named("Longevity"));
		Grow();
		Assert.Equal(4, city.residents.Count);
	}

	[Fact]
	public void TheTheoryOfEvolutionGivesTwoAdvances() {
		City city = Found(human, "Galapagos");
		int known = human.knownTechs.Count;
		Building evolution = Named("Theory of Evolution");

		city.AddBuilding(evolution);
		WonderEffects.OnWonderBuilt(gameData, city, evolution);

		Assert.Equal(known + 2, human.knownTechs.Count);
	}

	[Fact]
	public void TheGreatLibraryGivesAdvancesTwoKnownCivsHave() {
		City city = Found(human, "Alexandria");
		city.AddBuilding(Named("The Great Library"));
		Tech tech = human.GetAvailableTechsToResearch(gameData.techs).First();
		rivals[0].knownTechs.Add(tech.id);
		rivals[1].knownTechs.Add(tech.id);

		// Civs we haven't met don't count.
		WonderEffects.GreatLibrary(gameData, human);
		Assert.DoesNotContain(tech.id, human.knownTechs);

		human.EnsureRelationshipExists(rivals[0]);
		WonderEffects.GreatLibrary(gameData, human);
		Assert.DoesNotContain(tech.id, human.knownTechs);

		human.EnsureRelationshipExists(rivals[1]);
		WonderEffects.GreatLibrary(gameData, human);
		Assert.Contains(tech.id, human.knownTechs);
	}

	[Fact]
	public void OldWondersDrawTourists() {
		Assert.Equal(0, WonderEffects.TouristCommerceForAge(999));
		Assert.Equal(2, WonderEffects.TouristCommerceForAge(1000));
		Assert.Equal(4, WonderEffects.TouristCommerceForAge(1501));
		Assert.Equal(8, WonderEffects.TouristCommerceForAge(2000));
		Assert.Equal(14, WonderEffects.TouristCommerceForAge(3000));

		City city = Found(human, "Giza");
		city.AddBuilding(Named("The Pyramids"));
		CityBuilding pyramids = city.constructed_buildings.Last();
		// A building remembers the year it was built.
		Assert.Equal(City.CurrentYear(), pyramids.year);
		Assert.Equal(0, WonderEffects.TouristCommerce(city));

		pyramids.year = City.CurrentYear() - 1200;
		Assert.Equal(2, WonderEffects.TouristCommerce(city));
		// A temple is no attraction.
		city.AddBuilding(Named("Temple"));
		city.constructed_buildings.Last().year = City.CurrentYear() - 3000;
		Assert.Equal(2, WonderEffects.TouristCommerce(city));
	}

	[Fact]
	public async Task FirstUnitTakesAFullCycleAfterCompletion() {
		City city = Found(human, "Antioch");
		Building templar = Named("Knights Templar");
		city.SetItemBeingProduced(templar);
		city.SetStoredShields(human.ShieldCost(templar));
		gameData.turn = 7;
		for (int elapsed = 0; elapsed <= 2 * templar.unitFrequency; elapsed++) {
			await CityTurn.Play(city, gameData, C7GameData.GameData.rng);
			Assert.Equal(elapsed / templar.unitFrequency, human.units.Count(u => u.unitType == templar.unitProduced));
			gameData.turn++;
		}
	}

	[Fact]
	public void ZeusWaitsForIvoryOnlyWhenTheUnitIsDue() {
		City city = Found(human, "Olympia");
		Building zeus = Named("The Statue of Zeus");
		city.AddBuilding(zeus);
		Assert.NotEmpty(zeus.requiredResources);
		for (int i = 1; i <= 7; i++) {
			WonderEffects.ProduceUnits(gameData, city, []);
			Assert.Equal(System.Math.Min(i, 4), city.unitProductionTurns[zeus]);
		}
		Assert.DoesNotContain(human.units, u => u.unitType == zeus.unitProduced);
		WonderEffects.ProduceUnits(gameData, city, zeus.requiredResources.ToHashSet());
		Assert.Single(human.units, u => u.unitType == zeus.unitProduced);
		Assert.Equal(0, city.unitProductionTurns[zeus]);
	}

	[Fact]
	public void ObsoleteWondersStopCounting() {
		City city = Found(human, "Olympia");
		Building zeus = Named("The Statue of Zeus");
		city.AddBuilding(zeus);
		WonderEffects.ProduceUnits(gameData, city, []);
		human.knownTechs.Add(zeus.renderedObsoleteBy.id);
		for (int i = 0; i < zeus.unitFrequency; i++)
			WonderEffects.ProduceUnits(gameData, city, zeus.requiredResources.ToHashSet());
		Assert.Equal(1, city.unitProductionTurns[zeus]);
		Assert.DoesNotContain(human.units, u => u.unitType == zeus.unitProduced);
	}

	[Fact]
	public void ARebuiltWonderGoesOnFromTheSameCount() {
		City city = Found(human, "Olympia");
		Building zeus = Named("The Statue of Zeus");
		city.AddBuilding(zeus);
		for (int i = 0; i < 3; i++) WonderEffects.ProduceUnits(gameData, city, []);
		city.RemoveBuilding(city.constructed_buildings.Last());
		WonderEffects.ProduceUnits(gameData, city, []);

		// The count of a lost building is saved too.
		var loaded = SaveGame.FromGameData(gameData).Clone().ToGameData(gameData.luaBehaviorEngine);
		EngineStorage.InitializeGameDataForTests(loaded);
		var olympia = loaded.cities.Single(c => c.id == city.id);
		zeus = loaded.Buildings.Single(b => b.name == zeus.name);
		Assert.Equal(3, olympia.unitProductionTurns[zeus]);
		olympia.AddBuilding(zeus);
		WonderEffects.ProduceUnits(loaded, olympia, zeus.requiredResources.ToHashSet());
		Assert.DoesNotContain(olympia.owner.units, u => u.unitType == zeus.unitProduced);
		WonderEffects.ProduceUnits(loaded, olympia, zeus.requiredResources.ToHashSet());
		Assert.Single(olympia.owner.units, u => u.unitType == zeus.unitProduced);
	}

	[Fact]
	public void OldSavesStartAtZero() {
		var save = SaveGame.LoadFromJSON("""{"cities":[{"buildings":[{"building":"Knights Templar"}]}]}""");
		Assert.Empty(Assert.Single(save.Cities).unitProductionTurns);
	}

	[Fact]
	public void UnitProductionContinuesAfterLoading() {
		City city = Found(human, "Olympia");
		Building zeus = Named("The Statue of Zeus");
		city.AddBuilding(zeus);
		for (int i = 1; i < zeus.unitFrequency; i++) WonderEffects.ProduceUnits(gameData, city, []);

		var loaded = SaveGame.FromGameData(gameData).Clone().ToGameData(gameData.luaBehaviorEngine);
		EngineStorage.InitializeGameDataForTests(loaded);
		var olympia = loaded.cities.Single(c => c.id == city.id);
		var statue = olympia.constructed_buildings.Single(cb => cb.building.name == zeus.name);
		Assert.Equal(4, olympia.unitProductionTurns[statue.building]);
		WonderEffects.ProduceUnits(loaded, olympia, statue.building.requiredResources.ToHashSet());
		Assert.Single(olympia.owner.units, u => u.unitType == statue.building.unitProduced);
	}

	[Fact]
	public void SecretPoliceHQOnlyReducesCorruptionWhileActive() {
		Found(human, "Capital");
		City city = Found(human, "HQ");
		Building hq = Named("Secret Police HQ");
		human.government = gameData.governments.First(g => g.corruptionType == Government.CorruptionType.Rampant);
		float baseline = human.GetAdjustedOptimalCityNumber(gameData);
		city.AddBuilding(hq);
		human.DoCorruptionCalculations(gameData);
		Assert.Equal(baseline, human.GetAdjustedOptimalCityNumber(gameData));
		Assert.DoesNotContain(city, human.citiesWithCorruptionWonders);

		human.government = hq.requiredGovernment;
		human.DoCorruptionCalculations(gameData);
		Assert.Contains(city, human.citiesWithCorruptionWonders);
		Assert.True(city.corruption <= .2f);
		float withHQ = human.GetAdjustedOptimalCityNumber(gameData);

		hq.renderedObsoleteBy = gameData.techs.First();
		human.knownTechs.Add(hq.renderedObsoleteBy.id);
		human.DoCorruptionCalculations(gameData);
		Assert.DoesNotContain(city, human.citiesWithCorruptionWonders);
		Assert.True(city.corruption > .2f);
		float bonus = 3f * (gameData.map.optimalNumberOfCities * gameData.gameDifficulty.PercentageOfOptimalCities / 100);
		Assert.Equal(bonus, withHQ - human.GetAdjustedOptimalCityNumber(gameData), 4);
	}

	[Fact]
	public void PreviewOfSecondPalaceMatchesConstructionWithoutChangingTheEmpire() {
		Found(human, "Capital");
		City city = Found(human, "Outpost");
		Building palace = Named("Forbidden Palace");
		human.government = gameData.governments.First(g => g.corruptionType == Government.CorruptionType.Nuisance);
		human.scienceRate = human.luxuryRate = 0;
		human.taxRate = 10;
		human.DoCorruptionCalculations(gameData);
		city.rankIndex = 100;
		city.CalculateCorruption(gameData);
		var before = city.CurrentCommerceYieldRaw();
		int shields = city.CurrentProductionYield().useful;
		var projected = city.ExtraOutput(palace);
		Assert.True(projected.taxes > 0);
		Assert.DoesNotContain(city, human.citiesWithCorruptionWonders);
		Assert.Equal(before, city.CurrentCommerceYieldRaw());

		city.AddBuilding(palace);
		human.DoCorruptionCalculations(gameData);
		city.rankIndex = 100;
		city.CalculateCorruption(gameData);
		Assert.Equal(city.CurrentCommerceYieldRaw().taxes - before.taxes, projected.taxes);
		Assert.Equal(city.CurrentProductionYield().useful - shields, projected.shields);
		Assert.Equal((0, 0, 0), city.ExtraOutput(palace));
	}

	[Fact]
	public void CourthouseAndForbiddenPalaceLimitLossesToATenth() {
		Found(human, "Capital");
		City city = Found(human, "Outpost");
		city.AddBuilding(Named("Forbidden Palace"));
		city.AddBuilding(Named("Courthouse"));
		city.rankIndex = 1000;
		city.CalculateCorruption(gameData);
		Assert.Equal(.1f, city.waste, 5);
		Assert.Equal(.1f, city.corruption, 5);
	}

	[Fact]
	public void PoliceReduceLossesBeforeTheCapAndOffDisablesRankLosses() {
		Found(human, "Capital");
		City city = Found(human, "Outpost");
		human.government = gameData.governments.First(g => g.corruptionType == Government.CorruptionType.Rampant);
		human.DoCorruptionCalculations(gameData);
		city.rankIndex = 1000;
		city.CalculateCorruption(gameData);
		Assert.Equal(.9f, city.corruption);
		int shields = city.CurrentProductionYield().corrupt;
		int commerce = city.CurrentCommerceYield().corrupted;
		city.residents.Add(new CityResident { nationality = human.civilization, city = city, citizenType = Specialist("Policeman") });
		Assert.Equal(shields, city.CurrentProductionYield().corrupt);
		Assert.Equal(commerce, city.CurrentCommerceYield().corrupted);

		human.government.corruptionType = Government.CorruptionType.Off;
		city.CalculateCorruption(gameData);
		Assert.Equal(0, city.corruption);
		Assert.Equal(0, city.waste);
	}

	[Fact]
	public void PolicemenMakeCorruptShieldsAndCommerceUseful() {
		City city = Found(human, "Precinct", size: 1);
		city.waste = 0.5f;
		city.corruption = 0.5f;
		CorruptableValue shields = city.CurrentProductionYield();
		int commerce = city.CurrentCommerceYield().corrupted;
		Assert.True(shields.corrupt >= 1);
		Assert.True(commerce >= 1);

		city.residents.Add(new CityResident { nationality = human.civilization, city = city, citizenType = Specialist("Policeman") });

		Assert.Equal(shields.corrupt - 1, city.CurrentProductionYield().corrupt);
		Assert.Equal(commerce - 1, city.CurrentCommerceYield().corrupted);
	}

	[Fact]
	public void ContinentWonderCoversExistingImprovementsUntilLost() {
		City source = Found(human, "Capital");
		City town = Found(human, "Port");
		town.location.continent = source.location.continent;
		Building temple = Named("Temple");
		town.AddBuilding(temple);
		var original = town.constructed_buildings.Single();
		Assert.True(temple.maintenanceCost > 0);
		var wonder = Named("The Pyramids");
		wonder.greatWonderProperties.buildingGainedInEveryCityOnContinent = temple;
		source.AddBuilding(wonder);

		Assert.Same(original, town.GetBuildings().Single());
		Assert.Equal(0, town.MaintenanceOf(temple));
		Assert.Equal(0, town.GetPerBuildingYields().Single().commerce);
		Assert.Equal(0, town.MaintenanceCostsRaw());
		town.location.continent++;
		Assert.Equal(temple.maintenanceCost, town.MaintenanceCostsRaw());
		town.location.continent--;
		source.RemoveBuilding(source.constructed_buildings.Single(cb => cb.building == wonder));
		Assert.Equal(temple.maintenanceCost, town.MaintenanceCostsRaw());
		Assert.Same(original, town.GetBuildings().Single());
	}

	[Fact]
	public void FreeLocalBuildingsApplyOnceAndStopWhenTheirWonderExpires() {
		City source = Found(human, "Capital");
		City town = Found(human, "Port");
		human.scienceRate = 10;
		int research = town.CurrentCommerceYieldRaw().beakers;
		Assert.True(research > 0);
		var library = Named("Library");
		library.researchBonus = 1;
		var wonder = Named("The Pyramids");
		wonder.greatWonderProperties.buildingGainedInEveryCity = library;
		wonder.renderedObsoleteBy = TechNamed("Flight");
		source.AddBuilding(wonder);
		Assert.Equal(research * 2, town.CurrentCommerceYieldRaw().beakers);
		Assert.Equal(0, town.MaintenanceCosts());
		town.AddBuilding(library);
		Assert.Equal(research * 2, town.CurrentCommerceYieldRaw().beakers);
		Assert.Equal(0, town.MaintenanceCosts());
		human.knownTechs.Add(wonder.renderedObsoleteBy.id);
		Assert.Equal(library.maintenanceCost, town.MaintenanceCosts());
		town.RemoveBuilding(town.constructed_buildings.Single());
		Assert.Equal(research, town.CurrentCommerceYieldRaw().beakers);
	}

	[Fact]
	public void BarracksTrainRepairAndUpgradeOnlyWhileActive() {
		City city = Found(human, "Fort");
		var barracks = Named("Barracks");
		barracks.requiredGovernment = gameData.governments.Single(g => g.name == "Republic");
		barracks.renderedObsoleteBy = TechNamed("Flight");
		city.AddBuilding(barracks);
		void Check(bool active) {
			city.AddUnit(gameData.unitPrototypes.Single(u => u.name == "Warrior"), gameData);
			var unit = human.units.Last();
			Assert.Equal(active, unit.experienceLevel != gameData.defaultExperienceLevel);
			Assert.Equal(active, UnitUpgrade.HasUpgradeBuilding(city, unit));
			Assert.Equal(active ? unit.maxHitPoints : gameData.healRateInCity, unit.HealRateAt(city.location));
		}

		human.government = gameData.governments.Single(g => g.name == "Despotism");
		Check(false);
		human.government = barracks.requiredGovernment;
		Check(true);
		human.knownTechs.Add(barracks.renderedObsoleteBy.id);
		Check(false);
		Assert.Contains(city.GetBuildings(), cb => cb.building == barracks);
	}

	[Fact]
	public void InactiveFacilitiesStopServingAircraftAndPolluting() {
		City city = Found(human, "Airfield");
		var airport = Named("Airport");
		airport.airPower = 8;
		airport.pollution = 3;
		airport.renderedObsoleteBy = TechNamed("Robotics");
		city.AddBuilding(airport);
		Assert.True(MapUnit.HasAirport(city));
		Assert.Equal(10, C7Engine.AI.UnitAI.AirAI.AirRisk(rivals[0], city.location));
		Assert.Equal(3, CityPollution.Points(city, gameData.rules));
		human.knownTechs.Add(airport.renderedObsoleteBy.id);
		Assert.False(MapUnit.HasAirport(city));
		Assert.Equal(0, C7Engine.AI.UnitAI.AirAI.AirRisk(rivals[0], city.location));
		Assert.Equal(0, CityPollution.Points(city, gameData.rules));
	}

	[Fact]
	public void ObsoleteBuildingsStayInInventoryWithoutEconomicEffects() {
		// Despotism can cancel the extra food on a two-food tile.
		human.government = gameData.governments.Single(g => g.name == "Republic");
		City city = Found(human, "Port");
		var granary = Named("Granary");
		granary.renderedObsoleteBy = TechNamed("Flight");
		granary.tileModifier = y => {
			if (y.type == Tile.YieldType.Food) y.bonus++;
		};
		int before = city.CurrentFoodYield();
		city.AddBuilding(granary);
		Assert.True(city.HasGranary());
		Assert.True(city.CurrentFoodYield() > before);
		Assert.True(city.MaintenanceCosts() > 0);
		human.knownTechs.Add(granary.renderedObsoleteBy.id);
		Assert.False(city.HasGranary());
		Assert.Equal(before, city.CurrentFoodYield());
		Assert.Equal(0, city.MaintenanceCosts());
		Assert.Contains(city.GetBuildings(), cb => cb.building == granary);
	}

	private static double BuildingDefense(City city) {
		var game = EngineStorage.gameData;
		double size = city.SizeLevel() switch { 1 => game.cityLevel1DefenseBonus.amount, 2 => game.cityLevel2DefenseBonus.amount, _ => game.cityLevel3DefenseBonus.amount };
		return city.GetDefenseBonuses().Sum(b => b.amount) - size;
	}

	[Fact]
	public void OnlyTheStrongestDefensiveBuildingCounts() {
		City town = Found(human, "Fort");
		town.AddBuilding(Named("Civil Defense"));
		Assert.Equal(0.5, BuildingDefense(town), 6);
		town.AddBuilding(Named("Walls"));
		Assert.Equal(0.5, BuildingDefense(town), 6);
	}

	[Fact]
	public void DoubleCityDefensesDoublesWallsInEveryTownOfTheOwner() {
		Building wonder = Named("The Pyramids");
		wonder.wonderFlags.Add(SaveBuilding.WonderFlag.DoubleCityDefenses);
		// As with Krak des Chevaliers, a wonder that is a wall itself keeps
		// working for the empire when its own city outgrows walls.
		wonder.onlyUsefulInTowns = true;
		City source = Found(human, "Source", 7);
		City town = Found(human, "Walled");
		City bare = Found(human, "Bare");
		City shelter = Found(human, "Shelter");
		City grown = Found(human, "Grown", 7);
		City foreign = Found(rivals[0], "Foreign");
		foreach (City city in new[] { town, grown, foreign }) city.AddBuilding(Named("Walls"));
		shelter.AddBuilding(Named("Civil Defense"));
		Assert.Equal(0.5, BuildingDefense(town), 6);

		source.AddBuilding(wonder);

		Assert.Equal(1.0, BuildingDefense(town), 6);
		Assert.Equal(0, BuildingDefense(bare), 6);
		Assert.Equal(0.5, BuildingDefense(shelter), 6);
		Assert.Equal(0, BuildingDefense(grown), 6);
		Assert.Equal(0.5, BuildingDefense(foreign), 6);

		wonder.renderedObsoleteBy = TechNamed("Bronze Working");
		human.knownTechs.Add(wonder.renderedObsoleteBy.id);
		Assert.Equal(0.5, BuildingDefense(town), 6);
	}

	[Fact]
	public void CivilEngineersBuildBuildingsButNotUnits() {
		City city = Found(human, "Works");
		city.SetItemBeingProduced(gameData.unitPrototypes.Find(u => u.name == "Warrior"));
		int forUnits = city.CurrentProductionYield().useful;
		city.SetItemBeingProduced(Named("Temple"));
		int forBuildings = city.CurrentProductionYield().useful;
		Assert.Equal(forUnits, forBuildings);

		city.residents.Add(new CityResident { nationality = human.civilization, city = city, citizenType = Specialist("Civil Engineer") });

		Assert.Equal(forBuildings + 2, city.CurrentProductionYield().useful);
		var building = city.itemBeingProduced;
		var unit = gameData.unitPrototypes.Find(u => u.name == "Warrior");
		int buildingTurns = city.TurnsToProduce(building);
		int unitTurns = city.TurnsToProduce(unit);
		city.SetItemBeingProduced(gameData.unitPrototypes.Find(u => u.name == "Warrior"));
		Assert.Equal(forUnits, city.CurrentProductionYield().useful);
		Assert.Equal(buildingTurns, city.TurnsToProduce(building));
		Assert.Equal(unitTurns, city.TurnsToProduce(unit));
	}
}
