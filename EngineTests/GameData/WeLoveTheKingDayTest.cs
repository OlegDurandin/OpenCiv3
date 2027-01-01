using System.Linq;
using C7Engine;
using C7Engine.AI;
using C7GameData;
using C7GameData.Save;
using EngineTests.Utils;
using Xunit;

namespace EngineTests.GameData;

// Conquests (0x4be4d0): a city celebrates We Love the King Day when it is not
// starving, has no unhappy or resisting citizens, has more happy citizens than
// content ones and is at least the minimum size (6 in Civ3). While celebrating, a city wastes fewer
// shields (CivFanatics "Everything about corruption: C3C edition").
public class WeLoveTheKingDayTest : IClassFixture<SaveGameFixture> {
	private readonly C7GameData.GameData gameData;
	private readonly Player human;

	public WeLoveTheKingDayTest(SaveGameFixture fixture) {
		EngineStorage.animationsEnabled = false;
		EngineStorage.messagesToUI.Clear();
		gameData = fixture.saveGame.Clone().ToGameData(fixture.behaviors);
		EngineStorage.InitializeGameDataForTests(gameData);
		human = gameData.players.First(p => p.isHuman);
	}

	private static bool IsFree(Tile t) => t.IsLand() && t.unitsOnTile.Count == 0 && !t.HasCity();

	private City BuildCityAtDistance(int minDistance, string name) {
		Tile start = human.units[0].location;
		Tile tile = start.GetTilesWithinRankDistance(minDistance + 6)
			.Where(t => t.DistanceTo(start) >= minDistance && IsFree(t) && t.neighbors.Values.All(n => !n.HasCity()))
			.OrderBy(t => t.DistanceTo(start))
			.First();
		return CityInteractions.BuildCity(tile, human, name);
	}

	// A city of the given size whose laborers have the given moods, in order.
	// Terrain is made fertile so the city never starves, whatever the map.
	private City CityWithMoods(params CityResident.Mood[] moods) {
		foreach (TerrainType terrain in gameData.terrainTypes) {
			terrain.baseFoodProduction = 4;
		}
		City city = BuildCityAtDistance(0, "Partytown");
		CitizenType laborer = gameData.citizenTypes.Find(x => x.IsDefaultCitizen);
		while (city.residents.Count < moods.Length) {
			CityResident resident = new() { city = city, citizenType = laborer, nationality = human.civilization };
			city.AddCitizen(resident);
			CityTileAssignmentAI.AssignNewCitizenToTile(gameData, resident);
		}
		for (int i = 0; i < moods.Length; ++i) {
			city.residents[i].mood = moods[i];
		}
		return city;
	}

	private static CityResident.Mood[] Moods(int happy, int content, int unhappy) =>
		Enumerable.Repeat(CityResident.Mood.Happy, happy)
			.Concat(Enumerable.Repeat(CityResident.Mood.Content, content))
			.Concat(Enumerable.Repeat(CityResident.Mood.Unhappy, unhappy))
			.ToArray();

	[Fact]
	public void MinimumSizeComesFromTheRules() {
		Assert.Equal(6, gameData.rules.MinimumPopulationForWeLoveTheKing);
	}

	[Fact]
	public void HappyCityCelebrates() {
		City city = CityWithMoods(Moods(happy: 4, content: 2, unhappy: 0));
		Assert.True(city.FoodGrowthPerTurn() >= 0);

		Assert.True(city.QualifiesForWeLoveTheKingDay());
	}

	[Fact]
	public void AnyUnhappyCitizenPreventsTheCelebration() {
		City city = CityWithMoods(Moods(happy: 5, content: 0, unhappy: 1));

		Assert.False(city.QualifiesForWeLoveTheKingDay());
	}

	[Theory]
	[InlineData(3, 3, false)]
	[InlineData(3, 4, false)]
	[InlineData(4, 3, true)]
	public void MoreCitizensMustBeHappyThanContent(int happy, int content, bool expected) {
		City city = CityWithMoods(Moods(happy, content, unhappy: 0));
		Assert.True(city.FoodGrowthPerTurn() >= 0);
		Assert.Equal(expected, city.QualifiesForWeLoveTheKingDay());
	}

	// Whatever mood they had as laborers, specialists count only toward the
	// size of the city.
	[Theory]
	[InlineData(CityResident.Mood.Happy, 1, 1, false)]
	[InlineData(CityResident.Mood.Content, 1, 1, false)]
	[InlineData(CityResident.Mood.Happy, 2, 0, true)]
	[InlineData(CityResident.Mood.Content, 2, 0, true)]
	[InlineData(CityResident.Mood.Unhappy, 2, 0, true)]
	public void SpecialistsAreNeitherHappyNorContent(CityResident.Mood before, int happy, int content, bool expected) {
		City city = CityWithMoods(Enumerable.Repeat(before, 4).Concat(Moods(happy, content, unhappy: 0)).ToArray());
		foreach (var resident in city.residents.Take(4)) {
			resident.tileWorked.personWorkingTile = null;
			resident.tileWorked = Tile.NONE;
			resident.citizenType = new CitizenType { Research = 3 };
		}
		city.residents.Last().tileWorked.overlayTerrainType.baseFoodProduction = 12;
		Assert.True(city.FoodGrowthPerTurn() >= 0);
		Assert.Equal(expected, city.QualifiesForWeLoveTheKingDay());
	}

	[Fact]
	public void SmallCitiesDoNotCelebrate() {
		City city = CityWithMoods(Moods(happy: 5, content: 0, unhappy: 0));

		Assert.False(city.QualifiesForWeLoveTheKingDay());
	}

	[Fact]
	public void CitiesInDisorderDoNotCelebrate() {
		City city = CityWithMoods(Moods(happy: 4, content: 2, unhappy: 0));
		city.isInCivilDisorder = true;

		Assert.False(city.QualifiesForWeLoveTheKingDay());
	}

	[Fact]
	public void CapitalConnectionAndLostCourthouseChangeLossesImmediately() {
		var capital = BuildCityAtDistance(0, "Capital");
		var far = BuildCityAtDistance(8, "Faraway");
		gameData.gameDifficulty.CorruptionPercentage = 100;
		var airport = gameData.Buildings.First(b => b.allowsAirTrade);
		capital.AddBuilding(airport);
		human.DoCorruptionCalculations(gameData);
		float isolated = far.corruption;
		far.AddBuilding(airport);
		float connected = far.waste;
		Assert.True(connected < isolated);
		Assert.Equal(connected, far.corruption);
		var court = gameData.Buildings.First(b => b.reducesCorruption);
		far.AddBuilding(court);
		far.CalculateCorruption(gameData);
		Assert.True(far.corruption < connected);
		far.RemoveBuilding(far.constructed_buildings.Single(cb => cb.building == court));
		Assert.Equal(connected, far.corruption);
		capital.RemoveBuilding(capital.constructed_buildings.Single(cb => cb.building == airport));
		Assert.Equal(isolated, far.corruption);
		Assert.Equal(isolated, far.waste);
	}

	[Fact]
	public void CelebrationReducesWasteButNotCorruption() {
		BuildCityAtDistance(0, "Capital");
		City far = BuildCityAtDistance(8, "Faraway");

		human.DoCorruptionCalculations(gameData);
		float corruption = far.corruption;
		Assert.True(corruption > 0);
		Assert.Equal(corruption, far.waste);

		far.celebratingWeLoveTheKingDay = true;
		human.DoCorruptionCalculations(gameData);

		Assert.Equal(corruption, far.corruption);
		Assert.True(far.waste < corruption);
	}

	[Theory]
	[InlineData(0)]
	[InlineData(50)]
	[InlineData(100)]
	public void ScenarioScalesCityLossesIncludingCelebrations(int percent) {
		BuildCityAtDistance(0, "Capital");
		City far = BuildCityAtDistance(8, "Faraway");
		far.celebratingWeLoveTheKingDay = true;
		gameData.gameDifficulty.CorruptionPercentage = 100;
		human.DoCorruptionCalculations(gameData);
		float normal = far.corruption;
		float waste = far.waste;
		Assert.InRange(normal, 0.001f, 0.89f);
		Assert.True(waste > 0 && waste < normal);

		gameData.gameDifficulty.CorruptionPercentage = percent;
		human.DoCorruptionCalculations(gameData);
		float scale = percent / 100f;
		Assert.Equal(normal * scale, far.corruption, 5);
		Assert.Equal(waste * scale, far.waste, 5);
		if (scale == 0) {
			Assert.Equal(0, far.CurrentProductionYield().corrupt);
			Assert.Equal(0, far.CurrentCommerceYieldRaw().corrupted);
		}
	}

	[Theory]
	[InlineData(3, .5f, 1)]
	[InlineData(5, .5f, 2)]
	[InlineData(10, .25f, 7)]
	[InlineData(1, .9f, 1)]
	[InlineData(0, .9f, 0)]
	public void RoundedLossesPreserveTotalAndMinimum(int total, float rate, int expected) {
		var output = new CorruptableValue(total, rate);
		Assert.Equal(expected, output.useful);
		Assert.Equal(total, output.useful + output.corrupt);
	}

	[Fact]
	public void CelebrationIsSaved() {
		City city = BuildCityAtDistance(0, "Partytown");
		city.celebratingWeLoveTheKingDay = true;

		Assert.True(new SaveCity(city).celebratingWeLoveTheKingDay);
	}

	private static string[] Popups() => EngineStorage.messagesToUI.OfType<MsgShowTemporaryPopup>()
		.Select(m => m.message).Where(m => m.Contains("King Day")).ToArray();

	// Civ3's WELOVEKINGOVER: the end of a celebration is announced.
	[Fact]
	public void TheEndOfACelebrationIsAnnounced() {
		City city = BuildCityAtDistance(0, "Partytown");
		city.celebratingWeLoveTheKingDay = true;

		human.RecalculateCitizenMoods(gameData, goIntoDisorderIfUnhappy: true);

		Assert.False(city.celebratingWeLoveTheKingDay);
		Assert.Contains("We Love the King Day in Partytown is over.", Popups());
	}

	[Fact]
	public void NothingIsAnnouncedWhileNothingChanges() {
		BuildCityAtDistance(0, "Partytown");

		human.RecalculateCitizenMoods(gameData, goIntoDisorderIfUnhappy: true);
		human.RecalculateCitizenMoods(gameData, goIntoDisorderIfUnhappy: true);

		Assert.Empty(Popups());
	}

	[Fact]
	public void OnlyTheHumanIsTold() {
		Player ai = gameData.players.First(p => !p.isHuman && !p.isBarbarians);
		Tile start = ai.units[0].location;
		Tile tile = start.GetTilesWithinRankDistance(6).Where(IsFree).OrderBy(t => t.DistanceTo(start)).First();
		City city = CityInteractions.BuildCity(tile, ai, "Elsewhere");
		city.celebratingWeLoveTheKingDay = true;

		ai.RecalculateCitizenMoods(gameData, goIntoDisorderIfUnhappy: true);

		Assert.False(city.celebratingWeLoveTheKingDay);
		Assert.Empty(Popups());
	}
}
