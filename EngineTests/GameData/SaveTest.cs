using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Threading.Tasks;
using C7Engine;
using C7Engine.Lua;
using C7GameData;
using C7GameData.Save;
using EngineTests.Utils;
using Newtonsoft.Json.Linq;
using QueryCiv3;
using Xunit;
using Serilog;

namespace EngineTests.GameData;

public class SaveTests : IClassFixture<SaveGameFixture> {
	SaveGameFixture fixture;

	public enum SaveType {
		basic,
		standalone
	}

	public SaveTests(SaveGameFixture fixture) {
		this.fixture = fixture;
	}

	[Fact]
	public void EveryLuaEnumHasAnAotRootForIos() {
		// MoonSharp needs each enum array at startup, even for types not used in saves.
		var converters = SaveJsonContext.CreateOptions().Converters;
		var missing = typeof(Player).Assembly.GetTypes()
			.Where(t => t.Namespace == "C7GameData" && t.IsEnum && (t.IsPublic || t.IsNestedPublic))
			.Where(t => !converters.Any(c => c.CanConvert(t)))
			.Select(t => t.FullName);
		Assert.Empty(missing);
	}

	[Theory]
	[InlineData("inflows.result.wealth.commerce")]
	[InlineData("inflows.result.обогащение.commerce")]
	public void LocalizedWealthRetainsItsLuaFunctionAcrossSaves(string path) {
		var saved = new SaveInflow {
			name = "Обогащение",
			localYield = [new(InflowYield.commerce, path)]
		};
		var next = new SaveInflow(new Inflow(saved, fixture.behaviors));
		Assert.Equal("Обогащение", next.name);
		Assert.Equal("inflows.result.wealth.commerce", Assert.Single(next.localYield).yieldCalculation);
		Assert.NotNull(new Inflow(next, fixture.behaviors).GetInflowYieldFunc(InflowYield.commerce));
	}

	[Fact]
	public void BrokenCustomYieldDoesNotSilentlyTurnIntoWealth() {
		var saved = new SaveInflow {
			name = "Обогащение",
			localYield = [new(InflowYield.commerce, "custom.missing")]
		};
		Assert.Throws<ArgumentException>(() => new Inflow(saved, fixture.behaviors));
	}

	[Fact]
	public void IpadCheckpointCanReplaceAndReadADesktopSave() {
		var save = fixture.standaloneSaveGame;
		string path = Path.GetTempFileName();
		try {
			save.Save(path);
			long size = new FileInfo(path).Length;
			var expected = save.ToJson();
			Assert.True(System.Text.Json.Nodes.JsonNode.DeepEquals(expected, IosSaveJson.Read(path).ToJson()));
			save.Save(path, streamForIos: true);
			Assert.True(new FileInfo(path).Length < size);
			Assert.True(System.Text.Json.Nodes.JsonNode.DeepEquals(expected, SaveGame.LoadFromJSON(File.ReadAllText(path)).ToJson()));
			Assert.True(System.Text.Json.Nodes.JsonNode.DeepEquals(expected, IosSaveJson.Read(path).ToJson()));
			File.WriteAllText(path, expected.ToJsonString(), System.Text.Encoding.Unicode);
			Assert.True(System.Text.Json.Nodes.JsonNode.DeepEquals(expected, IosSaveJson.Read(path).ToJson()));
		} finally {
			File.Delete(path);
		}
	}

	[Fact]
	public void IpadAndDesktopResolveTheSameUltimatumAfterReload() {
		var start = fixture.saveGame.Clone().ToGameData(fixture.behaviors);
		EngineStorage.InitializeGameDataForTests(start);
		var human = start.GetFirstHumanPlayer();
		var ai = start.players.First(p => !p.isHuman && !p.isBarbarians);
		ai.EnsureRelationshipExists(human);
		human.gold = 300;
		ai.gold = 100;
		ai.playerRelationships[human.id].attitudeMemory = 40;
		ai.playerRelationships[human.id].giftGold = 30;
		start.aggressionOffset = 2;
		ai.playerRelationships[human.id].tributeCredit = 37;
		human.playerRelationships[ai.id].initiativeDelay = 9;
		var guard = start.unitPrototypes.First(p => p.name == "Swordsman");
		for (int i = 0; i < 5; i++) start.SpawnUnit(ai, guard, ai.units.First().location);
		var save = SaveGame.FromGameData(start);
		string path = Path.GetTempFileName();
		try {
			var desktop = Resolve(false);
			var ipad = Resolve(true);
			Assert.Equal(desktop, ipad);
			Assert.True(desktop.war);
		} finally {
			File.Delete(path);
			EngineStorage.messagesToUI.Clear();
		}

		(int points, string demand, int price, bool paid, bool war, int contactTurn) Resolve(bool ipad) {
			var mode = new GameModeLoader(PathUtils.GameModesDir, new GameMode.Config("civ3"), enableIO: !ipad).Load();
			Assert.Equal(fixture.ruleset.Rules.MeltdownChancePercent, mode.Ruleset.Rules.MeltdownChancePercent);
			save.Save(path, streamForIos: ipad);
			var decoded = ipad ? IosSaveJson.Read(path) : SaveGame.LoadFromJSON(File.ReadAllText(path));
			var game = decoded.ToGameData(mode.behaviors);
			EngineStorage.InitializeGameDataForTests(game);
			var leader = game.GetPlayer(ai.id);
			var player = game.GetPlayer(human.id);
			Assert.Equal(2, game.aggressionOffset);
			Assert.Equal(2, Attitude.AggressionModifier(leader, game));
			Assert.Equal(37, leader.playerRelationships[player.id].tributeCredit);
			Assert.Equal(9, player.playerRelationships[leader.id].initiativeDelay);
			int points = Attitude.Points(leader, player, game);
			var demand = Tribute.DemandFor(leader, player, game);
			Assert.NotNull(demand);
			int price = demand.GoldEquivalentFor(game, leader, player);
			bool paid = Tribute.DemandFromAI(game, player, leader, new TradeOffer { gold = 10 });
			return (points, demand.ToString(), price, paid, PlayerRelationship.AtWar(leader, player),
				leader.playerRelationships[player.id].refuseContactUntilTurn);
		}
	}

	[Fact]
	public void IpadRiverFeaturesMatchEveryDesktopDirection() {
		var tile = new Tile(ID.None("tile"));
		var rivers = typeof(Tile).GetFields().Where(f => f.Name.StartsWith("river") && f.FieldType == typeof(bool));
		foreach (var river in rivers) {
			river.SetValue(tile, true);
			var saved = new SaveTile();
			saved.AddRiverFeatures(tile);
			Assert.Equal(river.Name, Assert.Single(saved.features));
			river.SetValue(tile, false);
		}
	}

	[Fact]
	public void NativeSaveFormatMatchesDesktop() {
		var save = fixture.standaloneSaveGame;
		var options = SaveJsonContext.CreateOptions();
		var json = System.Text.Json.JsonSerializer.SerializeToNode(save, options);
		Assert.True(System.Text.Json.Nodes.JsonNode.DeepEquals(save.ToJson(), json));
		var loaded = System.Text.Json.JsonSerializer.Deserialize<SaveGame>(json, options);
		Assert.True(System.Text.Json.Nodes.JsonNode.DeepEquals(save.ToJson(), loaded.ToJson()));
	}

	// be careful when using this, tests that use it might be using stale data,
	// initialized from another unrelated test that ran before the test you are running now
	private SaveGame GetSave(SaveType type) {
		return type switch {
			SaveType.basic => fixture.saveGame,
			SaveType.standalone => fixture.standaloneSaveGame,
			_ => throw new ArgumentOutOfRangeException()
		};
	}

	private SaveGame GetFreshSave(SaveType type) {
		return type switch {
			SaveType.basic => new SaveGameFixture().saveGame,
			SaveType.standalone => new SaveGameFixture().standaloneSaveGame,
			_ => throw new ArgumentOutOfRangeException()
		};
	}

	private static string GetMd5FileHash(string path) {
		if (!File.Exists(path)) {
			return "";
		}
		using MD5 md5 = MD5.Create();
		using FileStream fileStream = File.OpenRead(path);
		byte[] hashBytes = md5.ComputeHash(fileStream);
		return BitConverter.ToString(hashBytes).Replace("-", "").ToLower();
	}

	[Theory]
	[InlineData(SaveType.basic, "basic")]
	[InlineData(SaveType.standalone, "standalone")]
	public void SimpleSave(SaveType saveType, string outputFilePostfix) {
		// simple load SaveGame and save to file:
		string outputNeverGameDataPath = PathUtils.getDataPath($"output/static-save-never-game-data-{outputFilePostfix}.json");

		// load SaveGame but convert to and from GameData before saving to file:
		string outputWasGameDataPath = PathUtils.getDataPath($"output/static-save-was-game-data-{outputFilePostfix}.json");

		SaveGame developerSave = GetFreshSave(saveType);
		developerSave.Save(outputNeverGameDataPath);

		C7GameData.GameData gameData = ToGameData(developerSave);
		SaveGame saveWasGameData = SaveGame.FromGameData(gameData);
		saveWasGameData.Save(outputWasGameDataPath);

		string[] savedNeverGameData = File.ReadAllLines(outputNeverGameDataPath);
		string[] savedWasGameData = File.ReadAllLines(outputWasGameDataPath);

		// saved files should not be empty
		Assert.NotEmpty(savedNeverGameData);
		Assert.NotEmpty(savedWasGameData);

		string neverGameDataText = File.ReadAllText(outputNeverGameDataPath);
		string wasGameDataText = File.ReadAllText(outputWasGameDataPath);

		JObject neverGameDataJson = JObject.Parse(neverGameDataText);
		JObject wasGameDataJson = JObject.Parse(wasGameDataText);

		// saved files should be the same as the original
		Assert.True(JToken.DeepEquals(wasGameDataJson, neverGameDataJson));
	}

	private void WaitForStartTurnMessage() {
		while (true) {
			EngineStorage.ProcessNextMessageToEngine();

			while (EngineStorage.TryDequeueNextMessageToUI(out MessageToUI msg)) {
				if (msg is MsgStartTurn)
					return;
			}
		}
	}

	private async Task<Player> CreateHeadlessGame(string path, string biqPath, Func<string, string> getPediaIconsPath) {
		GameParams options = new(biqPath) {
			GetPediaIconsPath = getPediaIconsPath,
			GameModeLoader = (_) => { return fixture.behaviors; },
		};
		var player = CreateGame.createGame(path, options).Result;
		TurnHandling.OnBeginTurn();
		TurnHandling.InitTurnData();
		await TurnHandling.AdvanceTurn();
		return player;
	}

	private async Task<Player> CreateHeadlessGame(SaveGame game) {
		var player = CreateGame.createGame(game, (_) => { return fixture.behaviors; }).Result;
		TurnHandling.OnBeginTurn();
		TurnHandling.InitTurnData();
		await TurnHandling.AdvanceTurn();
		return player;
	}

	private C7GameData.GameData ToGameData(SaveGame game) {
		return game.ToGameData(fixture.behaviors);
	}

	[Fact]
	public void WorldCharacteristicsSurviveSaveRoundTrip() {
		SaveGame save = SaveGame.FromGameData(ToGameData(GetSave(SaveType.basic)));
		save.WorldCharacteristics = new WorldCharacteristics {
			worldSize = new WorldSize { name = "Standard", width = 100, height = 100 },
			landform = WorldCharacteristics.Landform.Continents,
			oceanCoverage = WorldCharacteristics.OceanCoverage.Percent_70,
			climate = WorldCharacteristics.Climate.Normal,
			temperature = WorldCharacteristics.Temperature.Temperate,
			age = WorldCharacteristics.Age.Billion_4,
		};

		WorldCharacteristics roundTripped = save.Clone().WorldCharacteristics;

		Assert.Equal(save.WorldCharacteristics.worldSize.name, roundTripped.worldSize.name);
		Assert.Equal(save.WorldCharacteristics.worldSize.width, roundTripped.worldSize.width);
		Assert.Equal(save.WorldCharacteristics.worldSize.height, roundTripped.worldSize.height);
		Assert.Equal(save.WorldCharacteristics.landform, roundTripped.landform);
		Assert.Equal(save.WorldCharacteristics.oceanCoverage, roundTripped.oceanCoverage);
		Assert.Equal(save.WorldCharacteristics.climate, roundTripped.climate);
		Assert.Equal(save.WorldCharacteristics.temperature, roundTripped.temperature);
		Assert.Equal(save.WorldCharacteristics.age, roundTripped.age);
	}

	// Saves made before world characteristics were persisted must still load,
	// leaving the settings unset rather than defaulting to valid-looking values.
	[Fact]
	public void SaveWithoutWorldCharacteristicsLoadsWithThemUnset() {
		SaveGame save = SaveGame.LoadFromJSON("{}");

		Assert.Null(save.WorldCharacteristics);
	}

	[Fact]
	public void BaseRulesetBuildings_HaveNavalAndAirData() {
		Dictionary<string, Building> buildings = ToGameData(fixture.saveGame).Buildings.ToDictionary(b => b.name);

		Building coastalFortress = buildings["Coastal Fortress"];
		Assert.Equal(8, coastalFortress.navalBombardDefense);
		Assert.Equal(8, coastalFortress.navalPower);
		Assert.Equal(0, coastalFortress.airPower);
		Assert.Equal(8, buildings["SAM Missile Battery"].airPower);
		Assert.NotNull(coastalFortress.navalDefenseBonus);

		Building walls = buildings["Walls"];
		Assert.Equal(0, walls.navalBombardDefense);
		Assert.Equal(0, walls.navalPower);
		Assert.Null(walls.navalDefenseBonus);
	}

	[Fact]
	public void BaseRulesetBuildings_HaveWonderData() {
		Dictionary<string, Building> buildings = ToGameData(fixture.saveGame).Buildings.ToDictionary(b => b.name);

		Assert.Equal(buildings["Temple"], buildings["The Oracle"].greatWonderProperties.buildingWithDoubledHappiness);
		Assert.Equal(buildings["Cathedral"], buildings["Sistine Chapel"].greatWonderProperties.buildingWithDoubledHappiness);
		Assert.Null(buildings["The Pyramids"].greatWonderProperties.buildingWithDoubledHappiness);

		Assert.True(buildings["Wall Street"].HasWonderFlag(SaveBuilding.WonderFlag.TreasuryEarnsInterest));
		Assert.True(buildings["Forbidden Palace"].HasWonderFlag(SaveBuilding.WonderFlag.ReducesCorruption));
		Assert.True(buildings["Secret Police HQ"].HasWonderFlag(SaveBuilding.WonderFlag.ReducesCorruption));
		Assert.Equal("Communism", buildings["Secret Police HQ"].requiredGovernment.name);
		Assert.Null(buildings["Forbidden Palace"].requiredGovernment);
		Assert.True(buildings["Iron Works"].goodsMustBeInCityRadius);
		Assert.Equal(1, buildings["The Hanging Gardens"].contentFacesInAllCities);
	}

	private void CheckAiInvariants() {
		EngineStorage.ReadGameData((C7GameData.GameData gameData) => {
			C7GameData.GameData game = gameData;

			foreach (Player p in game.players) {
				foreach (MapUnit u in p.units) {
					if (u.unitType.name != "Settler") {
						continue;
					}

					// We don't require an escort if the settler is in a city.
					if (u.location.cityAtTile != null) {
						continue;
					}

					// This is a settler not in a city - make sure it has an escort.
					if (u.currentAI is SettlerAI settlerAi) {
						if (settlerAi.data.escort != null) {
							Assert.Equal(settlerAi.data.escort.location, u.location);
						} else {
							// This assertion is tempting, but will sometimes fire
							// if the escort is disbanded due to unit support costs.
							//
							// Assert.True(u.location.unitsOnTile.Count > 1, $"{u} {u.location}");
						}
					}
				}
			}
		});
	}

	[Theory]
	[InlineData(SaveType.basic, "basic")]
	[InlineData(SaveType.standalone, "standalone")]
	public async Task SimpleGame(SaveType saveType, string outputFilePostfix) {
		Log.Logger = new LoggerConfiguration()
			.WriteTo.Console(outputTemplate: "[{Level:u3}] {Timestamp:HH:mm:ss} {SourceContext}: {Message:lj} {NewLine}{Exception}")
			.MinimumLevel.Information()
			.CreateLogger();

		SaveGame developerSave = GetFreshSave(saveType);

		new MsgSetAnimationsEnabled(false).send();

		Player human = await CreateHeadlessGame(developerSave);

		// Make all the players AI players while we run the game in headless mode.
		human.isHuman = false;

		// Play out 50 turns.
		for (int i = 0; i < 50; ++i) {
			WaitForStartTurnMessage();
			CheckAiInvariants();
			new MsgEndTurn().send();
		}
		WaitForStartTurnMessage();

		// Make the player a human again so we can save and load the game.
		human.isHuman = true;
		C7GameData.GameData game = null;
		EngineStorage.ReadGameData((C7GameData.GameData gameData) => {
			game = gameData;
		});
		Assert.Equal(50, game.turn);

		Assert.True(game.players.Count(p => p.isIncludedInGame) == 9);
		Assert.True(game.players.Count(p => p.canBePicked) == 8);
		Assert.True(game.players.Count == 9);
		Assert.True(game.civilizations.Count == 32);

		// Save the game.
		string outputDirectSavePath = PathUtils.getDataPath($"output/headless-game-direct-save-{outputFilePostfix}.json");
		SaveGame.FromGameData(game).Save(outputDirectSavePath);

		// Load the saved game and save it again.
		string roundTrippedSavePath = PathUtils.getDataPath($"output/headless-game-round-tripped-save-{outputFilePostfix}.json");
		C7GameData.GameData roundTrippedGameData = ToGameData(SaveGame.Load(outputDirectSavePath, (string unused) => { return unused; }, (string unused) => { return unused; }));
		SaveGame.FromGameData(roundTrippedGameData).Save(roundTrippedSavePath);

		string[] directSaveLines = File.ReadAllLines(outputDirectSavePath);
		string[] roundTrippedSaveLines = File.ReadAllLines(roundTrippedSavePath);

		// The saved files should not be empty
		Assert.NotEmpty(directSaveLines);
		Assert.NotEmpty(roundTrippedSaveLines);

		// And they should be the same, despite round-tripping through the GameData format.
		Assert.Equal(directSaveLines, roundTrippedSaveLines);
	}

	[Fact]
	public async Task SaveInObserverModeIsLoadable() {
		Player human = await CreateHeadlessGame(fixture.saveGame);
		WaitForStartTurnMessage();

		// Mimic the UI's observer mode: no player is human, but the engine remembers who the human was.
		C7GameData.GameData game = null;
		EngineStorage.ReadGameData((C7GameData.GameData gameData) => { game = gameData; });
		foreach (Player p in game.players) {
			p.isHuman = false;
		}
		game.observerMode = true;

		string observerSavePath = PathUtils.getDataPath("output/observer-mode-save.json");
		SaveGame.FromGameData(game).Save(observerSavePath);

		// The save should load again and have the original human player.
		SaveGame loaded = SaveGame.Load(observerSavePath, (string unused) => { return unused; }, (string unused) => { return unused; });
		Player loadedHuman = await CreateGame.createGame(loaded, (_) => { return fixture.behaviors; });
		Assert.Equal(human.id, loadedHuman.id);
		Assert.Equal(1, EngineStorage.gameData.players.Count(p => p.isHuman));

		// Saving must not alter the running game.
		Assert.True(game.observerMode);
		Assert.DoesNotContain(game.players, p => p.isHuman);
	}

	[Fact]
	public async Task WorldWrapDetails() {
		Player human = await CreateHeadlessGame(fixture.saveGame);
		WaitForStartTurnMessage();

		C7GameData.GameData gd = null;
		EngineStorage.ReadGameData((C7GameData.GameData gameData) => { gd = gameData; });

		Tile t0 = gd.map.tileAt(97, 33);
		Tile t1 = gd.map.tileAt(99, 33);
		Tile t2 = gd.map.tileAt(1, 33);

		Assert.Equal(t0.DistanceTo(t1), 1);
		Assert.Equal(t1.DistanceTo(t0), 1);

		Assert.Equal(t1.DistanceTo(t2), 1);
		Assert.Equal(t2.DistanceTo(t1), 1);

		Assert.Equal(t0.DistanceTo(t2), 2);
		Assert.Equal(t2.DistanceTo(t0), 2);
	}


	[Fact]
	public async Task TurnTimeCalculations() {
		Player human = await CreateHeadlessGame(fixture.saveGame);
		WaitForStartTurnMessage();

		C7GameData.GameData gd = null;
		EngineStorage.ReadGameData((C7GameData.GameData gameData) => { gd = gameData; });

		// YEARS

		// --------------- 50 turn interval for 25 turns ---------------
		Assert.Equal(-4000, gd.timeOptions.GetRawNumber(0));
		Assert.Equal(0, gd.timeOptions.GetTurnFromRaw(-4000));
		Assert.Equal(-3950, gd.timeOptions.GetRawNumber(1));
		Assert.Equal(1, gd.timeOptions.GetTurnFromRaw(-3950));
		Assert.Equal(2, gd.timeOptions.GetTurnFromRaw(-3900));
		Assert.Equal(-2800, gd.timeOptions.GetRawNumber(24));
		Assert.Equal(-2750, gd.timeOptions.GetRawNumber(25));

		// --------------- 40 turn interval for 25 turns ---------------
		Assert.Equal(-2710, gd.timeOptions.GetRawNumber(26));
		Assert.Equal(26, gd.timeOptions.GetTurnFromRaw(-2710));
		Assert.Equal(-2670, gd.timeOptions.GetRawNumber(27));
		Assert.Equal(-1790, gd.timeOptions.GetRawNumber(49));
		Assert.Equal(-1750, gd.timeOptions.GetRawNumber(50));

		// --------------- 25 turn interval for 40 turns ---------------
		Assert.Equal(-1725, gd.timeOptions.GetRawNumber(51));
		Assert.Equal(52, gd.timeOptions.GetTurnFromRaw(-1700));
		Assert.Equal(-1700, gd.timeOptions.GetRawNumber(52));
		Assert.Equal(-1675, gd.timeOptions.GetRawNumber(53));
		Assert.Equal(-1525, gd.timeOptions.GetRawNumber(59));
		Assert.Equal(-775, gd.timeOptions.GetRawNumber(89));
		Assert.Equal(-750, gd.timeOptions.GetRawNumber(90));
		Assert.Equal(90, gd.timeOptions.GetTurnFromRaw(-750));

		// --------------- 20 turn interval for 50 turns ---------------
		Assert.Equal(-730, gd.timeOptions.GetRawNumber(91));
		Assert.Equal(91, gd.timeOptions.GetTurnFromRaw(-730));
		Assert.Equal(-710, gd.timeOptions.GetRawNumber(92));
		Assert.Equal(-570, gd.timeOptions.GetRawNumber(99));
		Assert.Equal(-470, gd.timeOptions.GetRawNumber(104));
		Assert.Equal(230, gd.timeOptions.GetRawNumber(139));
		Assert.Equal(250, gd.timeOptions.GetRawNumber(140));
		Assert.Equal(140, gd.timeOptions.GetTurnFromRaw(250));

		// --------------- 10 turn interval for 100 turns ---------------
		Assert.Equal(260, gd.timeOptions.GetRawNumber(141));
		Assert.Equal(141, gd.timeOptions.GetTurnFromRaw(260));
		Assert.Equal(270, gd.timeOptions.GetRawNumber(142));
		Assert.Equal(280, gd.timeOptions.GetRawNumber(143));
		Assert.Equal(600, gd.timeOptions.GetRawNumber(175));
		//...
		Assert.Equal(1230, gd.timeOptions.GetRawNumber(238));
		Assert.Equal(1240, gd.timeOptions.GetRawNumber(239));
		Assert.Equal(1250, gd.timeOptions.GetRawNumber(240));

		// --------------- 5  turn interval for 100 turns ---------------
		Assert.Equal(1255, gd.timeOptions.GetRawNumber(241));
		Assert.Equal(241, gd.timeOptions.GetTurnFromRaw(1255));
		Assert.Equal(1260, gd.timeOptions.GetRawNumber(242));
		Assert.Equal(1560, gd.timeOptions.GetRawNumber(302));
		Assert.Equal(1745, gd.timeOptions.GetRawNumber(339));
		Assert.Equal(1750, gd.timeOptions.GetRawNumber(340));

		// --------------- 2  turn interval for 100 turns ---------------
		Assert.Equal(1752, gd.timeOptions.GetRawNumber(341));
		Assert.Equal(1754, gd.timeOptions.GetRawNumber(342));
		Assert.Equal(342, gd.timeOptions.GetTurnFromRaw(1754));
		// ...
		Assert.Equal(1948, gd.timeOptions.GetRawNumber(439));
		Assert.Equal(1950, gd.timeOptions.GetRawNumber(440));

		// ---------------   1  turn interval forEVER     ---------------
		Assert.Equal(1951, gd.timeOptions.GetRawNumber(441));
		Assert.Equal(1955, gd.timeOptions.GetRawNumber(445));
		Assert.Equal(445, gd.timeOptions.GetTurnFromRaw(1955));
		Assert.Equal(2000, gd.timeOptions.GetRawNumber(490));
		Assert.Equal(2500, gd.timeOptions.GetRawNumber(990));



		// MONTHS

		gd.timeOptions = new TimeOptions() {
			baseUnit = TimeUnit.Months,
			startMonth = 0, // to simplify the math
			timeScale = new int[,] { { 25, 35, 40, 50, 100, 100, 100, 1000 }, { 12, 6, 4, 3, 2, 2, 1, 1 } }
		};

		// 12 moths every turn for 25 turns
		Assert.Equal(0, gd.timeOptions.GetRawNumber(0));

		Assert.Equal(12, gd.timeOptions.GetRawNumber(1));
		Assert.Equal(1, gd.timeOptions.GetTurnFromRaw(12));

		Assert.Equal(24, gd.timeOptions.GetRawNumber(2));
		Assert.Equal(2, gd.timeOptions.GetTurnFromRaw(24));
		Assert.Equal(0, gd.timeOptions.GetTurnFromRaw(0));

		// 6 moths every turn for 35 turns
		Assert.Equal(306, gd.timeOptions.GetRawNumber(26));
		Assert.Equal(26, gd.timeOptions.GetTurnFromRaw(306));

		// 4 moths every turn for 40 turns
		Assert.Equal(514, gd.timeOptions.GetRawNumber(61));
		Assert.Equal(61, gd.timeOptions.GetTurnFromRaw(514));

		// WEEKS

		gd.timeOptions = new TimeOptions() {
			baseUnit = TimeUnit.Weeks,
			startWeek = 0, // to simplify the math
			timeScale = new int[,] { { 25, 35, 40, 50, 100, 100, 100, 1000 }, { 8, 4, 2, 2, 2, 2, 1, 1 } }
		};

		// 8 weeks every turn for 25 turns
		Assert.Equal(0, gd.timeOptions.GetRawNumber(0));
		Assert.Equal(0, gd.timeOptions.GetTurnFromRaw(0));

		Assert.Equal(8, gd.timeOptions.GetRawNumber(1));
		Assert.Equal(1, gd.timeOptions.GetTurnFromRaw(8));

		Assert.Equal(16, gd.timeOptions.GetRawNumber(2));
		Assert.Equal(2, gd.timeOptions.GetTurnFromRaw(16));

		// 4 weeks every turn for 35 turns
		Assert.Equal(220, gd.timeOptions.GetRawNumber(30));
		Assert.Equal(30, gd.timeOptions.GetTurnFromRaw(220));

		// 2 weeks every turn for 40 turns
		Assert.Equal(342, gd.timeOptions.GetRawNumber(61));
		Assert.Equal(61, gd.timeOptions.GetTurnFromRaw(342));
	}


	[SkippableFact]
	public async void LoadSampleSaves() {
		Skip.If(Civ3TestData.ShouldSkipCiv3DependentTests(), "No Civ3 install found.");

		string savesPath = PathUtils.getDataPath("saves");
		Directory.CreateDirectory(savesPath);

		string sampleSavPath = Path.Combine(savesPath, "12345.SAV");
		if (GetMd5FileHash(sampleSavPath) != "d34dd19a76eaebe26d29d73132c2fa60") {
			using HttpClient client = new();
			byte[] fileData = await client.GetByteArrayAsync("https://drive.usercontent.google.com/download?id=1QlIavkLtPZEIv1kHK9sO0fY2yp3o2si7&confirm=y");
			File.WriteAllBytes(sampleSavPath, fileData);
		}

		IEnumerable<FileInfo> saveFiles = new DirectoryInfo(savesPath).EnumerateFiles("*.SAV");
		int i = 0;
		foreach (FileInfo saveFileInfo in saveFiles) {
			SaveGame game = null;
			C7GameData.GameData gd = null;
			Console.WriteLine(saveFileInfo.FullName);
			Exception ex = Record.Exception(() => {
				game = ImportCiv3.ImportSav(saveFileInfo.FullName, PathUtils.defaultBicPath, (relativeModePath) => {
					return PathUtils.defaultPediaIconsPath;
				}, (relativeModePath) => {
					return PathUtils.defaultCivilopediaTextPath;
				});
			});
			Assert.Null(ex);
			ex = Record.Exception(() => {
				gd = ToGameData(game);
			});
			Assert.Null(ex);
			Assert.NotNull(game);
			Assert.NotNull(gd);
			Assert.NotNull(game.WorldCharacteristics);
			Assert.NotNull(game.WorldCharacteristics.worldSize);
			game.Save(Path.Combine(PathUtils.testDirectory, "data", "output", $"gotm_save_{i}.json"));
			i++;
		}
		Assert.True(i > 0);
	}

	[SkippableFact]
	public void SavOwnersAndHistoryKeepTheirOriginalLeaderSlots() {
		Skip.If(Civ3TestData.ShouldSkipCiv3DependentTests(), "No Civ3 install found.");
		string path = PathUtils.getDataPath("saves/12345.SAV");
		Skip.IfNot(File.Exists(path), "Run LoadSampleSaves to obtain the sample.");
		var raw = new SavData(QueryCiv3.Util.ReadFile(path), QueryCiv3.Util.ReadFile(PathUtils.defaultBicPath));
		// Move the second civ beyond two unused slots, without modifying the file.
		const int slot = 5;
		Assert.Equal(-1, raw.Lead[slot].RaceID);
		(raw.Lead[2], raw.Lead[slot]) = (raw.Lead[slot], raw.Lead[2]);
		raw.Lead[slot].PlayerID = slot;
		raw.Game.HumanPlayers = MemoryMarshal.Read<IntBitmap>(BitConverter.GetBytes(1 << slot));
		raw.Game.RemainingPlayers = MemoryMarshal.Read<IntBitmap>(BitConverter.GetBytes(1 << slot));
		foreach (ref var unit in raw.Unit.AsSpan())
			if (unit.OwnerID == 2) unit.OwnerID = slot;
		raw.HistTurn[0].TurnNumber = 10;
		raw.TurnCiv[0][1] = slot;
		raw.TurnScore[0][1] = 456;
		raw.Tile[0].ExploredBy = MemoryMarshal.Read<IntBitmap>(BitConverter.GetBytes(1 << slot));
		SaveGame Import() => ImportCiv3.ImportSav(raw, _ => PathUtils.defaultPediaIconsPath,
			_ => PathUtils.defaultCivilopediaTextPath);
		var save = Import().Clone();
		var owner = save.Players[2];
		Assert.Equal(3, save.Players.Count);
		Assert.Same(owner, Assert.Single(save.Players, p => p.human));
		Assert.False(owner.defeated);
		Assert.True(save.Players[1].defeated);
		Assert.Equal(raw.Unit.Length, save.Units.Count);
		Assert.Equal(2, save.Units.Count(u => u.owner == owner.id));
		Assert.Contains(save.Map.tiles[0].id.ToString(), owner.knownTerrainImprovements.Keys);
		Assert.Equal(456, Assert.Single(save.History[owner.id.ToString()]).Score);

		raw.Unit[0].WorkerJob = int.MaxValue;
		Assert.Contains("TFRM", Assert.Throws<InvalidDataException>(Import).Message);
		raw.Unit[0].WorkerJob = -1;
		raw.Unit[0].OwnerID = 2;
		var error = Assert.Throws<InvalidDataException>(Import);
		Assert.Contains("UNIT", error.Message);
		Assert.Contains("LEAD slot 2", error.Message);
	}

	[SkippableFact]
	public void RulesWithoutAMapAreDetectedBeforeLookingForMedia() {
		Skip.If(Civ3TestData.ShouldSkipCiv3DependentTests(), "No Civ3 install found.");
		string path = PathUtils.defaultBicPath;
		Skip.If(BiqData.LoadFile(path).Wmap is { Length: > 0 }, "Custom base rules include a map.");
		string UnexpectedMedia(string _) => throw new InvalidOperationException("Unexpected media lookup");
		var error = Assert.Throws<InvalidDataException>(() => ImportCiv3.ImportBiq(path, path, UnexpectedMedia, UnexpectedMedia));
		Assert.Contains("WMAP", error.Message);
	}

	[SkippableTheory]
	[InlineData("Cheaper Upgrades")]
	[InlineData("No Civ Traits")]
	[InlineData("No Unique Units")]
	[InlineData("Quick Civ")]
	[InlineData("With Plague")]
	[InlineData("MPFastCiv3Conquests")]
	[InlineData("MPTournament")]
	public async Task GenerateScenarioWorld(string name) {
		Skip.If(Civ3TestData.ShouldSkipCiv3DependentTests(), "No Civ3 install found.");
		string path = Path.Combine(Civ3Location.GetCiv3Path(), "Conquests", "Scenarios", name + ".biq");
		Skip.IfNot(File.Exists(path), "Scenario not installed.");
		var save = ImportCiv3.ImportBiq(path, PathUtils.defaultBicPath, _ => PathUtils.defaultPediaIconsPath,
			_ => PathUtils.defaultCivilopediaTextPath, allowWorldGeneration: true);
		Assert.Empty(save.Map.tiles);
		Assert.Empty(save.Players);
		Assert.Single(save.WorldSizes.Where(w => w.isDefault));
		var size = save.WorldSizes.First();
		var setup = new GameSetup {
			playerCivilization = save.Civilizations.First(c => !c.isBarbarian),
			difficulty = save.Difficulties.First(),
			worldCharacteristics = new WorldCharacteristics {
				worldSize = size, landform = WorldCharacteristics.Landform.Pangaea,
				oceanCoverage = WorldCharacteristics.OceanCoverage.Percent_70,
				age = WorldCharacteristics.Age.Billion_4, climate = WorldCharacteristics.Climate.Normal,
				temperature = WorldCharacteristics.Temperature.Temperate
			},
			opponents = Enumerable.Repeat(new SelectedOpponent { isRandom = true }, size.numberOfCivs - 1).ToList(),
			victoryConditions = save.VictoryConditions
		};
		EngineStorage.behaviors = fixture.behaviors;
		save.Seed = 123456;
		setup.Populate(save);
		var game = ToGameData(save.Clone());
		TechEffectsTest.CheckConquestsRules(BiqData.LoadFile(path), game);
		Assert.Equal(size.width * size.height / 2, game.map.tiles.Count);
		Assert.Contains(Assert.Single(game.players.Where(p => p.isHuman)).units, u => u.unitType.isSettler);
		Assert.Equal(size.numberOfCivs, game.players.Count(p => !p.isBarbarians));
		if (name == "No Civ Traits") Assert.All(game.players, p => Assert.Empty(p.civilization.traits));
		Assert.True(game.victoryConditions.AllowConquestVictory);
		if (name == "With Plague") {
			Assert.Equal((-700, 5, 100, 80, 1000, 3), (game.plague.EarliestStart, game.plague.Variance,
				game.plague.Duration, game.plague.Strength, game.plague.GracePeriod, game.plague.MaxOccurrences));
		}
		if (name == "Quick Civ") {
			Assert.Equal(135, game.timeOptions.turnLimit);
			Assert.Equal(5, game.rules.ForestValueInShields);
		}
		Assert.Equal(name == "Quick Civ" ? 4 : 2, game.rules.FoodPerCitizen);
		if (name == "MPTournament") Assert.True(game.rules.AcceleratedProduction);
		if (name == "No Unique Units")
			Assert.DoesNotContain(game.unitPrototypes, u => !u.unproducible && u.producibleBy.Count == 1);
		if (name == "Cheaper Upgrades") Assert.True(game.rules.UpgradeCost < fixture.ruleset.Rules.UpgradeCost);
		EngineStorage.InitializeGameDataForTests(game);
		var human = game.players.Single(p => p.isHuman);
		var previous = EngineStorage.uiControllerID;
		bool animations = EngineStorage.animationsEnabled;
		try {
			EngineStorage.uiControllerID = human.id;
			EngineStorage.animationsEnabled = false;
			TurnHandling.OnBeginTurn();
			TurnHandling.InitTurnData();
			await TurnHandling.AdvanceTurn();
			int turn = game.turn;
			TurnHandling.OnEndTurn(human);
			human.hasPlayedThisTurn = true;
			await TurnHandling.AdvanceTurn();
			Assert.Equal(turn + 1, game.turn);
			Assert.Contains(game.cities, c => c.owner != human);
			foreach (var city in game.cities)
				Assert.Equal((city.residents.Count - city.ResisterCount()) * game.rules.FoodPerCitizen, city.FoodConsumedPerTurn());
		} finally {
			EngineStorage.messagesToUI.Clear();
			EngineStorage.uiControllerID = previous;
			EngineStorage.animationsEnabled = animations;
		}
	}

	[SkippableTheory]
	[InlineData("Intro1 Ancient Treasures.biq")]
	[InlineData("Intro2 The Three Sisters.biq")]
	[InlineData("Intro3 New Alliances.biq")]
	public async Task IntroScenarioFirstTurn(string name) {
		Skip.If(Civ3TestData.ShouldSkipCiv3DependentTests(), "No Civ3 install found.");
		Skip.IfNot(File.Exists(Path.Combine(Civ3Location.GetCiv3Path(), "Conquests/Conquests", name)), name);
		await CheckScenariosInCiv3Subfolder("Conquests/Conquests", [name], "intro");
	}

	[SkippableFact]
	public async Task LoadAllConquestScenarios() {
		Skip.If(Civ3TestData.ShouldSkipCiv3DependentTests(), "No Civ3 install found.");

		string[] singleplayerScenarios = {
			"1 Mesopotamia.biq",
			// "2 Rise of Rome.biq" is covered by LoadRiseOfRomeScenario below
			"3 Fall of Rome.biq",
			"4 Middle Ages.biq",
			"5 Mesoamerica.biq",
			"6 Age of Discovery.biq",
			"7 Sengoku - Sword of the Shogun.biq",
			"8 Napoleonic Europe.biq",
			"9 WWII in the Pacific.biq",
		};
		string[] multiplayerScenarios = {
			"1 MP Mesopotamia.biq",
			"2 MP Rise of Rome.biq",
			"3 MP Fall of Rome.biq",
			"4 MP Middle Ages.biq",
			"5 MP Mesoamerica.biq",
			"6 MP Age of Discovery.biq",
			"7 MP Sengoku - Sword of the Shogun.biq",
			"8 MP Napoleonic Europe.biq",
			"9 MP WWII in the Pacific.biq",
		};
		// MP denotes the map variant. Both sets run a local turn.
		await CheckScenariosInCiv3Subfolder("Conquests/Conquests", singleplayerScenarios, "singleplayer");
		await CheckScenariosInCiv3Subfolder("Conquests/Scenarios", multiplayerScenarios, "multiplayer");
	}

	// "2 Rise of Rome.biq" is missing from the Conquests folder in some
	// recent releases of the game. We test it separately from the rest of the
	// scenarios so that its absence only skips this one test, instead of
	// failing (or requiring us to silently tolerate missing files in)
	// LoadAllConquestScenarios as a whole.
	private const string RiseOfRomeScenarioName = "2 Rise of Rome.biq";

	[SkippableFact]
	public async Task LoadRiseOfRomeScenario() {
		Skip.If(Civ3TestData.ShouldSkipCiv3DependentTests(), "No Civ3 install found.");

		string scenarioPath = Path.Combine(Civ3Location.GetCiv3Path(), "Conquests/Conquests", RiseOfRomeScenarioName);
		Skip.If(!File.Exists(scenarioPath), $"{RiseOfRomeScenarioName} not present in this Civ3 installation.");

		await CheckScenariosInCiv3Subfolder("Conquests/Conquests", new[] { RiseOfRomeScenarioName }, "singleplayer");
	}

	private async Task CheckScenariosInCiv3Subfolder(string subfolder, string[] scenarioNamesToTest, string basename) {
		string conquests = Path.Join(Civ3Location.GetCiv3Path(), subfolder);
		DirectoryInfo directoryInfo = new DirectoryInfo(conquests);
		IEnumerable<FileInfo> saveFiles = directoryInfo.EnumerateFiles().Where(fi => scenarioNamesToTest.Contains(fi.Name));
		Assert.True(
			scenarioNamesToTest.Count() == saveFiles.Count(),
			$"Expected {scenarioNamesToTest.Count()} files but got {saveFiles.Count()}"
		);
		foreach (FileInfo saveFileInfo in saveFiles) {
			string name = saveFileInfo.Name;
			SaveGame game = null;
			C7GameData.GameData gd = null;

			Func<string, string> getPediaIconsPath = (relativeModPath) => {
				if (!RuntimeInformation.IsOSPlatform(OSPlatform.Windows)) {
					relativeModPath = relativeModPath.Replace("\\conquests\\", "/Conquests/");
				}

				return Path.GetFullPath(Path.Combine(Civ3Location.GetCiv3Path(), subfolder, relativeModPath, "Text", "PediaIcons.txt"));
			};

			Func<string, string> getCivilopediaTextPath = (relativeModPath) => {
				return Path.Combine(Civ3Location.GetCiv3Path(), "Conquests", "Text", "Civilopedia.txt");
			};

			EngineStorage.animationsEnabled = false;

			Exception ex = Record.Exception(() => {
				game = ImportCiv3.ImportBiq(saveFileInfo.FullName, PathUtils.defaultBicPath, getPediaIconsPath, getCivilopediaTextPath);
			});
			Assert.True(ex == null, name + ": " + ex?.ToString());
			ex = Record.Exception(() => {
				gd = ToGameData(game);
			});
			Assert.True(ex == null, name + ":" + ex?.ToString());
			Assert.NotNull(game);
			Assert.NotNull(gd);
			Assert.NotEqual(-1, gd.seed);
			TechEffectsTest.CheckConquestsRules(BiqData.LoadFile(saveFileInfo.FullName), gd);

			if (name == "Intro1 Ancient Treasures.biq") Assert.Equal(25, gd.rules.StartingTreasury);
			if (name == "2 Rise of Rome.biq")
				Assert.Equal(new[] { 5, 6, 8 }, gd.governments.Select(g => g.scienceRateCap).Where(r => r < 10).Order());
			if (name == "9 WWII in the Pacific.biq")
				Assert.Single(gd.unitPrototypes.Where(u => !u.requiresSupport));
			if (name == RiseOfRomeScenarioName) {
				var rules = BiqData.LoadFile(saveFileInfo.FullName);
				var restored = game.Clone();
				Assert.Equal(rules.Tech.Select(t => t.Flavors), restored.Techs.Select(t => t.Flavors));
				Assert.Equal(rules.Bldg.Where(b => b.CivilopediaEntry != "BLDG_Wealth").Select(b => b.Flavors), restored.Buildings.Select(b => b.Flavors));
				for (int i = 0; i < rules.Race.Length; ++i) {
					int mask = rules.Race[i].Flavors;
					if (System.Numerics.BitOperations.PopCount((uint)mask) != 1) continue;
					int column = System.Numerics.BitOperations.TrailingZeroCount((uint)mask);
					for (int row = 0; row < rules.Flav.Length; ++row)
						Assert.Equal(rules.Flav[row].FlavorRelationship[column], restored.Civilizations[i].FlavorAffinity(1 << row));
				}
			}
			if (name == "5 Mesoamerica.biq")
				Assert.Contains(gd.governments, g => !g.transitionType && g.requiresMaintenance == false);
			if (name == "5 Mesoamerica.biq")
				Assert.Equal("TECH_Blood_Cult", gd.techs.Single(t => t.EnablesMobilization).CivilopediaEntry);
			if (name == "4 Middle Ages.biq") Assert.Equal(4, gd.techs.Count(t => t.CannotBeTraded));
			if (name == "3 Fall of Rome.biq") Assert.Single(gd.techs.Where(t => t.CannotBeTraded));
			if (name is "6 Age of Discovery.biq" or "9 WWII in the Pacific.biq")
				Assert.Equal(3, gd.techs.Count(t => t.CannotBeTraded));
			if (name == "Intro2 The Three Sisters.biq") {
				Assert.True(gd.victoryConditions.ReverseCaptureTheFlag && gd.rules.RespawnFlags);
				Assert.Equal((75, 6000), (gd.rules.FlagGold, gd.rules.FlagPoints));
				Assert.Equal(4, gd.mapUnits.Count(u => u.unitType.isFlag));
				Assert.Equal(3, VictoryPoints.Locations(gd).Count());
			}
			if (name == "Intro3 New Alliances.biq") Assert.Equal(925, gd.plague.EarliestStart);
			if (name is "Intro2 The Three Sisters.biq" or "5 Mesoamerica.biq" or "6 Age of Discovery.biq") {
				Assert.Single(gd.techs.Where(t => t.PermitsSacrifice));
				Assert.Single(gd.unitPrototypes.Where(p => p.actions.Contains(UnitAction.Sacrifice)));
			}
			if (name == "4 Middle Ages.biq") {
				Assert.True(gd.victoryConditions.ReverseCaptureTheFlag);
				Assert.Equal((500, 10000), (gd.rules.FlagGold, gd.rules.FlagPoints));
				Assert.Single(VictoryPoints.Locations(gd));
				Assert.Contains(gd.mapUnits, u => u.unitType.isFlag);
			}
			if (name == "6 Age of Discovery.biq") {
				Assert.True(gd.victoryConditions.CaptureTheFlag && gd.rules.CaptureAnyFlag);
				Assert.Equal((200, 1000), (gd.rules.FlagGold, gd.rules.FlagPoints));
				Assert.Contains(gd.unitPrototypes, p => p.isFlag);
			}

			// The world characteristics are imported from the scenario and
			// survive conversion to game data.
			Assert.NotNull(game.WorldCharacteristics);
			Assert.NotNull(game.WorldCharacteristics.worldSize);
			Assert.Equal(game.WorldCharacteristics.worldSize.name, gd.worldCharacteristics.worldSize.name);
			Assert.Equal(game.WorldCharacteristics.worldSize.width, gd.worldCharacteristics.worldSize.width);
			Assert.Equal(game.WorldCharacteristics.worldSize.height, gd.worldCharacteristics.worldSize.height);
			Assert.Equal(game.WorldCharacteristics.landform, gd.worldCharacteristics.landform);
			Assert.Equal(game.WorldCharacteristics.oceanCoverage, gd.worldCharacteristics.oceanCoverage);
			Assert.Equal(game.WorldCharacteristics.climate, gd.worldCharacteristics.climate);
			Assert.Equal(game.WorldCharacteristics.temperature, gd.worldCharacteristics.temperature);
			Assert.Equal(game.WorldCharacteristics.age, gd.worldCharacteristics.age);

			if (name == "3 Fall of Rome.biq") {
				Assert.Equal(34, gd.map.tiles.Count(t => t.HasFortress));
				var colony = Assert.Single(gd.map.tiles, t => t.HasColony);
				Assert.Equal(game.Players[5].id, colony.colonyOwner);
			}
			if (name == "9 WWII in the Pacific.biq") {
				Assert.Equal(2, gd.map.tiles.Count(t => t.HasAirfield));
				Assert.Equal(7, gd.map.tiles.Count(t => t.HasRadarTower));
				Assert.Equal(4, game.Map.tiles.Count(t => t.overlays.Contains(Tile.TileOverlays.BARRICADE)));
				Assert.Equal(game.Players[1].id, gd.map.tileAt(4, 40).airfieldOwner);
				Assert.Equal(game.Players[2].id, gd.map.tileAt(80, 34).radarTowerOwner);
			}

			CheckPlayableCivs(name, game);
			CheckAlliances(name, gd);
			CheckStartingUnits(name, game);
			CheckGovernors(name, game);

			// Check that the human player has at least one settler or city in
			// each scenario, when looking at the SaveGame.
			foreach (SavePlayer player in game.Players) {
				int settlerCount = 0;
				int totalUnitCount = 0;
				foreach (SaveUnit su in game.Units) {
					if (su.owner == player.id) {
						++totalUnitCount;
						if (game.UnitPrototypes.Any(u => u.name == su.prototype && u.actions.Contains(UnitAction.BuildCity))) {
							++settlerCount;
						}
					}
				}

				int cityCount = 0;
				foreach (SaveCity sc in game.Cities) {
					if (sc.owner == player.id) {
						++cityCount;
					}
				}

				// The human player should always have either a city or a settler.
				if (player.human) {
					Assert.True(cityCount + settlerCount > 0,
						name + " : " + player.civilization);
				}
			}

			// And check again, looking at the GameData.
			foreach (Player player in gd.players) {
				int settlerCount = 0;
				int totalUnitCount = 0;
				foreach (MapUnit mu in player.units) {
					++totalUnitCount;
					if (mu.unitType.isSettler) {
						++settlerCount;
					}
				}
				int cityCount = player.cities.Count;

				// The human player should always have either a city or a settler.
				if (player.isHuman) {
					Assert.True(cityCount + settlerCount > 0,
						name + " : " + player.civilization.name);
				}
			}

			game.Save(Path.Combine(PathUtils.testDirectory, "data", "output", $"{basename}_{name[0]}.json"));

			Player human = await CreateHeadlessGame(saveFileInfo.FullName, PathUtils.defaultBicPath, getPediaIconsPath);
			human.isHuman = false;
			WaitForStartTurnMessage();
			int before = EngineStorage.gameData.turn;
			new MsgEndTurn().send();
			WaitForStartTurnMessage();
			Assert.Equal(before + 1, EngineStorage.gameData.turn);
		}
	}

	private void CheckPlayableCivs(string name, SaveGame game) {
		Console.WriteLine($"Running playability test for {name}");

		// Playable checks
		// 4 Middle Ages.biq
		if (name.Equals("4 Middle Ages.biq")) {
			Assert.True(game.Players.Count(p => p.isIncludedInGame) == 19);
			Assert.True(game.Players.Count(p => p.canBePicked) == 13);
			Assert.True(game.Players.Count == 19);
			Assert.True(game.Civilizations.Count == 20);

			Assert.DoesNotContain(game.Players, p => p.civilization == CivName(game, "RACE_Mongols"));

			Assert.Contains(game.Civilizations, c => c.civilopediaEntry == "RACE_Mongols");
			Assert.Contains(game.Civilizations, c => c.civilopediaEntry == "RACE_BULGARS");
			Assert.Contains(game.Civilizations, c => c.civilopediaEntry == "RACE_POLES");

			foreach (var gamePlayer in game.Players) {
				if (gamePlayer.civilization == CivName(game, "RACE_Turks")) {
					Assert.True(gamePlayer.primaryColorIndex == 14);
				}
			}

			// make sure barbarian save units are assigned correctly to the barbarian civ
			foreach (var gameUnit in game.Units) {
				// there is a horseman barb + barb camp unit in this location
				if (gameUnit.currentLocation is { X: 7, Y: 103 }) {
					Assert.Contains("barbarianCamp", game.Map.tiles.Find(t => t.X == 7 && t.Y == 103).overlays);
					Assert.True(game.Players.Find(p => p.id == gameUnit.owner).civilization == CivName(game, "RACE_BARBARIANS"));
				}
			}
		}
		// 4 MP Middle Ages.biq
		if (name.Equals("4 MP Middle Ages.biq")) {
			Assert.True(game.Players.Count(p => p.isIncludedInGame) == 9);
			Assert.True(game.Players.Count(p => p.canBePicked) == 8);
			Assert.True(game.Players.Count == 9);
			Assert.True(game.Civilizations.Count == 20);

			Assert.DoesNotContain(game.Players, p => p.civilization == CivName(game, "RACE_Mongols"));
			Assert.DoesNotContain(game.Players, p => p.civilization == CivName(game, "RACE_BULGARS"));
			Assert.DoesNotContain(game.Players, p => p.civilization == CivName(game, "RACE_POLES"));

			Assert.Contains(game.Civilizations, c => c.civilopediaEntry == "RACE_Mongols");
			Assert.Contains(game.Civilizations, c => c.civilopediaEntry == "RACE_BULGARS");
			Assert.Contains(game.Civilizations, c => c.civilopediaEntry == "RACE_POLES");
		}
		// 6 Age of Discovery.biq
		if (name.Equals("6 Age of Discovery.biq")) {
			Assert.Equal(16, game.Rules.BuildingDefensiveBonus);
			Assert.Equal(16, game.Rules.CitizenDefensiveBonus);
			Assert.Contains(game.Buildings, b => b.civilopediaEntry == "BLDG_Trace_Italienne" && b.bombardDefense == 15);
			Assert.True(game.Players.Count(p => p.isIncludedInGame) == 10);
			Assert.True(game.Players.Count(p => p.canBePicked) == 8);
			Assert.True(game.Players.Count == 10);
			Assert.True(game.Civilizations.Count == 10);

			Assert.Contains(game.Players, p => p.civilization == CivName(game, "RACE_IROQUOIS"));
			Assert.Contains(game.Players, p => p.civilization == CivName(game, "RACE_FRENCH"));
			Assert.Contains(game.Players, p => p.civilization == CivName(game, "RACE_Mayans"));

			Assert.Contains(game.Civilizations, c => c.civilopediaEntry == "RACE_IROQUOIS");
			Assert.Contains(game.Civilizations, c => c.civilopediaEntry == "RACE_FRENCH");
			Assert.Contains(game.Civilizations, c => c.civilopediaEntry == "RACE_Mayans");
		}
		// 6 MP Age of Discovery.biq
		if (name.Equals("6 MP Age of Discovery.biq")) {
			Assert.True(game.Players.Count(p => p.isIncludedInGame) == 9);
			Assert.True(game.Players.Count(p => p.canBePicked) == 8);
			Assert.True(game.Players.Count == 9);
			Assert.True(game.Civilizations.Count == 10);

			Assert.DoesNotContain(game.Players, p => p.civilization == CivName(game, "RACE_IROQUOIS"));
			Assert.Contains(game.Players, p => p.civilization == CivName(game, "RACE_FRENCH"));
			Assert.Contains(game.Players, p => p.civilization == CivName(game, "RACE_Mayans"));

			Assert.Contains(game.Civilizations, c => c.civilopediaEntry == "RACE_IROQUOIS");
			Assert.Contains(game.Civilizations, c => c.civilopediaEntry == "RACE_FRENCH");
			Assert.Contains(game.Civilizations, c => c.civilopediaEntry == "RACE_Mayans");
		}
		// 8 Napoleonic Europe.biq
		if (name.Equals("8 Napoleonic Europe.biq")) {
			Assert.True(game.Players.Count(p => p.isIncludedInGame) == 13);
			Assert.True(game.Players.Count(p => p.canBePicked) == 7);
			Assert.True(game.Players.Count == 13);
			Assert.True(game.Civilizations.Count == 13);

			Assert.Contains(game.Players, p => p.civilization == CivName(game, "RACE_Celts"));
			Assert.Contains(game.Players, p => p.civilization == CivName(game, "RACE_PORTUGAL"));
			Assert.Contains(game.Players, p => p.civilization == CivName(game, "RACE_NETHERLANDS"));
			Assert.Contains(game.Players, p => p.civilization == CivName(game, "RACE_ROMANS"));

			Assert.Contains(game.Civilizations, c => c.civilopediaEntry == "RACE_Celts");
			Assert.Contains(game.Civilizations, c => c.civilopediaEntry == "RACE_PORTUGAL");
			Assert.Contains(game.Civilizations, c => c.civilopediaEntry == "RACE_NETHERLANDS");
			Assert.Contains(game.Civilizations, c => c.civilopediaEntry == "RACE_ROMANS");
		}
		// 8 MP Napoleonic Europe.biq
		if (name.Equals("8 MP Napoleonic Europe.biq")) {
			Assert.True(game.Players.Count(p => p.isIncludedInGame) == 9);
			Assert.True(game.Players.Count(p => p.canBePicked) == 7);
			Assert.True(game.Players.Count == 9);
			Assert.True(game.Civilizations.Count == 13);

			Assert.DoesNotContain(game.Players, p => p.civilization == CivName(game, "RACE_Celts"));
			Assert.DoesNotContain(game.Players, p => p.civilization == CivName(game, "RACE_PORTUGAL"));
			Assert.DoesNotContain(game.Players, p => p.civilization == CivName(game, "RACE_NETHERLANDS"));
			Assert.DoesNotContain(game.Players, p => p.civilization == CivName(game, "RACE_ROMANS"));

			Assert.Contains(game.Civilizations, c => c.civilopediaEntry == "RACE_Celts");
			Assert.Contains(game.Civilizations, c => c.civilopediaEntry == "RACE_PORTUGAL");
			Assert.Contains(game.Civilizations, c => c.civilopediaEntry == "RACE_NETHERLANDS");
			Assert.Contains(game.Civilizations, c => c.civilopediaEntry == "RACE_ROMANS");
		}
	}

	// Civs are found by their Civilopedia key: their names are in the
	// language of the Civ3 edition.
	private static string CivName(SaveGame game, string key) {
		return game.Civilizations.First(c => c.civilopediaEntry == key).name;
	}

	// The units placed in the scenario plus those on the starting locations:
	// a player's own starting units when the scenario has custom player data
	// (none at all in Napoleonic Europe, a Citizen for the Romans in Rise of
	// Rome), otherwise the two default ones. Each barbarian camp adds two.
	private void CheckStartingUnits(string name, SaveGame game) {
		int? expected = name switch {
			"1 Mesopotamia.biq" => 55 + 7 * 2 + 23 * 2,
			// The Romans a Citizen and a Worker, one civ a Settler and two Workers.
			"2 Rise of Rome.biq" => 234 + 2 + 6 * 2 + 3 + 25 * 2,
			// Two start units and a king for each clan: a regicide scenario
			// whose kings are placed automatically.
			"7 Sengoku - Sword of the Shogun.biq" => 18 * 2 + 18 + 43 * 2,
			"8 Napoleonic Europe.biq" => 269,
			"9 WWII in the Pacific.biq" => 455 + 5,
			_ => null,
		};
		if (expected != null) {
			Assert.Equal(expected, game.Units.Count);
		}
		if (name == "2 Rise of Rome.biq") {
			// The 13 placed in the scenario and one for each civ but the
			// Romans, who start with a Citizen instead.
			string settler = game.UnitPrototypes.Find(p => p.civilopediaEntry == "PRTO_Settler").name;
			Assert.Equal(13 + 7, game.Units.Count(u => u.prototype == settler));
		}
		if (name == "7 Sengoku - Sword of the Shogun.biq") {
			Assert.True(game.VictoryConditions.Regicide);
			foreach (SavePlayer player in game.Players.Where(p => p.civilization != null)) {
				Civilization civ = game.Civilizations.Find(c => c.name == player.civilization);
				if (civ.isBarbarian) {
					continue;
				}
				SaveUnit king = Assert.Single(game.Units, u => u.owner == player.id && u.prototype == civ.kingUnit);
				Assert.Contains(game.Units, u => u.owner == player.id && u != king
					&& (u.currentLocation.X, u.currentLocation.Y) == (king.currentLocation.X, king.currentLocation.Y));
			}
		}
	}

	// The editor's civilization governor: the barbarian peoples of Rise of
	// Rome build no wonders, the colonial powers of the Age of Discovery no
	// culture.
	private void CheckGovernors(string name, SaveGame game) {
		Civilization Civ(string entry) => game.Civilizations.First(c => c.civilopediaEntry == entry);
		if (name == "2 Rise of Rome.biq") {
			Assert.True(Civ("RACE_Vikings").noWonders);
			Assert.True(Civ("RACE_Vikings").noSmallWonders);
			Assert.False(Civ("RACE_ROMANS").noWonders);
		}
		if (name == "6 Age of Discovery.biq") {
			Assert.True(Civ("RACE_ENGLISH").cultureNever);
			Assert.False(Civ("RACE_ENGLISH").cultureOften);
		}
	}

	private void CheckAlliances(string name, C7GameData.GameData gd) {
		var players = gd.players;

		if (name.Equals("8 Napoleonic Europe.biq")) {
			var france = players.First(p => p.civilization.civilopediaEntry == "RACE_FRENCH");
			var denmark = players.First(p => p.civilization.civilopediaEntry == "RACE_Celts");
			var britain = players.First(p => p.civilization.civilopediaEntry == "RACE_ENGLISH");
			var netherlands = players.First(p => p.civilization.civilopediaEntry == "RACE_NETHERLANDS");
			var portugal = players.First(p => p.civilization.civilopediaEntry == "RACE_PORTUGAL");
			var naples = players.First(p => p.civilization.civilopediaEntry == "RACE_ROMANS");
			var austria = players.First(p => p.civilization.civilopediaEntry == "RACE_AUSTRIA");
			var spain = players.First(p => p.civilization.civilopediaEntry == "RACE_Spanish");

			Assert.True(france.alliance.name == "French Coalition");
			Assert.True(denmark.alliance.name == "French Coalition");

			Assert.True(austria.alliance == null);
			Assert.True(spain.alliance == null);

			Assert.False(gd.AreInLockedPeace(austria, spain));
			Assert.False(gd.AreInLockedWar(austria, spain));

			Assert.True(britain.alliance.name == "English Coalition");
			Assert.True(netherlands.alliance.name == "English Coalition");
			Assert.True(portugal.alliance.name == "English Coalition");
			Assert.True(naples.alliance.name == "English Coalition");

			Assert.True(gd.AreInLockedPeace(france, denmark));
			Assert.True(gd.AreInLockedPeace(britain, portugal));
			Assert.True(gd.AreInLockedWar(france, britain));
			Assert.True(gd.AreInLockedWar(denmark, naples));

			Assert.True(france.playerRelationships[britain.id].AtWar());
			Assert.True(denmark.playerRelationships[naples.id].AtWar());

			// Each nation plays for itself ("Individual" victory type).
			Assert.False(gd.victoryConditions.CoalitionVictory);
			Assert.False(Coalition.SameSide(gd, france, denmark));
			Assert.Contains(gd.victories, v => v is DominationVictory);
		}

		if (name.Equals("9 WWII in the Pacific.biq")) {
			var usa = players.First(p => p.civilization.civilopediaEntry == "RACE_AMERICAN");
			var china = players.First(p => p.civilization.civilopediaEntry == "RACE_CHINESE");
			var commonwealth = players.First(p => p.civilization.civilopediaEntry == "RACE_ENGLISH");
			var netherlands = players.First(p => p.civilization.civilopediaEntry == "RACE_NETHERLANDS");
			var japan = players.First(p => p.civilization.civilopediaEntry == "RACE_JAPANESE");

			Assert.True(usa.alliance.name == "Allies");
			Assert.True(china.alliance.name == "Allies");
			Assert.True(commonwealth.alliance.name == "Allies");
			Assert.True(netherlands.alliance.name == "Allies");

			Assert.True(japan.alliance.name == "Japanese Empire");

			Assert.True(gd.AreInLockedPeace(usa, china));
			Assert.True(gd.AreInLockedPeace(netherlands, china));
			Assert.True(gd.AreInLockedPeace(usa, commonwealth));

			Assert.True(gd.AreInLockedWar(netherlands, japan));
			Assert.True(gd.AreInLockedWar(china, japan));
			Assert.True(gd.AreInLockedWar(usa, japan));

			Assert.True(usa.playerRelationships[japan.id].AtWar());
			Assert.True(china.playerRelationships[japan.id].AtWar());
			Assert.True(Treaties.HasEmbassy(usa, china));
			Assert.True(Treaties.HasEmbassy(china, usa));

			// The Allies win or lose together ("Coalition" victory type).
			Assert.True(gd.victoryConditions.CoalitionVictory);
			Assert.True(Coalition.SameSide(gd, usa, china));
			Assert.False(Coalition.SameSide(gd, usa, japan));
			Assert.Equal(4, Coalition.Members(gd, netherlands).Count);
			Assert.Contains(gd.victories, v => v is DominationVictory);
			Assert.DoesNotContain(gd.victories, v => v is ConquestVictory);

			// Victory points: the scenario's limit and values, and its 31
			// victory locations.
			Assert.Contains(gd.victories, v => v is VictoryPointsVictory);
			Assert.Equal(40000, gd.rules.VictoryPointLimit);
			Assert.Equal(30, gd.rules.VictoryLocationPoints);
			Assert.Equal(0, gd.rules.WonderVictoryPoints);
			Assert.Equal(31, VictoryPoints.Locations(gd).Count());
		}
	}
}
