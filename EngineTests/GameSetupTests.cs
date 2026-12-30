using System.Collections.Generic;
using System.Linq;
using C7Engine;
using C7Engine.Lua;
using C7GameData;
using C7GameData.Save;
using EngineTests.Utils;
using IniParser.Model;
using Xunit;

namespace EngineTests;

public class GameSetupTests {
	[Fact]
	public void StandaloneGameLoadsWithoutConsoleStreams() {
		GameMode.Config config = new("civ3", ["standalone"]);
		var mode = new GameModeLoader(PathUtils.GameModesDir, config, enableIO: false).Load();

		Assert.True(mode.textures.Item1.Globals.Get("io").IsNil());
		Assert.Same(mode.textures.Item1, mode.audio.Item1);
		Assert.NotEmpty(mode.GetSave().Civilizations);
		Assert.True(mode.behaviors.ImportFunc<System.Func<int>>("gameplay.golden_age.duration")() > 0);
	}

	[Fact]
	public void StandaloneTerrainMapperResolvesTileSpriteWithoutConsoleStreams() {
		GameMode.Config config = new("civ3", ["standalone"]);
		var mode = new GameModeLoader(PathUtils.GameModesDir, config, enableIO: false).Load();
		var (script, textures) = mode.textures;
		var terrain = textures.Get("terrain").Table.Get("base").Table;
		var tile = new Tile(ID.None("tile")) { ExtraInfo = new() };

		var sprite = script.Call(terrain.Get("map_object_to_sprite"), terrain, tile).Table;

		Assert.Equal("Art/Terrain/xtgc.png", sprite.Get("path").String);
	}

	[Fact]
	public void ClassicMediaReplacesStandaloneArtWithoutChangingSavedRules() {
		GameMode.Config config = new("civ3", ["standalone"]);
		var standalone = GameMode.Load(PathUtils.GameModesDir, config);
		var classic = GameMode.Load(PathUtils.GameModesDir, new("civ3"));
		var settler = new UnitPrototype { name = "Settler", shieldCost = 73 };
		var game = new C7GameData.GameData(42) { gameModeConfig = config, unitPrototypes = [settler] };

		standalone.ApplyUnitMedia(game);
		Assert.Equal("Carthaginian Settler", settler.art.mainArt.defaultName);
		classic.ApplyUnitMedia(game);
		Assert.Equal("Settler", settler.art.mainArt.defaultName);
		Assert.Same(config, game.gameModeConfig);
		Assert.Equal(73, Assert.Single(game.unitPrototypes).shieldCost);
		standalone.ApplyUnitMedia(game);
		Assert.Equal("Carthaginian Settler", settler.art.mainArt.defaultName);
	}

	private static (SaveGame save, WorldCharacteristics wc) CreateTestWorld() {
		GameMode.Config config = new("civ3");
		SaveGame save = GameMode.Load(PathUtils.GameModesDir, config).GetSave();

		WorldSize worldSize = new() {
			width = 60,
			height = 60,
			numberOfCivs = 4,
			distanceBetweenCivs = 8,
			techRate = 240,
			optimalNumberOfCities = 20,
		};

		save.Seed = 42;
		save.BarbarianInfo.barbarianActivity = BarbarianActivity.Roaming;

		WorldCharacteristics wc = new() {
			landform = WorldCharacteristics.Landform.Pangaea,
			oceanCoverage = WorldCharacteristics.OceanCoverage.Percent_70,
			age = WorldCharacteristics.Age.Billion_4,
			climate = WorldCharacteristics.Climate.Normal,
			temperature = WorldCharacteristics.Temperature.Temperate,
			worldSize = worldSize,
		};

		return (save, wc);
	}

	[Fact]
	public void SetupReservesNamedRivalsAndKeepsAggressionSeparateFromPersonalities() {
		(SaveGame save, WorldCharacteristics wc) = CreateTestWorld();
		var civs = save.Civilizations.Where(c => !c.isBarbarian).Take(2).ToList();
		civs[0].aggression = 0;
		civs[1].aggression = 1;
		var setup = new GameSetup {
			playerCivilization = civs[0], difficulty = save.Difficulties.First(), worldCharacteristics = wc,
			opponents = [new SelectedOpponent { isRandom = true }, new SelectedOpponent { Name = civs[1].name }],
			aggressionOffset = 2,
			victoryConditions = new VictoryConditions(),
		};
		setup.Populate(save);
		Assert.Equal(civs[1].name, save.Players.Last().civilization);
		Assert.Equal(0, civs[0].aggression);
		Assert.Equal(1, civs[1].aggression);
		Assert.Equal(2, save.AggressionOffset);
	}

	[Fact]
	public void NoneOpponentsDoNotBecomePlayers() {
		(SaveGame save, WorldCharacteristics wc) = CreateTestWorld();

		GameSetup gameSetup = new() {
			playerCivilization = save.Civilizations.First(c => !c.isBarbarian),
			difficulty = save.Difficulties.First(),
			worldCharacteristics = wc,
			opponents = [
				new SelectedOpponent { isNone = true },
				new SelectedOpponent { isRandom = true },
				new SelectedOpponent { isNone = true },
			],
			victoryConditions = new VictoryConditions()
		};

		gameSetup.Populate(save);

		// Barbarian + human + one rival; the two NONE slots add no players.
		Assert.Equal(3, save.Players.Count);
		string barbarianCiv = save.Civilizations.First(c => c.isBarbarian).name;
		Assert.Equal(2, save.Players.Count(p => p.civilization != barbarianCiv));

		// Starts are generated for the map's maximum civ count.
		Assert.Equal(wc.worldSize.numberOfCivs, save.Map.startingLocations.Count);
	}

	// All NONE rivals means a solo game: only the barbarian and the human.
	[Fact]
	public void AllNoneOpponentsMakeSoloGame() {
		(SaveGame save, WorldCharacteristics wc) = CreateTestWorld();

		GameSetup gameSetup = new() {
			playerCivilization = save.Civilizations.First(c => !c.isBarbarian),
			difficulty = save.Difficulties.First(),
			worldCharacteristics = wc,
			opponents = [
				new SelectedOpponent { isNone = true },
				new SelectedOpponent { isNone = true },
				new SelectedOpponent { isNone = true },
			],
			victoryConditions = new VictoryConditions()
		};

		gameSetup.Populate(save);

		Assert.Equal(2, save.Players.Count);
		string barbarianCiv = save.Civilizations.First(c => c.isBarbarian).name;
		Assert.Equal(1, save.Players.Count(p => p.civilization != barbarianCiv));

		// Starts are generated for the map's maximum civ count.
		Assert.Equal(wc.worldSize.numberOfCivs, save.Map.startingLocations.Count);
	}

	[Fact]
	public void PopulateResolvesSeedAndStoresWorldCharacteristics() {
		(SaveGame save, WorldCharacteristics wc) = CreateTestWorld();
		save.Seed = -1;

		GameSetup gameSetup = new() {
			playerCivilization = save.Civilizations.First(c => !c.isBarbarian),
			difficulty = save.Difficulties.First(),
			worldCharacteristics = wc,
			opponents = [new SelectedOpponent { isNone = true }],
			victoryConditions = new VictoryConditions()
		};

		gameSetup.Populate(save);

		// A random seed is generated when none is specified.
		Assert.NotEqual(-1, save.Seed);

		// The requested settings are stored for later display and saving.
		Assert.Equal(wc.worldSize.name, save.WorldCharacteristics.worldSize.name);
		Assert.Equal(wc.worldSize.width, save.WorldCharacteristics.worldSize.width);
		Assert.Equal(wc.worldSize.height, save.WorldCharacteristics.worldSize.height);
		Assert.Equal(wc.landform, save.WorldCharacteristics.landform);
		Assert.Equal(wc.oceanCoverage, save.WorldCharacteristics.oceanCoverage);
		Assert.Equal(wc.climate, save.WorldCharacteristics.climate);
		Assert.Equal(wc.temperature, save.WorldCharacteristics.temperature);
		Assert.Equal(wc.age, save.WorldCharacteristics.age);

		// The stored dimensions match the generated map, so the size displays
		// as its name rather than "Custom".
		Assert.Equal(save.Map.tilesWide, save.WorldCharacteristics.worldSize.width);
		Assert.Equal(save.Map.tilesTall, save.WorldCharacteristics.worldSize.height);
	}

	private static readonly List<Civilization> availableCivs = [
		new Civilization { name = "Rome" },
		new Civilization { name = "Germany" },
	];

	// Parse against a scratch settings store so the tests don't touch C7.ini.
	private static List<SelectedOpponent> OpponentsFromStored(string storedValue, int expectedCount) {
		IniData previousSettings = C7Settings.settings;
		try {
			C7Settings.settings = new IniData();
			C7Settings.SetValue(C7Settings.LastGame.SectionName, C7Settings.LastGame.Opponents, storedValue);
			return GameSetup.OpponentsFromSettings(availableCivs, expectedCount);
		} finally {
			C7Settings.settings = previousSettings;
		}
	}

	[Fact]
	public void OpponentsFromSettingsPadsMissingEntriesWithRandom() {
		List<SelectedOpponent> opponents = OpponentsFromStored("", 3);

		Assert.Equal(3, opponents.Count);
		Assert.All(opponents, opponent => Assert.True(opponent.isRandom));
	}

	[Fact]
	public void OpponentsFromSettingsRestoresStoredSelections() {
		List<SelectedOpponent> opponents = OpponentsFromStored("Rome|NONE|Random|Germany", 3);

		// Parsed in stored order, truncated to the expected count.
		Assert.Equal(3, opponents.Count);
		Assert.Equal("Rome", opponents[0].Name);
		Assert.True(opponents[1].isNone);
		Assert.True(opponents[2].isRandom);

		// Short stored lists are padded with random.
		List<SelectedOpponent> padded = OpponentsFromStored("NONE", 2);
		Assert.True(padded[0].isNone);
		Assert.True(padded[1].isRandom);
	}

	[Fact]
	public void OpponentsFromSettingsTurnsUnknownCivsIntoRandom() {
		List<SelectedOpponent> opponents = OpponentsFromStored("Atlantis|NONE", 2);

		Assert.True(opponents[0].isRandom);
		Assert.True(opponents[1].isNone);
	}
}
