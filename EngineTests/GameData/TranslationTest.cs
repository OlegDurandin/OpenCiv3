using System;
using System.Linq;
using C7Engine;
using C7GameData;
using EngineTests.Utils;
using Xunit;

namespace EngineTests.GameData;

// The engine passes the text it builds through C7Engine.Translation, which
// the UI connects to its translations.
public class TranslationTest : IClassFixture<SaveGameFixture>, IDisposable {
	private readonly C7GameData.GameData gameData;
	private readonly Player us;

	public TranslationTest(SaveGameFixture fixture) {
		EngineStorage.animationsEnabled = false;
		// Engine message queue is static; parallelization is disabled repo-wide (XunitSettings.cs)
		EngineStorage.messagesToUI.Clear();
		gameData = fixture.saveGame.Clone().ToGameData(fixture.behaviors);
		EngineStorage.InitializeGameDataForTests(gameData);
		us = gameData.players.First(p => !p.isHuman && !p.isBarbarians);

		// A stand-in for the Russian translations.
		Translation.Translator = (message, context) => message switch {
			"New {0}" => "Новый {0}",
			"The city is in disorder and cannot hurry production." => "В городе беспорядки.",
			_ when message == us.civilization.cityNames[0] => "Первый город",
			_ => message,
		};
	}

	public void Dispose() {
		Translation.Translator = (message, context) => message;
		EngineStorage.messagesToUI.Clear();
	}

	private City Found(string name) {
		Tile site = gameData.map.tiles
			.Where(t => t.IsLand() && t.IsAllowCities() && t.unitsOnTile.Count == 0 && t.cityAtTile == null)
			.First(t => gameData.cities.All(c => c.location.DistanceTo(t) >= 3));
		return CityInteractions.BuildCity(site, us, name);
	}

	[Fact]
	public void NewCitiesAreNamedInThePlayersLanguage() {
		Assert.Equal("Первый город", us.GetNextCityName());

		// Once every name is taken, the names come round again as "New ...".
		foreach (string _ in us.civilization.cityNames) {
			Found(us.GetNextCityName());
		}
		Assert.Equal("Новый Первый город", us.GetNextCityName());
	}

	[Fact]
	public void EngineMessagesAreTranslated() {
		City city = Found(us.GetNextCityName());
		city.isInCivilDisorder = true;

		Assert.Equal("В городе беспорядки.", city.GetHurryProductionDetails().errorMessage);
	}

	[Fact]
	public void WithoutTranslationsTheEnglishTextIsKept() {
		Translation.Translator = (message, context) => message;

		Assert.Equal(us.civilization.cityNames[0], us.GetNextCityName());
	}
}
