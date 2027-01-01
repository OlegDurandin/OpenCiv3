using System;
using System.Linq;
using C7Engine;
using C7GameData;
using EngineTests.Utils;
using Xunit;

namespace EngineTests.GameData;

// Corruption in Conquests is computed in whole units. The numbers come from
// real Conquests saves, see doc/civ3-compatibility-audit.ru.md.
public class CorruptionTest : IClassFixture<SaveGameFixture> {
	private readonly C7GameData.GameData gameData;
	private readonly Player human;

	public CorruptionTest(SaveGameFixture fixture) {
		EngineStorage.animationsEnabled = false;
		EngineStorage.messagesToUI.Clear();
		gameData = fixture.saveGame.Clone().ToGameData(fixture.behaviors);
		EngineStorage.InitializeGameDataForTests(gameData);
		human = gameData.players.First(p => p.isHuman);
	}

	private City Found(string name, int minDistance) {
		Tile start = human.units[0].location;
		Tile tile = start.GetTilesWithinRankDistance(minDistance + 8)
			.Where(t => t.RankDistanceTo(start) >= minDistance && t.IsLand() && t.IsAllowCities() && t.unitsOnTile.Count == 0
				&& !t.HasCity() && t.neighbors.Values.All(n => !n.HasCity()))
			.OrderBy(t => t.RankDistanceTo(start)).First();
		return CityInteractions.BuildCity(tile, human, name);
	}

	private void Rule(Government.CorruptionType type) =>
		human.government = gameData.governments.First(g => g.corruptionType == type);

	// Napoleonic Europe sets the Corruption Modifier to 95%.
	[Theory]
	[InlineData(15, .2632f, 95, 3)] // Edinburgh
	[InlineData(12, .0458f, 95, 0)] // Portsmouth
	[InlineData(23, .2317f, 95, 4)] // Lyons
	[InlineData(15, .2632f, 100, 4)]
	[InlineData(15, .2632f, 0, 0)]
	public void DifficultyScalesTheWholeUnitsLost(int gross, float rate, int percent, int loss) {
		Assert.Equal(loss, CorruptableValue.After(gross, CorruptableValue.Loss(gross, rate), percent, 0, 9).corrupt);
	}

	[Fact]
	public void PoliceRecoverUnitsBeforeTheDifficultyModifier() {
		Assert.Equal(1, CorruptableValue.After(12, 3, 50, 1, 9).corrupt);
		Assert.Equal(0, CorruptableValue.After(12, 3, 50, 4, 9).corrupt);
	}

	[Fact]
	public void OddRankProductRoundsUpBeforeCombiningWithDistance() {
		var factor = new City.CorruptionFactor(4, 47, 3, 20);
		Assert.Equal(0, CorruptableValue.Loss(3, factor.Rate));
		Assert.Equal(1, factor.Loss(3));
	}

	[Theory]
	[InlineData(13, 95, 0, 9, 11)] // Dnepropetrovsk
	[InlineData(10, 95, 0, 9, 9)]
	[InlineData(7, 95, 0, 9, 6)]   // Sevastopol
	[InlineData(10, 100, 1, 9, 9)] // the policeman works on what is over the limit
	[InlineData(10, 100, 5, 9, 7)]
	[InlineData(1, 100, 0, 9, 0)]
	[InlineData(10, 100, 50, 9, 0)]
	public void TheMaximumLimitsTheWholeUnitsLost(int gross, int percent, int police, int tenths, int loss) {
		var result = CorruptableValue.After(gross, CorruptableValue.Loss(gross, 1.2f), percent, police, tenths);
		Assert.Equal(loss, result.corrupt);
		Assert.Equal(gross - loss, result.useful);
	}

	[Theory]
	[InlineData(Government.CorruptionType.Minimal, .75f)]
	[InlineData(Government.CorruptionType.Nuisance, 1f)]
	[InlineData(Government.CorruptionType.Rampant, 1.5f)]
	public void DistanceDropsTheFractionAfterEachFactor(Government.CorruptionType type, float factor) {
		City capital = Found("Capital", 0);
		Rule(type);
		gameData.gameDifficulty.CorruptionPercentage = 100;
		foreach (int away in new[] { 5, 9 }) {
			City city = Found("Outpost " + away, away);
			human.DoCorruptionCalculations(gameData);
			int d = city.location.RankDistanceTo(capital.location);
			double counted = Math.Floor(1.25 * Math.Floor(factor * d));
			float max = (gameData.map.numTilesWide + gameData.map.numTilesTall) / 4;
			float rank = city.rankIndex / (2f * human.GetAdjustedOptimalCityNumber(gameData));
			Assert.False(gameData.GetTradeNetwork().ConnectedToCapital(human, city));
			Assert.Equal(Math.Min(.9f, (float)Math.Min(counted, max) / max + rank), city.corruption, 4);
		}
	}

	[Fact]
	public void RemovingAnExtraPalaceRestoresTheOriginalLossesAcrossTheEmpire() {
		var capital = Found("Capital", 0);
		var center = Found("Second palace", 8);
		var neighbor = Found("Frontier", 11);
		Rule(Government.CorruptionType.Nuisance);
		human.DoCorruptionCalculations(gameData);
		var before = (center.corruption, neighbor.corruption);
		var palace = gameData.Buildings.Single(b => b.name == "Forbidden Palace");
		center.AddBuilding(palace);
		human.DoCorruptionCalculations(gameData);
		Assert.Contains(center, human.citiesWithCorruptionWonders);
		Assert.True(center.corruption < before.Item1);
		center.RemoveBuilding(center.constructed_buildings.Single(b => b.building == palace));
		Assert.Same(capital, Assert.Single(human.citiesWithCorruptionWonders));
		Assert.Equal(before, (center.corruption, neighbor.corruption));
	}

	[Fact]
	public void AcquiringAnAdvanceRetiresASecondPalaceImmediately() {
		Found("Capital", 0);
		var center = Found("Second palace", 9);
		var neighbor = Found("Frontier", 12);
		Rule(Government.CorruptionType.Nuisance);
		human.DoCorruptionCalculations(gameData);
		var baseline = (center.corruption, neighbor.waste);
		var palace = gameData.Buildings.Single(b => b.name == "Forbidden Palace");
		var tech = gameData.techs.First(t => !t.IsFutureTech && !t.RevealsWorldMap && !human.knownTechs.Contains(t.id));
		palace.renderedObsoleteBy = tech;
		center.AddBuilding(palace);
		Assert.Contains(center, human.citiesWithCorruptionWonders);
		Assert.True(center.corruption < baseline.corruption);
		human.AcquireTechs(gameData, [tech]);
		Assert.DoesNotContain(center, human.citiesWithCorruptionWonders);
		Assert.Equal(baseline, (center.corruption, neighbor.waste));
	}

	[Fact]
	public void FreeCourthousesChangeLossesWithoutStackingWithRealOnes() {
		var capital = Found("Capital", 0);
		var town = Found("Town", 8);
		var frontier = Found("Frontier", 11);
		Rule(Government.CorruptionType.Problematic);
		human.DoCorruptionCalculations(gameData);
		var baseline = (town.corruption, frontier.waste);
		var courthouse = gameData.Buildings.Single(b => b.name == "Courthouse");
		var wonder = gameData.Buildings.First(b => b.IsGreatWonder() && b.IsActiveFor(human));
		wonder.greatWonderProperties.buildingGainedInEveryCity = courthouse;
		town.AddBuilding(courthouse);
		float reduced = town.corruption;
		Assert.True(reduced < baseline.corruption);
		capital.AddBuilding(wonder);
		Assert.True(frontier.waste < baseline.waste);
		Assert.Equal(reduced, town.corruption);
		capital.RemoveBuilding(capital.constructed_buildings.Single(b => b.building == wonder));
		Assert.Equal(baseline.waste, frontier.waste);
		Assert.Equal(reduced, town.corruption);
		town.RemoveBuilding(town.constructed_buildings.Single(b => b.building == courthouse));
		Assert.Equal(baseline.corruption, town.corruption);
	}

	[Theory]
	[InlineData(false)]
	[InlineData(true)]
	public void PreviewCountsOnlyNewCourthousesInTheWondersReach(bool local) {
		Found("Capital", 0);
		var host = Found("Host", 8);
		var nearby = Found("Nearby", 10);
		var overseas = Found("Overseas", 12);
		var covered = Found("Already covered", 14);
		nearby.location.continent = covered.location.continent = host.location.continent;
		overseas.location.continent = host.location.continent + 1;
		Rule(Government.CorruptionType.Problematic);
		var courthouse = gameData.Buildings.Single(b => b.name == "Courthouse");
		var wonder = gameData.Buildings.First(b => b.IsGreatWonder() && b.IsActiveFor(human)
			&& !b.IsActiveCorruptionWonder(human) && !b.reducesCorruption && b.productionBonus == 0);
		wonder.greatWonderProperties.buildingGainedInEveryCity = local ? null : courthouse;
		wonder.greatWonderProperties.buildingGainedInEveryCityOnContinent = local ? courthouse : null;
		covered.AddBuilding(courthouse);
		foreach (var town in human.cities)
			town.location.overlayTerrainType.baseShieldProduction = 32;
		human.DoCorruptionCalculations(gameData);
		int Shields(City town) => town.CurrentProductionYield().useful;
		int home = Shields(host), near = Shields(nearby), far = Shields(overseas), existing = Shields(covered);
		var here = host.ExtraOutput(wonder);
		var elsewhere = host.ExtraOutputElsewhere(wonder);
		Assert.Equal(near, Shields(nearby));
		Assert.DoesNotContain(courthouse, nearby.ActiveBuildings());
		host.AddBuilding(wonder);
		Assert.True(Shields(host) > home && Shields(nearby) > near);
		Assert.Equal(!local, Shields(overseas) > far);
		Assert.Equal(existing, Shields(covered));
		Assert.Equal(Shields(host) - home, here.shields);
		Assert.Equal(Shields(nearby) - near + Shields(overseas) - far, elsewhere.shields);
		Assert.Equal((0, 0, 0), host.ExtraOutputElsewhere(wonder));
	}

	// Conquests (0x4b1220) takes no losses at all without a capital, whatever
	// the government, and even with a Forbidden Palace.
	[Theory]
	[InlineData(Government.CorruptionType.Rampant)]
	[InlineData(Government.CorruptionType.Communal)]
	[InlineData(Government.CorruptionType.Catastrophic)]
	public void AnEmpireWithoutACapitalLosesNothing(Government.CorruptionType type) {
		var capital = Found("Capital", 0);
		var town = Found("Outpost", 9);
		var center = Found("Second palace", 12);
		center.AddBuilding(gameData.Buildings.Single(b => b.name == "Forbidden Palace"));
		Rule(type);
		gameData.gameDifficulty.CorruptionPercentage = 100;
		human.DoCorruptionCalculations(gameData);
		town.rankIndex = 100;
		town.CalculateCorruption(gameData);
		Assert.True(town.CurrentProductionYield().corrupt > 0);

		capital.capital = false;
		human.DoCorruptionCalculations(gameData);
		Assert.Empty(human.citiesWithCorruptionWonders);
		Assert.All(human.cities, c => {
			Assert.Equal(0, c.CurrentProductionYield().corrupt);
			Assert.Equal(0, c.CurrentCommerceYieldRaw().corrupted);
		});
	}

	// It is the corruption of the government that takes everything, not its
	// being a transition. Neither the capital nor the police are spared.
	[Fact]
	public void CatastrophicCorruptionTakesEverythingEvenFromTheCapitalAndThePolice() {
		var capital = Found("Capital", 0);
		var town = Found("Outpost", 9);
		human.government = new Government { name = "Collapse", corruptionType = Government.CorruptionType.Catastrophic };
		foreach (var city in new[] { capital, town }) {
			city.residents.Add(new CityResident { city = city, nationality = human.civilization, tileWorked = Tile.NONE,
				citizenType = new CitizenType { Corruption = 5 } });
		}
		human.DoCorruptionCalculations(gameData);
		Assert.All(human.cities, c => {
			Assert.Equal(0, c.CurrentProductionYield().useful);
			Assert.True(c.CurrentProductionYield().corrupt > 0);
			Assert.Equal(0, c.CurrentCommerceYieldRaw().taxes);
		});

		human.government = new Government { name = "Regency", transitionType = true, corruptionType = Government.CorruptionType.Nuisance };
		human.DoCorruptionCalculations(gameData);
		Assert.True(capital.CurrentProductionYield().useful > 0);
	}

	[Fact]
	public void PoliceWhoResistRecoverNothing() {
		Found("Capital", 0);
		var town = Found("Outpost", 9);
		var police = new CityResident { city = town, nationality = human.civilization, tileWorked = Tile.NONE,
			citizenType = gameData.citizenTypes.First(t => t.Corruption > 0) };
		town.residents.Add(police);
		Assert.Equal(police.citizenType.Corruption, town.PoliceReduction());
		police.isResisting = true;
		Assert.Equal(0, town.PoliceReduction());
	}

	[Fact]
	public void CelebrationImmediatelyChangesWasteButNotCommerce() {
		Found("Capital", 0);
		var town = Found("Outpost", 8);
		Rule(Government.CorruptionType.Problematic);
		human.DoCorruptionCalculations(gameData);
		float normal = town.waste;
		town.celebratingWeLoveTheKingDay = true;
		Assert.True(town.waste < normal);
		Assert.Equal(normal, town.corruption);
		town.celebratingWeLoveTheKingDay = false;
		Assert.Equal(normal, town.waste);
	}

	[Theory]
	[InlineData(Government.CorruptionType.Nuisance, "Forbidden Palace")]
	[InlineData(Government.CorruptionType.Communal, "Forbidden Palace")]
	[InlineData(Government.CorruptionType.Communal, "Secret Police HQ")]
	public void EmpireSavingsMatchTheOtherCitiesAfterConstruction(Government.CorruptionType type, string name) {
		var capital = Found("Capital", 0);
		var host = Found("Host", 9);
		var towns = new[] { Found("East", 12), Found("West", 15) };
		var wonder = gameData.Buildings.Single(b => b.name == name);
		// Make changes in shared rank visible even at whole-shield precision.
		gameData.map.optimalNumberOfCities = 4;
		gameData.gameDifficulty.PercentageOfOptimalCities = 100;
		gameData.gameDifficulty.CorruptionPercentage = 100;
		foreach (var town in towns) {
			town.location.overlayTerrainType.baseShieldProduction = 32;
			town.AddBuilding(gameData.Buildings.Single(b => b.name == "Factory"));
		}
		Rule(type);
		human.DoCorruptionCalculations(gameData);
		var ranks = human.cities.Select(c => c.rankIndex).ToArray();
		(int taxes, int science, int shields) Output() => (
			towns.Sum(c => c.CurrentCommerceYieldRaw().taxes),
			towns.Sum(c => c.CurrentCommerceYieldRaw().beakers),
			towns.Sum(c => c.CurrentProductionYield().useful));
		var before = Output();
		var predicted = host.ExtraOutputElsewhere(wonder);
		Assert.True(predicted.shields > 0);
		Assert.Equal(before, Output());
		Assert.Same(capital, Assert.Single(human.citiesWithCorruptionWonders));
		host.AddBuilding(wonder);
		var actual = Output();
		Assert.Equal((actual.taxes - before.taxes, actual.science - before.science, actual.shields - before.shields), predicted);
		Assert.Equal(ranks, human.cities.Select(c => c.rankIndex));
		Assert.Equal((0, 0, 0), host.ExtraOutputElsewhere(wonder));
		host.RemoveBuilding(host.constructed_buildings.Single(cb => cb.building == wonder));
		Assert.Equal(before, Output());
	}

	[Fact]
	public void TheCapitalLosesNothingEvenUnderCommunism() {
		City capital = Found("Capital", 0);
		City[] others = [Found("Second", 4), Found("Third", 6)];
		Assert.True(capital.IsCapital());
		Rule(Government.CorruptionType.Communal);
		human.DoCorruptionCalculations(gameData);

		Assert.Equal(0, capital.corruption);
		Assert.Equal(0, capital.waste);
		Assert.All(others, c => Assert.True(c.corruption > 0));
		// Everywhere else the losses are shared equally.
		Assert.Equal(others[0].corruption, others[1].corruption);
	}
}
