using System;
using System.Linq;
using C7Engine;
using C7GameData;
using EngineTests.Utils;
using Xunit;

namespace EngineTests.GameData;

// Civ3's cultural conversion: a city can defect to a civilization of greater
// culture. The chance follows the formula Firaxis gave the community:
// [(foreign citizens + foreign squares) * historic culture * disorder/WLTKD
//  * culture ratio - garrison] * capital distance ratio / 2000.
public class CultureFlipTest : IClassFixture<SaveGameFixture>, IDisposable {
	private readonly C7GameData.GameData gameData;
	private readonly Player us;
	private readonly Player them;
	private readonly City ourCapital;
	private readonly City theirCapital;
	// Their city near our capital, the one that may come over to us.
	private readonly City border;
	private readonly Random originalRng = C7GameData.GameData.rng;

	private class FixedRandom(double value) : Random {
		public override double NextDouble() => value;
	}

	public CultureFlipTest(SaveGameFixture fixture) {
		EngineStorage.animationsEnabled = false;
		// Engine message queue is static; parallelization is disabled repo-wide (XunitSettings.cs)
		EngineStorage.messagesToUI.Clear();
		gameData = fixture.saveGame.Clone().ToGameData(fixture.behaviors);
		EngineStorage.InitializeGameDataForTests(gameData);
		us = gameData.players.First(p => !p.isHuman && !p.isBarbarians);
		them = gameData.players.First(p => p != us && !p.isHuman && !p.isBarbarians);

		ourCapital = Found(us, _ => true);
		// The first city a player founds is its capital.
		theirCapital = Found(them, t => t.DistanceTo(ourCapital.location) >= 16);
		border = Found(them, t => t.DistanceTo(ourCapital.location) == 4 && t.DistanceTo(theirCapital.location) >= 12);
		Assert.True(ourCapital.IsCapital());
		Assert.False(border.IsCapital());
		Assert.True(theirCapital.IsCapital());
	}

	public void Dispose() {
		C7GameData.GameData.rng = originalRng;
		EngineStorage.messagesToUI.Clear();
	}

	private City Found(Player owner, Func<Tile, bool> where) {
		Tile site = gameData.map.tiles
			.Where(t => t.IsLand() && t.IsAllowCities() && t.unitsOnTile.Count == 0 && t.cityAtTile == null)
			.Where(t => gameData.cities.All(c => c.location.DistanceTo(t) >= 3))
			.First(where);
		return CityInteractions.BuildCity(site, owner, $"City {gameData.cities.Count}");
	}

	private void AddForeigners(City city, Player nationality, int count) {
		for (int i = 0; i < count; ++i) {
			city.AddCitizen(new CityResident {
				nationality = nationality.civilization,
				city = city,
				citizenType = gameData.citizenTypes.Find(x => x.IsDefaultCitizen),
			});
		}
	}

	private MapUnit Spawn(Player owner, string unitName, Tile tile) {
		MapUnit unit = gameData.SpawnUnit(owner, gameData.unitPrototypes.Find(u => u.name == unitName), tile);
		unit.OnBeginTurn();
		return unit;
	}

	private double Chance() => CultureFlip.Chance(border, us);

	[Fact]
	public void NoForeignersAndNoForeignSquaresMeansNoChance() {
		// Our capital's borders reach none of the border city's squares yet
		// when its culture is low, so give it no foreigners and check the
		// squares directly.
		int foreignSquares = border.location.GetTilesWithinRankDistance(gameData.rules.MaxRankOfWorkableTiles)
			.Count(t => t != border.location && t.OwningPlayer() == us);
		if (foreignSquares == 0) {
			Assert.Equal(0, Chance());
		}
		AddForeigners(border, us, 2);
		Assert.True(Chance() > 0);
	}

	[Fact]
	public void TheChanceFollowsTheFormula() {
		AddForeigners(border, us, 3);
		ourCapital.perPlayerCulture[us] = 300;
		border.perPlayerCulture[them] = 50;
		theirCapital.perPlayerCulture[them] = 50;

		int foreignSquares = border.location.GetTilesWithinRankDistance(gameData.rules.MaxRankOfWorkableTiles)
			.Count(t => t != border.location && t.OwningPlayer() == us);
		double cultureRatio = 300.0 / 100.0;
		double distanceRatio = Math.Clamp(
			(double)border.location.DistanceTo(theirCapital.location) / border.location.DistanceTo(ourCapital.location),
			0.25, 4);
		double expected = (3 + foreignSquares) * cultureRatio * distanceRatio / 2000;

		Assert.Equal(expected, Chance(), 9);
	}

	[Fact]
	public void TheChanceNeverExceedsCertainty() {
		AddForeigners(border, us, 20);
		ourCapital.perPlayerCulture[us] = 1_000_000;
		border.perPlayerCulture[us] = 1000;

		Assert.Equal(1, Chance());
	}

	[Fact]
	public void DisorderDoublesTheChanceAndWeLoveTheKingDayHalvesIt() {
		AddForeigners(border, us, 2);
		double normal = Chance();

		border.isInCivilDisorder = true;
		Assert.Equal(2 * normal, Chance(), 9);

		border.isInCivilDisorder = false;
		border.celebratingWeLoveTheKingDay = true;
		Assert.Equal(normal / 2, Chance(), 9);
	}

	[Fact]
	public void MoreHistoricCultureDoublesTheChance() {
		AddForeigners(border, us, 2);
		border.perPlayerCulture[them] = 10;
		border.perPlayerCulture[us] = 0;
		double normal = Chance();

		border.perPlayerCulture[us] = 11;
		Assert.Equal(2 * normal, Chance(), 9);
	}

	[Fact]
	public void MoreTotalCultureRaisesTheChance() {
		AddForeigners(border, us, 2);
		ourCapital.perPlayerCulture[us] = 100;
		double before = Chance();

		ourCapital.perPlayerCulture[us] = 200;
		Assert.Equal(2 * before, Chance(), 9);
	}

	[Fact]
	public void EachLandCombatUnitInTheCitySubtractsAPoint() {
		AddForeigners(border, us, 2);
		double ungarrisoned = Chance();
		double distanceRatio = Math.Min(4, border.location.DistanceTo(theirCapital.location) / 4.0);

		Spawn(them, "Spearman", border.location);
		Assert.Equal(ungarrisoned - distanceRatio / 2000, Chance(), 9);

		// A worker is no garrison.
		Spawn(them, "Worker", border.location);
		Assert.Equal(ungarrisoned - distanceRatio / 2000, Chance(), 9);
	}

	[Fact]
	public void DistanceDoesNotChangeTheGarrisonNeededToPreventAFlip() {
		AddForeigners(border, us, 2);
		ourCapital.perPlayerCulture[us] = theirCapital.perPlayerCulture[them] = 100;
		border.perPlayerCulture[them] = 0;
		int squares = border.location.GetTilesWithinRankDistance(gameData.rules.MaxRankOfWorkableTiles)
			.Count(t => t != border.location && t.OwningPlayer() == us);
		for (int i = 0; i < squares + 1; ++i)
			Spawn(them, "Spearman", border.location);
		Assert.True(Chance() > 0);
		Spawn(them, "Spearman", border.location);
		Assert.Equal(0, Chance());
	}

	[Fact]
	public void ReturningCitizensResumeWorkWithoutAGarrison() {
		AddForeigners(border, us, 1);
		CityResident returning = border.residents.Last();
		CityResident foreign = border.residents.First();
		Resistance.StartResisting(returning);
		Resistance.StartResisting(foreign);

		CityInteractions.FlipCity(border, us);

		Assert.False(returning.isResisting);
		Assert.Same(returning, returning.tileWorked.personWorkingTile);
		Assert.True(foreign.isResisting);
		Assert.Equal(0, CultureFlip.Garrison(border));
	}

	[Fact]
	public void ACapitalNeverFlips() {
		AddForeigners(theirCapital, us, 10);
		Assert.Equal(0, CultureFlip.Chance(theirCapital, us));
	}

	[Fact]
	public void BarbariansNeverTakeACity() {
		Player barbarians = gameData.players.First(p => p.isBarbarians);
		AddForeigners(border, barbarians, 5);
		Assert.Equal(0, CultureFlip.Chance(border, barbarians));
	}

	[Fact]
	public void AFlippedCityChangesHandsAndItsGarrisonIsLost() {
		AddForeigners(border, us, 4);
		MapUnit spearman = Spawn(them, "Spearman", border.location);
		Building granary = gameData.Buildings.Find(b => b.name == "Granary");
		border.AddBuilding(granary);
		int size = border.residents.Count;

		C7GameData.GameData.rng = new FixedRandom(0);
		CultureFlip.CheckAllCities(gameData);

		Assert.Equal(us, border.owner);
		Assert.Contains(border, us.cities);
		Assert.DoesNotContain(border, them.cities);
		Assert.DoesNotContain(spearman, gameData.mapUnits);
		Assert.Contains(border.constructed_buildings, cb => cb.building == granary);
		Assert.Equal(size, border.residents.Count);
		Assert.Equal(them, theirCapital.owner);
		Assert.Equal(us, ourCapital.owner);
	}

	[Fact]
	public void NothingFlipsWhenTheRollFails() {
		AddForeigners(border, us, 4);
		double chance = Chance();
		Assert.True(chance > 0);

		C7GameData.GameData.rng = new FixedRandom(chance);
		CultureFlip.CheckAllCities(gameData);
		Assert.Equal(them, border.owner);
	}

	[Fact]
	public void ConversionsCanBeTurnedOff() {
		AddForeigners(border, us, 4);
		gameData.rules.AllowCulturalConversions = false;
		Assert.Equal(0, Chance());
		Assert.Null(CultureFlip.MostLikely(border, gameData).player);
		C7GameData.GameData.rng = new FixedRandom(0);
		CultureFlip.CheckAllCities(gameData);
		Assert.Equal(them, border.owner);
	}

	[Fact]
	public void TheHumanHearsAboutAGainedAndALostCity() {
		Player human = gameData.players.First(p => p.isHuman);
		Found(human, t => t.DistanceTo(ourCapital.location) >= 6);
		City humanCity = Found(human, t => t.DistanceTo(ourCapital.location) >= 6);
		CityInteractions.FlipCity(humanCity, us);
		Assert.Contains(EngineStorage.messagesToUI, m => m is MsgCityFlipped f && f.controllerId == human.id && !f.gained && f.cityName == humanCity.name);

		CityInteractions.FlipCity(border, human);
		Assert.Contains(EngineStorage.messagesToUI, m => m is MsgCityFlipped f && f.controllerId == human.id && f.gained && f.cityName == border.name);
	}
}
