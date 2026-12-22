using System.Collections.Generic;
using System.Linq;
using C7Engine;
using C7GameData;
using EngineTests.Utils;
using Xunit;

namespace EngineTests.GameData;

// Cities and workers as items of trade (see Trade.CitiesFor, Trade.WorkersFor).
public class TradeCitiesAndWorkersTest : IClassFixture<SaveGameFixture> {
	private readonly C7GameData.GameData gameData;
	private readonly Player human;
	private readonly Player ai;

	public TradeCitiesAndWorkersTest(SaveGameFixture fixture) {
		gameData = fixture.saveGame.Clone().ToGameData(fixture.behaviors);
		EngineStorage.InitializeGameDataForTests(gameData);
		EngineStorage.messagesToUI.Clear();
		human = gameData.players.First(p => p.isHuman);
		ai = gameData.players.First(p => !p.isHuman && !p.isBarbarians);
		human.EnsureRelationshipExists(ai);
		ai.EnsureRelationshipExists(human);
		foreach (Player p in new[] { human, ai }) {
			for (int i = 0; i < 2; i++) {
				Tile site = gameData.map.tiles.First(t => t.IsLand() && t.IsAllowCities() && t.cityAtTile == null
					&& t.unitsOnTile.Count == 0 && t.OwningPlayer() == null && gameData.cities.All(c => c.location.DistanceTo(t) >= 6));
				City city = CityInteractions.BuildCity(site, p, $"{p.civilization.name} {i}");
				city.capital = i == 0;
				// Big enough to be worth a peace.
				for (int j = 0; j < 5; j++) {
					city.residents.Add(new CityResident { nationality = p.civilization, city = city, citizenType = city.residents[0].citizenType });
				}
			}
		}
	}

	private City SecondCity(Player p) => p.cities.First(c => !c.IsCapital());

	[Fact]
	public void TheCapitalIsNeverTraded() {
		List<City> cities = Trade.CitiesFor(human);

		Assert.Single(cities);
		Assert.DoesNotContain(cities, c => c.IsCapital());
	}

	[Fact]
	public void AHandedOverCityKeepsItsPeopleAndLosesTheGiversUnits() {
		City city = SecondCity(human);
		UnitPrototype warrior = gameData.unitPrototypes.Find(u => u.name == "Warrior");
		MapUnit guard = gameData.SpawnUnit(human, warrior, city.location);

		human.ExecuteDeal(gameData, ai, new TradeOffer(), new TradeOffer { cities = { city } });

		Assert.Equal(ai, city.owner);
		Assert.Contains(city, ai.cities);
		Assert.DoesNotContain(city, human.cities);
		Assert.All(city.residents, r => Assert.Equal(human.civilization, r.nationality));
		Assert.NotEqual(city.location, guard.location);
		Assert.NotEqual(ai, guard.location.OwningPlayer());
	}

	[Fact]
	public void AnAIAtPeaceWontGiveUpACityForAnyPrice() {
		human.gold = 100000;

		Assert.False(ai.WouldAcceptDealFrom(gameData, human, new TradeOffer { gold = 100000 }, new TradeOffer { cities = { SecondCity(ai) } }));
	}

	[Fact]
	public void AnAITakesACityForWhatItIsWorth() {
		City city = SecondCity(human);
		ai.gold = 10000;
		int value = Trade.CityValue(city, ai);

		Assert.True(ai.WouldAcceptDealFrom(gameData, human, new TradeOffer { cities = { city } }, new TradeOffer { gold = value }));
		Assert.False(ai.WouldAcceptDealFrom(gameData, human, new TradeOffer { cities = { city } }, new TradeOffer { gold = value + 1 }));
	}

	[Fact]
	public void NoThreatMakesAnAIGiveUpACity() {
		// Far stronger than the AI, which would give in to any other demand.
		UnitPrototype swordsman = gameData.unitPrototypes.Find(u => u.name == "Swordsman");
		for (int i = 0; i < 20; i++) {
			gameData.SpawnUnit(human, swordsman, human.cities[0].location);
		}
		City city = SecondCity(ai);

		bool paid = Tribute.DemandFromAI(gameData, human, ai, new TradeOffer { cities = { city } });

		Assert.False(paid);
		Assert.Equal(ai, city.owner);
	}

	[Fact]
	public void OnlyWorkersInTheCapitalAreTraded() {
		UnitPrototype workerType = gameData.unitPrototypes.First(u => u.isWorker);
		MapUnit home = gameData.SpawnUnit(human, workerType, human.cities[0].location);
		MapUnit away = gameData.SpawnUnit(human, workerType, SecondCity(human).location);

		List<MapUnit> workers = Trade.WorkersFor(human);

		Assert.Contains(home, workers);
		Assert.DoesNotContain(away, workers);
	}

	[Fact]
	public void ATradedWorkerKeepsItsNationalityAndGoesToTheNewCapital() {
		UnitPrototype workerType = gameData.unitPrototypes.First(u => u.isWorker);
		MapUnit worker = gameData.SpawnUnit(human, workerType, human.cities[0].location);

		human.ExecuteDeal(gameData, ai, new TradeOffer(), new TradeOffer { workers = { worker } });

		Assert.Equal(ai, worker.owner);
		Assert.Contains(worker, ai.units);
		Assert.DoesNotContain(worker, human.units);
		Assert.Equal(human.civilization, worker.nationality);
		Assert.Equal(ai.cities[0].location, worker.location);
	}

	[Fact]
	public void AWinningAIAsksAPennilessEnemyForACity() {
		UnitPrototype swordsman = gameData.unitPrototypes.Find(u => u.name == "Swordsman");
		for (int i = 0; i < 20; i++) {
			gameData.SpawnUnit(ai, swordsman, ai.cities[0].location);
		}
		human.DeclareWarOn(ai, gameData.turn);
		ai.playerRelationships[human.id].refuseContactUntilTurn = gameData.turn;
		human.gold = 0;
		int? price = PeaceTalks.Price(ai, human, gameData);
		Assert.True(price > 0);

		var offer = PlayerAI.PeaceOfferFor(ai, human, gameData);

		Assert.NotNull(offer);
		Assert.Equal(new[] { SecondCity(human) }, offer.Value.aiWants.cities);
		Assert.True(offer.Value.aiWants.GoldEquivalentFor(gameData, ai) >= price);
	}
}
