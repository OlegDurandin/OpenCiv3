using System.Linq;
using C7Engine;
using C7GameData;
using C7GameData.Save;
using EngineTests.Utils;
using Xunit;

namespace EngineTests.AI;

// How the AI values culture and wonders when choosing what to build (see
// ChooseProducible.CultureScore and Forbidden).
public class CultureStrategyTest : IClassFixture<SaveGameFixture>, System.IDisposable {
	private readonly SaveGameFixture fixture;
	private C7GameData.GameData gameData;
	private Player ai;
	private Player rival;
	private City city;
	private City rivalCity;

	public CultureStrategyTest(SaveGameFixture fixture) {
		this.fixture = fixture;
		Start(culturalVictory: true);
	}

	public void Dispose() {
		EngineStorage.messagesToUI.Clear();
	}

	private void Start(bool culturalVictory) {
		SaveGame save = fixture.saveGame.Clone();
		save.VictoryConditions = new VictoryConditions { AllowCulturalVictory = culturalVictory };
		gameData = save.ToGameData(fixture.behaviors);
		EngineStorage.InitializeGameDataForTests(gameData);
		EngineStorage.messagesToUI.Clear();
		ai = gameData.players.First(p => !p.isHuman && !p.isBarbarians);
		rival = gameData.players.First(p => p.isHuman);
		ai.civilization.cultureOften = false;
		city = Found(ai, "Delphi");
		rivalCity = Found(rival, "Sparta");
		foreach (City c in gameData.cities) {
			c.perPlayerCulture[c.owner] = 0;
		}
	}

	private City Found(Player owner, string name) {
		Tile site = gameData.map.tiles
			.Where(t => t.IsLand() && t.IsAllowCities() && t.cityAtTile == null && t.unitsOnTile.Count == 0)
			.First(t => gameData.cities.All(c => c.location.DistanceTo(t) >= 4));
		return CityInteractions.BuildCity(site, owner, name);
	}

	private Building Temple => gameData.Buildings.First(b => b.culturePerTurn > 0 && b.greatWonderProperties == null && !b.isSmallWonder);
	private Building GreatWonder => gameData.Buildings.First(b => b.greatWonderProperties != null);
	private Building SmallWonder => gameData.Buildings.First(b => b.isSmallWonder);

	[Fact]
	public void TempleGetsPriorityWhenTheEntertainerIsNeededOnAFarm() {
		ai.PersonalDifficulty(gameData).NumberOfCitizensBornContent = 1;
		ai.luxuryRate = 0;
		var fields = city.GetWorkableTiles();
		foreach (var tile in fields) {
			tile.Resource = Resource.NONE;
			tile.overlays.Clear();
			tile.baseTerrainType = tile.overlayTerrainType = gameData.terrainTypes.First(t => t.Key == "plains");
		}
		var farmer = city.residents.Single();
		if (farmer.tileWorked != Tile.NONE) farmer.tileWorked.personWorkingTile = null;
		farmer.tileWorked = fields[0];
		fields[0].personWorkingTile = farmer;
		var artist = new CityResident { city = city, nationality = ai.civilization,
			citizenType = ai.GetKnownSpecialists(gameData).MaxBy(t => t.Luxuries) };
		city.AddCitizen(artist);
		var temple = gameData.Buildings.First(b => b.civilopediaEntry == "BLDG_Temple");
		Assert.Equal(City.Mood.Happy, city.RecalculateCitizenMoods(gameData));
		Assert.Equal(-1, city.FoodGrowthPerTurn());
		var ordinary = ChooseProducible.Score(city, ai, temple);
		city.lastConquestTurn = gameData.turn - 1;
		city.foodStored = city.TurnsToProduce(temple) - 1;
		Assert.Equal(ordinary, ChooseProducible.Score(city, ai, temple));
		++city.foodStored;
		Assert.True(ChooseProducible.Score(city, ai, temple) > ordinary);
		Assert.Same(Tile.NONE, artist.tileWorked);
		Assert.Same(farmer, fields[0].personWorkingTile);
	}

	[Fact]
	public void VisibleRaidersTakePriorityOverStartingAWonderEvenWithGold() {
		var warrior = gameData.unitPrototypes.First(p => p.name == "Warrior");
		var wonder = GreatWonder;
		wonder.shieldCost = 10;
		ai.gold = 1000;
		gameData.SpawnUnit(ai, warrior, city.location);
		var approach = city.location.GetLandNeighbors().First();
		gameData.SpawnUnit(gameData.players.First(p => p.isBarbarians), warrior, approach);
		ai.tileKnowledge.activeTiles.Remove(approach);
		Assert.True(ChooseProducible.WonderBid(city, wonder, gameData) > 0);
		ai.tileKnowledge.activeTiles.Add(approach);
		Assert.Equal(int.MinValue, ChooseProducible.WonderBid(city, wonder, gameData));
		Assert.True(ChooseProducible.Score(city, ai, warrior) >= 100);
	}

	[Fact]
	public void WonderRaceUsesKnownAdvancesButNotForeignProduction() {
		var wonder = gameData.Buildings.First(b => b.IsGreatWonder() && b.requiredTech != null);
		wonder.shieldCost = 10;
		ai.EnsureRelationshipExists(rival);
		rival.knownTechs.Remove(wonder.requiredTech.id);
		Assert.Equal(int.MinValue, ChooseProducible.WonderBid(city, wonder, gameData));
		gameData.SpawnUnit(ai, gameData.unitPrototypes.First(p => p.name == "Warrior"), city.location);
		int alone = ChooseProducible.WonderBid(city, wonder, gameData);
		Assert.True(alone > 0);
		rival.knownTechs.Add(wonder.requiredTech.id);
		int race = ChooseProducible.WonderBid(city, wonder, gameData);
		Assert.True(race > alone);
		rivalCity.SetItemBeingProduced(wonder);
		rivalCity.SetStoredShields(8);
		Assert.Equal(race, ChooseProducible.WonderBid(city, wonder, gameData));
	}

	[Fact]
	public void SmallEmpiresAvoidParallelWondersUnlessNearlyFinished() {
		gameData.SpawnUnit(ai, gameData.unitPrototypes.First(p => p.name == "Warrior"), city.location);
		var wonder = GreatWonder;
		wonder.shieldCost = 80;
		var other = Found(ai, "Corinth");
		other.SetItemBeingProduced(gameData.Buildings.First(b => b.IsGreatWonder() && b != wonder));
		Assert.Equal(int.MinValue, ChooseProducible.WonderBid(city, wonder, gameData));
		city.SetStoredShields(ai.ShieldCost(wonder) - 1);
		Assert.True(ChooseProducible.WonderBid(city, wonder, gameData) > 0);
	}

	[Fact]
	public void LostRaceKeepsShieldsAndRespectsGovernorRestrictions() {
		ai.civilization.noWonders = true;
		ai.civilization.noSmallWonders = true;
		var wonder = GreatWonder;
		city.SetItemBeingProduced(wonder);
		city.SetStoredShields(30);
		rivalCity.SetItemBeingProduced(wonder);
		rivalCity.SetStoredShields(rival.ShieldCost(wonder));
		rivalCity.HandleCityProduction(gameData);
		Assert.NotNull(city.itemBeingProduced);
		Assert.False(city.itemBeingProduced is Building b && (b.IsGreatWonder() || b.isSmallWonder));
		Assert.Equal(30, city.shieldsStored);
	}

	[Fact]
	public void TheConquestsGovernorsComeFromTheRuleset() {
		Assert.True(fixture.ruleset.Civilizations.First(c => c.civilopediaEntry == "RACE_GREEKS").cultureOften);
		Assert.False(fixture.ruleset.Civilizations.First(c => c.civilopediaEntry == "RACE_ZULU").cultureOften);
		Assert.DoesNotContain(fixture.ruleset.Civilizations, c => c.cultureNever || c.noWonders || c.noSmallWonders);
	}

	[Fact]
	public void ACultureLovingCivValuesCultureTwiceAsMuch() {
		gameData.victoryConditions.AllowCulturalVictory = false;
		gameData.victories.RemoveAll(v => v is CulturalVictory);
		float usual = ChooseProducible.CultureScore(city, ai, Temple);
		Assert.Equal(Temple.culturePerTurn * ChooseProducible.CulturePointWeight, usual);

		ai.civilization.cultureOften = true;
		Assert.Equal(2 * usual, ChooseProducible.CultureScore(city, ai, Temple));

		ai.civilization.cultureOften = false;
		ai.civilization.cultureNever = true;
		Assert.Equal(0, ChooseProducible.CultureScore(city, ai, Temple));
	}

	[Fact]
	public void BuildingsWithoutCultureGetNothingForIt() {
		Building granary = gameData.Buildings.First(b => b.culturePerTurn == 0);
		Assert.Equal(0, ChooseProducible.CultureScore(city, ai, granary));
	}

	[Fact]
	public void LeadingTheCulturalRaceMakesCultureWorthMore() {
		city.perPlayerCulture[ai] = 100;
		rivalCity.perPlayerCulture[rival] = 500;
		float behind = ChooseProducible.CultureScore(city, ai, Temple);

		rivalCity.perPlayerCulture[rival] = 50;
		float ahead = ChooseProducible.CultureScore(city, ai, Temple);
		Assert.True(ahead > behind);

		// Halfway to the civilization goal, and the most cultured city a
		// quarter of the way to the one-city goal.
		city.perPlayerCulture[ai] = gameData.rules.OneCityCultureWin / 4;
		int civGoal = CulturalVictory.CivCultureNeeded(gameData);
		Assert.True(ChooseProducible.CultureScore(city, ai, Temple) > ahead);
		city.perPlayerCulture[ai] = civGoal / 2;
		Assert.Equal(Temple.culturePerTurn * ChooseProducible.CulturePointWeight * 1.5f * 1.5f * 1.5f,
			ChooseProducible.CultureScore(city, ai, Temple));
	}

	[Fact]
	public void WithoutTheCulturalVictoryTheRaceDoesNotMatter() {
		Start(culturalVictory: false);
		city.perPlayerCulture[ai] = CulturalVictory.CivCultureNeeded(gameData);

		Assert.Equal(Temple.culturePerTurn * ChooseProducible.CulturePointWeight, ChooseProducible.CultureScore(city, ai, Temple));
	}

	[Fact]
	public void TheGovernorMayForbidWonders() {
		Assert.False(ChooseProducible.Forbidden(ai, GreatWonder));
		Assert.False(ChooseProducible.Forbidden(ai, SmallWonder));

		ai.civilization.noWonders = true;
		Assert.True(ChooseProducible.Forbidden(ai, GreatWonder));
		Assert.False(ChooseProducible.Forbidden(ai, SmallWonder));

		ai.civilization.noSmallWonders = true;
		Assert.True(ChooseProducible.Forbidden(ai, SmallWonder));
		Assert.False(ChooseProducible.Forbidden(ai, Temple));
	}
}
