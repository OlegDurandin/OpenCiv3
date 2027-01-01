using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using C7Engine;
using C7Engine.AI;
using C7Engine.Lua;
using C7GameData;
using C7GameData.Save;
using EngineTests.Utils;
using Xunit;

namespace EngineTests.GameData;

// Regicide, mass regicide and elimination in a real generated game.
public class RegicideTest : IClassFixture<SaveGameFixture>, System.IDisposable {
	private readonly SaveGameFixture fixture;
	private C7GameData.GameData gameData;
	private Player human;
	private Player rival;

	public RegicideTest(SaveGameFixture fixture) {
		this.fixture = fixture;
	}

	public void Dispose() {
		EngineStorage.messagesToUI.Clear();
	}

	private void Start(VictoryConditions conditions) {
		SaveGame save = fixture.saveGame.Clone();
		save.VictoryConditions = conditions;
		gameData = save.ToGameData(fixture.behaviors);
		EngineStorage.InitializeGameDataForTests(gameData);
		EngineStorage.messagesToUI.Clear();
		human = gameData.players.First(p => p.isHuman);
		rival = gameData.players.First(p => !p.isHuman && !p.isBarbarians);
	}

	private City Found(Player owner, string name) {
		Tile site = gameData.map.tiles
			.Where(t => t.IsLand() && t.IsAllowCities() && t.cityAtTile == null && t.unitsOnTile.Count == 0)
			.First(t => gameData.cities.All(c => c.location.DistanceTo(t) >= 4));
		return CityInteractions.BuildCity(site, owner, name);
	}

	private MapUnit King(Player owner, Tile where) {
		UnitPrototype proto = gameData.unitPrototypes.Find(p => p.name == owner.civilization.kingUnit);
		return gameData.SpawnUnit(owner, proto, where);
	}

	[Fact]
	public void SinkingTheLastKingAndHisEscortCountsOneTransportLoss() {
		Start(new VictoryConditions { Regicide = true });
		Found(rival, "Capital");
		var sea = gameData.map.tiles.First(t => t.IsCoast() && !t.unitsOnTile.Any());
		var king = King(rival, sea);
		var troop = gameData.SpawnUnit(rival, gameData.unitPrototypes.First(p => p.name == "Warrior"), sea);
		var ship = gameData.SpawnUnit(rival, gameData.unitPrototypes.First(p => p.name == "Galley"), sea);
		king.BoardTransport(ship);
		troop.BoardTransport(ship);
		Assert.True(king.IsLoadedIn(ship) && troop.IsLoadedIn(ship));
		int losses = 0;
		gameData.scenarioTrace = (_, detail) => { if (detail.StartsWith("transport-lost/")) losses++; };
		gameData.RemoveUnit(ship);
		Assert.True(rival.defeated);
		Assert.Empty(rival.cities);
		Assert.Empty(rival.units);
		Assert.Empty(sea.unitsOnTile);
		Assert.Equal(1, losses);
	}

	[Fact]
	public void AnotherKingSurvivesTheFallOfTheRoyalCity() {
		Start(new VictoryConditions { MassRegicide = true });
		var capital = Found(rival, "Capital");
		var refuge = Found(rival, "Refuge");
		King(rival, capital.location);
		var survivor = King(rival, refuge.location);
		capital.perPlayerCulture[rival] = 10; // Or the town would fall apart.
		CityInteractions.FlipCity(capital, human);
		Assert.False(rival.defeated);
		Assert.Same(human, capital.owner);
		Assert.Same(refuge, Assert.Single(rival.cities));
		Assert.Same(survivor, Assert.Single(rival.units, u => u.unitType.isKing));
		gameData.RemoveUnit(survivor);
		Assert.True(rival.defeated);
		Assert.Null(refuge.location.cityAtTile);
		Assert.Same(capital, capital.location.cityAtTile);
	}

	[Fact]
	public void LosingTheLastKingRemovesOlderPassengersWithTheirTransport() {
		Start(new VictoryConditions { Regicide = true });
		var city = Found(rival, "Capital");
		King(rival, city.location);
		var sea = gameData.map.tiles.First(t => t.IsCoast() && !t.unitsOnTile.Any());
		var infantry = gameData.unitPrototypes.First(p => p.name == "Warrior");
		var passengers = Enumerable.Range(0, 2).Select(_ => gameData.SpawnUnit(rival, infantry, sea)).ToList();
		var ship = gameData.SpawnUnit(rival, gameData.unitPrototypes.First(p => p.name == "Galley"), sea);
		foreach (var passenger in passengers) passenger.BoardTransport(ship);
		Assert.All(passengers, u => Assert.True(u.IsLoadedIn(ship)));

		CityInteractions.FlipCity(city, human);

		Assert.True(rival.defeated);
		Assert.Empty(rival.units);
		Assert.Empty(sea.unitsOnTile);
		Assert.DoesNotContain(gameData.mapUnits, u => u.owner == rival);
	}

	[Theory]
	[InlineData("capture")]
	[InlineData("flip")]
	[InlineData("raze")]
	public void LastKingInGarrisonCannotLeaveAPhantomCity(string action) {
		Start(new VictoryConditions { Regicide = true });
		var city = Found(rival, "Dyfed");
		King(rival, city.location);
		switch (action) {
			case "capture": CityInteractions.CaptureCity(human, city); break;
			case "flip": CityInteractions.FlipCity(city, human); break;
			case "raze": CityInteractions.DestroyCity(city); break;
		}
		Assert.True(rival.defeated);
		Assert.Null(city.location.cityAtTile);
		Assert.DoesNotContain(city, gameData.cities);
		Assert.DoesNotContain(city, human.cities);
		Assert.DoesNotContain(city, rival.cities);
	}

	[Fact]
	public void EveryCivHasItsKing() {
		Start(new VictoryConditions());
		foreach (Civilization civ in gameData.players.Select(p => p.civilization).Where(c => !c.isBarbarian)) {
			UnitPrototype king = gameData.unitPrototypes.Find(p => p.name == civ.kingUnit);
			Assert.NotNull(king);
			Assert.True(king.isKing);
		}
		Assert.Equal("Caesar", fixture.ruleset.Civilizations.Find(c => c.name == "Rome").kingUnit);
		Assert.Equal(1, fixture.ruleset.Rules.CityEliminationCount);
	}

	[Fact]
	public void HowManyKingsACivStartsWith() {
		Rules rules = new() { MassRegicideKings = 7 };
		Assert.Equal(0, Regicide.StartingKings(new VictoryConditions(), rules));
		Assert.Equal(1, Regicide.StartingKings(new VictoryConditions { Regicide = true }, rules));
		Assert.Equal(7, Regicide.StartingKings(new VictoryConditions { MassRegicide = true }, rules));
	}

	// A new game under mass regicide: every civ starts with its kings
	// beside its settlers.
	[Fact]
	public void ANewGameGivesEveryCivItsKings() {
		GameMode gameMode = GameMode.Load(PathUtils.GameModesDir, new GameMode.Config("civ3"));
		SaveGame save = gameMode.GetSave();
		save.Seed = 4242;
		WorldSize size = new() { width = 60, height = 60, numberOfCivs = 3, distanceBetweenCivs = 10, techRate = 160, optimalNumberOfCities = 14 };
		GameSetup setup = new() {
			playerCivilization = save.Civilizations.Find(c => c.name == "Rome"),
			difficulty = save.Difficulties.First(),
			worldCharacteristics = new WorldCharacteristics {
				landform = WorldCharacteristics.Landform.Pangaea,
				oceanCoverage = WorldCharacteristics.OceanCoverage.Percent_70,
				age = WorldCharacteristics.Age.Billion_4,
				climate = WorldCharacteristics.Climate.Normal,
				temperature = WorldCharacteristics.Temperature.Temperate,
				worldSize = size,
			},
			opponents = Enumerable.Repeat(new SelectedOpponent() { isRandom = true }, size.numberOfCivs - 1).ToList(),
			victoryConditions = new VictoryConditions { MassRegicide = true },
		};
		EngineStorage.behaviors = gameMode.behaviors;
		setup.Populate(save);

		foreach (SavePlayer player in save.Players.Where(p => !save.Civilizations.Find(c => c.name == p.civilization).isBarbarian)) {
			string king = save.Civilizations.Find(c => c.name == player.civilization).kingUnit;
			List<SaveUnit> kings = save.Units.Where(u => u.owner == player.id && u.prototype == king).ToList();
			Assert.Equal(7, kings.Count);
			SaveUnit settler = save.Units.First(u => u.owner == player.id && u.prototype == save.Rules.StartUnitType1);
			Assert.All(kings, k => Assert.Equal((settler.currentLocation.X, settler.currentLocation.Y), (k.currentLocation.X, k.currentLocation.Y)));
		}
		Assert.Equal(7, save.Units.Count(u => u.prototype == "Caesar"));
	}

	[Fact]
	public void TheLastCivStandingWinsEvenWithoutTheConquestVictory() {
		Start(new VictoryConditions { Regicide = true });
		Assert.Contains(gameData.victories, v => v is ConquestVictory);
		Start(new VictoryConditions { CityElimination = true });
		Assert.Contains(gameData.victories, v => v is ConquestVictory);
		Start(new VictoryConditions());
		Assert.DoesNotContain(gameData.victories, v => v is ConquestVictory);
	}

	[Fact]
	public void KillingTheKingEndsTheCivilization() {
		Start(new VictoryConditions { Regicide = true });
		City town = Found(rival, "Royal Town");
		Tile site = town.location;
		MapUnit king = King(rival, site);

		gameData.RemoveUnit(king);

		Assert.True(rival.defeated);
		Assert.Empty(rival.cities);
		Assert.Empty(rival.units);
		Assert.Null(site.cityAtTile);
		Assert.Contains(EngineStorage.messagesToUI, m => m is MsgCivilizationDestroyed d && d.civilization == rival.civilization);
	}

	[Fact]
	public async Task AKingKilledInBattleEndsTheCivilization() {
		EngineStorage.animationsEnabled = false;
		Start(new VictoryConditions { Regicide = true });
		City town = Found(rival, "Royal Town");
		foreach (MapUnit guard in town.location.unitsOnTile.ToList()) {
			gameData.RemoveUnit(guard);
		}
		MapUnit king = King(rival, town.location);
		human.DeclareWarOn(rival, 0);
		Tile next = town.location.neighbors.Values.First(t => t.IsLand() && t.cityAtTile == null);
		MapUnit attacker = gameData.SpawnUnit(human, gameData.unitPrototypes.Find(p => p.name == "Swordsman"), next);
		attacker.hitPointsRemaining = 1000;

		CombatResult result = await attacker.Fight(king);

		Assert.Equal(CombatResult.DefenderKilled, result);
		Assert.True(rival.defeated);
		Assert.Null(town.location.cityAtTile);
		Assert.True(attacker.hitPointsRemaining > 0);
	}

	[Fact]
	public void UnderMassRegicideTheLastKingCounts() {
		Start(new VictoryConditions { MassRegicide = true });
		City town = Found(rival, "Royal Town");
		MapUnit first = King(rival, town.location);
		MapUnit second = King(rival, town.location);

		gameData.RemoveUnit(first);
		Assert.False(rival.defeated);

		gameData.RemoveUnit(second);
		Assert.True(rival.defeated);
	}

	[Fact]
	public void WithoutRegicideAKingIsJustAUnit() {
		Start(new VictoryConditions());
		City town = Found(rival, "Royal Town");
		MapUnit king = King(rival, town.location);

		gameData.RemoveUnit(king);

		Assert.False(rival.defeated);
		Assert.Single(rival.cities);
	}

	[Fact]
	public void UnderEliminationLosingACityEndsTheCivilization() {
		Start(new VictoryConditions { CityElimination = true });
		City lost = Found(rival, "Lost Town");
		City other = Found(rival, "Other Town");
		Tile otherSite = other.location;

		CityInteractions.CaptureCity(human, lost);

		Assert.True(rival.defeated);
		Assert.Equal(human, lost.owner);
		Assert.Null(otherSite.cityAtTile);
		Assert.Empty(rival.units);
	}

	[Fact]
	public void TheEditorMayAllowMoreLostCities() {
		Start(new VictoryConditions { CityElimination = true });
		gameData.rules.CityEliminationCount = 2;
		City first = Found(rival, "First");
		City second = Found(rival, "Second");
		Found(rival, "Third");

		CityInteractions.CaptureCity(human, first);
		Assert.False(rival.defeated);
		Assert.Equal(1, rival.citiesLost);

		Player loaded = new SavePlayer(rival).ToPlayer(gameData.map, gameData.players.Select(p => p.civilization).ToList(),
			gameData.governments, gameData.techs, gameData.rules, new HashSet<Alliance>());
		Assert.Equal(1, loaded.citiesLost);

		CityInteractions.RazeCity(human, second);
		Assert.True(rival.defeated);
	}

	[Fact]
	public void ACityTradedAwayIsNotLost() {
		Start(new VictoryConditions { CityElimination = true });
		Found(rival, "Capital");
		City traded = Found(rival, "Traded");

		CityInteractions.TradeCity(traded, human);

		Assert.False(rival.defeated);
		Assert.Equal(0, rival.citiesLost);
	}

	[Fact]
	public void TheAIKeepsItsKingSafe() {
		Start(new VictoryConditions { Regicide = true });
		City capital = Found(rival, "Capital");
		MapUnit king = King(rival, capital.location);

		Assert.Equal("KingAI", PlayerAI.GetAIForUnit(king, rival).GetType().Name);
	}
}
