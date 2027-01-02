using System;
using System.Linq;
using System.Threading.Tasks;
using C7Engine;
using C7GameData;
using EngineTests.Utils;
using Xunit;

namespace EngineTests.GameData;

// The order of a city's turn in Conquests (0x4bea00), see CityTurn.
public class CityTurnTest : IClassFixture<SaveGameFixture>, IDisposable {
	private readonly C7GameData.GameData gameData;
	private readonly Player first;
	private readonly Player second;
	private readonly Random originalRng = C7GameData.GameData.rng;

	// Always rolls the lowest number, or always the highest.
	private sealed class Luck(bool low) : Random {
		public override int Next(int maxValue) => low ? 0 : maxValue - 1;
		public override double NextDouble() => low ? 0 : .999;
	}

	public CityTurnTest(SaveGameFixture fixture) {
		EngineStorage.animationsEnabled = false;
		EngineStorage.messagesToUI.Clear();
		gameData = fixture.saveGame.Clone().ToGameData(fixture.behaviors);
		EngineStorage.InitializeGameDataForTests(gameData);
		Player[] rivals = gameData.players.Where(p => !p.isHuman && !p.isBarbarians).Take(2).ToArray();
		(first, second) = (rivals[0], rivals[1]);
		foreach (Player player in rivals) Found(player); // the capitals
		Roll(low: false);
	}

	public void Dispose() {
		C7GameData.GameData.rng = originalRng;
		EngineStorage.messagesToUI.Clear();
	}

	private static void Roll(bool low) => C7GameData.GameData.rng = new Luck(low);

	private City Found(Player owner) {
		Tile site = gameData.map.tiles.First(t => t.IsLand() && t.IsAllowCities() && t.unitsOnTile.Count == 0
			&& t.cityAtTile == null && gameData.cities.All(c => c.location.DistanceTo(t) >= 6));
		City city = CityInteractions.BuildCity(site, owner, $"City {gameData.cities.Count}");
		city.turnsSafeFromFlips = 0;
		return city;
	}

	private void Grow(City city, Player nationality, int count) {
		for (int i = 0; i < count; ++i) {
			city.AddCitizen(new CityResident {
				nationality = nationality.civilization,
				city = city,
				citizenType = gameData.citizenTypes.Find(x => x.IsDefaultCitizen),
			});
		}
	}

	private Building BuildingNamed(string name) => gameData.Buildings.Find(b => b.name == name);

	private Task Play(Player player) => CityTurn.PlayAll(player, gameData, C7GameData.GameData.rng);
	private Task Play(City city) => CityTurn.Play(city, gameData, C7GameData.GameData.rng);

	// A town whose citizens are content or angry as the test wishes.
	private City Town(bool content, int size = 4) {
		City city = Found(first);
		Grow(city, first, size - 1);
		first.PersonalDifficulty(gameData).NumberOfCitizensBornContent = content ? 99 : 0;
		return city;
	}

	[Fact]
	public async Task ACityThatLeavesWorksOnlyForAnOwnerWhoseTurnIsToCome() {
		City toSecond = Found(first), toFirst = Found(second);
		Grow(toSecond, second, 4);
		Grow(toFirst, first, 4);
		Building temple = BuildingNamed("Temple");
		toSecond.AddBuilding(temple);
		toFirst.AddBuilding(temple);

		Roll(low: true);
		await Play(toSecond);
		await Play(toFirst);

		// Neither made culture for its old owner.
		Assert.Equal(second, toSecond.owner);
		Assert.Equal(first, toFirst.owner);
		Assert.Equal(0, toSecond.perPlayerCulture[first]);
		Assert.Equal(0, toFirst.perPlayerCulture[second]);
		Assert.Equal(CultureFlip.SafeTurnsAfterTransfer, toSecond.turnsSafeFromFlips);

		// The new owner's turn includes it, and it is a turn of safety.
		Roll(low: false);
		await Play(second);
		Assert.Equal(CultureFlip.SafeTurnsAfterTransfer - 1, toSecond.turnsSafeFromFlips);
		Assert.Equal(CultureFlip.SafeTurnsAfterTransfer, toFirst.turnsSafeFromFlips);
	}

	// The budget of Conquests comes right before the cities of each
	// civilization (0x560460), not for everybody at once.
	[Fact]
	public async Task ACityThatCameOverPaysItsNewOwnerThisTurn() {
		City city = Found(first);
		Grow(city, second, 4);
		second.taxRate = 10;
		second.scienceRate = second.luxuryRate = 0;
		int without = second.CalculateGoldPerTurn();

		Roll(low: true);
		await TurnHandling.SettleTurn(first, gameData, C7GameData.GameData.rng);
		Assert.Equal(second, city.owner);

		second.gold = 100;
		int with = second.CalculateGoldPerTurn();
		Assert.True(with > without);
		Roll(low: false);
		await TurnHandling.SettleTurn(second, gameData, C7GameData.GameData.rng);
		Assert.Equal(100 + with, second.gold);
	}

	[Fact]
	public async Task ACityThatLeavesSkipsItsScheduledUnit() {
		City city = Found(first);
		Grow(city, second, 4);
		Building templar = BuildingNamed("Knights Templar");
		city.AddBuilding(templar);
		city.unitProductionTurns[templar] = templar.unitFrequency - 1;

		Roll(low: true);
		await Play(city);
		Assert.Equal(second, city.owner);
		Assert.Equal(templar.unitFrequency - 1, city.unitProductionTurns[templar]);
		Assert.DoesNotContain(gameData.mapUnits, u => u.unitType == templar.unitProduced);
	}

	[Fact]
	public async Task OnlyTheDisorderOfLastTurnHelpsACityToLeave() {
		City city = Town(content: true);
		Grow(city, second, 2);
		double calm = CultureFlip.Chance(city, second);
		Assert.True(calm > 0);
		city.isInCivilDisorder = true;
		Assert.Equal(2 * calm, CultureFlip.Chance(city, second), 9);

		// It would end this turn, yet the roll came before that.
		C7GameData.GameData.rng = new NextRoll(2);
		await Play(city);
		Assert.Equal(second, city.owner);
	}

	// Misses two points, hits four.
	private sealed class NextRoll(int roll) : Random {
		public override int Next(int maxValue) => Math.Min(roll, maxValue - 1);
		public override double NextDouble() => .999;
	}

	[Fact]
	public async Task DisorderStopsProductionTheTurnItBegins() {
		City city = Town(content: false);
		city.SetItemBeingProduced(BuildingNamed("Temple"));
		city.SetStoredShields(3);

		await Play(city);

		Assert.True(city.isInCivilDisorder);
		Assert.Equal(1, city.turnsInCivilDisorder);
		Assert.Equal(3, city.shieldsStored);
	}

	[Fact]
	public async Task ProductionResumesTheTurnDisorderEnds() {
		City city = Town(content: true);
		city.SetItemBeingProduced(BuildingNamed("Temple"));
		city.SetStoredShields(3);
		city.isInCivilDisorder = true;
		city.turnsInCivilDisorder = 2;

		await Play(city);

		Assert.False(city.isInCivilDisorder);
		Assert.True(city.shieldsStored > 3);
	}

	[Fact]
	public async Task APlantMeltsDownOverTheDisorderOfLastTurn() {
		City city = Town(content: true);
		city.AddBuilding(BuildingNamed("Nuclear Plant"));
		city.isInCivilDisorder = true;
		city.turnsInCivilDisorder = 1;
		city.turnsSafeFromFlips = 5;
		int fallout = gameData.nuclearFallout;

		Roll(low: true);
		await Play(city);

		Assert.Equal(fallout + 1, gameData.nuclearFallout);
		Assert.False(city.isInCivilDisorder);
	}

	// The last turn of anger that the player saw still counts.
	[Fact]
	public async Task AngerWearsOffOnlyAfterItHadItsEffect() {
		City city = Town(content: true, size: 1);
		city.turnsOfUnhappinessDueToPopRushing = 1;
		city.unitsDraftedThisTurn = 1;
		Assert.Equal(City.Mood.Unhappy, city.RecalculateCitizenMoods(gameData));

		await Play(city);
		Assert.True(city.isInCivilDisorder);
		Assert.Equal(0, city.turnsOfUnhappinessDueToPopRushing);
		Assert.Equal(0, city.unitsDraftedThisTurn);

		await Play(city);
		Assert.False(city.isInCivilDisorder);
	}

	[Fact]
	public async Task ANewBuildingMakesCultureAtOnce() {
		City city = Town(content: true);
		Building temple = BuildingNamed("Temple");
		city.SetItemBeingProduced(temple);
		city.SetStoredShields(first.ShieldCost(temple));
		int before = city.perPlayerCulture[first];

		await Play(city);

		Assert.Contains(city.constructed_buildings, b => b.building == temple);
		Assert.Equal(before + temple.culturePerTurn, city.perPlayerCulture[first]);
	}

	[Fact]
	public async Task TheLossOfACapitalCountsForOneTurnOfTheOwner() {
		first.justLostCapital = second.justLostCapital = true;
		await Play(first);
		Assert.False(first.justLostCapital);
		Assert.True(second.justLostCapital);
	}
}
