using System.Linq;
using C7Engine;
using C7GameData;
using EngineTests.Utils;
using Xunit;

namespace EngineTests.GameData;

// The moods in cities of real Conquests saves, all with two citizens born
// content: France at war as a Republic in Napoleonic Europe, and Mayan cities
// after hurrying production.
public class CitizenMoodTest : IClassFixture<SaveGameFixture> {
	private readonly C7GameData.GameData gameData;
	private readonly Player human;

	public CitizenMoodTest(SaveGameFixture fixture) {
		EngineStorage.animationsEnabled = false;
		EngineStorage.messagesToUI.Clear();
		gameData = fixture.saveGame.Clone().ToGameData(fixture.behaviors);
		EngineStorage.InitializeGameDataForTests(gameData);
		human = gameData.players.First(p => p.isHuman);
	}

	// `content` counts building faces and military police, `happy` luxuries
	// (with the marketplace) and luxury spending.
	[Theory]
	[InlineData(8, 6, 11, 9, 2, 6, 0)] // Paris
	[InlineData(5, 1, 11, 7, 3, 1, 1)] // Caen
	[InlineData(4, 1, 9, 6, 3, 0, 1)]  // Limoges
	[InlineData(5, 4, 6, 7, 0, 5, 0)]  // Orleans, a turn of war earlier
	[InlineData(3, 1, 6, 5, 1, 2, 0)]  // Valence, likewise
	[InlineData(5, 2, 3, 2, 1, 3, 1)]  // Copan
	[InlineData(5, 2, 4, 2, 2, 2, 1)]  // Yaxchilan
	[InlineData(6, 4, 4, 4, 0, 6, 0)]  // Chichen Itza
	public void MoodsMatchConquestsSaves(int laborers, int content, int happy, int unhappy, int h, int c, int u) {
		Tile tile = gameData.map.tiles.First(t => t.IsLand() && t.IsAllowCities() && t.unitsOnTile.Count == 0);
		City city = CityInteractions.BuildCity(tile, human, "Paris");
		human.luxuryRate = 0;
		gameData.gameDifficulty.NumberOfCitizensBornContent = 2;
		CitizenType laborer = gameData.citizenTypes.Find(x => x.IsDefaultCitizen);
		city.residents.Clear();
		for (int i = 0; i < laborers; i++)
			city.residents.Add(new CityResident { city = city, citizenType = laborer, nationality = human.civilization });
		if (happy > 0)
			city.residents.Add(new CityResident { city = city, citizenType = new CitizenType { Luxuries = happy }, nationality = human.civilization });
		Building solace = gameData.Buildings.First(b => b.name == "Temple");
		solace.contentFacesInCity = content;
		city.constructed_buildings.Clear();
		city.AddBuilding(solace);
		Assert.Empty(city.GetLuxuries(gameData));
		city.turnsOfUnhappinessDueToPopRushing = unhappy * gameData.rules.TurnPenaltyForEachHurrySacrifice;

		city.RecalculateCitizenMoods(gameData);

		int Count(CityResident.Mood mood) => city.residents.Count(r => r.IsLaborer && r.mood == mood);
		Assert.Equal((h, c, u), (Count(CityResident.Mood.Happy), Count(CityResident.Mood.Content), Count(CityResident.Mood.Unhappy)));
	}
}
