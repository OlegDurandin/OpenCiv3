using System;
using System.Linq;
using C7Engine;
using C7GameData;
using C7GameData.Save;
using EngineTests.Utils;
using Xunit;
using static C7GameData.BuildingSales;

namespace EngineTests.GameData;

// Selling buildings, and the editor options read along with it.
public class BuildingSalesTest : IClassFixture<SaveGameFixture>, IDisposable {
	private readonly SaveGameFixture fixture;
	private readonly C7GameData.GameData game;
	private readonly Player us, them;
	private readonly City city;

	public BuildingSalesTest(SaveGameFixture fixture) {
		this.fixture = fixture;
		EngineStorage.animationsEnabled = false;
		EngineStorage.messagesToUI.Clear();
		game = fixture.saveGame.Clone().ToGameData(fixture.behaviors);
		EngineStorage.InitializeGameDataForTests(game);
		us = game.players.First(p => p.isHuman);
		them = game.players.First(p => !p.isHuman && !p.isBarbarians);
		city = CityInteractions.BuildCity(us.units[0].location, us, "Ours");
		city.SetItemBeingProduced(game.unitPrototypes.Find(u => u.name == "Warrior"));
	}

	public void Dispose() => EngineStorage.messagesToUI.Clear();

	private Building Add(string name) {
		Building building = game.Buildings.Find(b => b.name == name);
		city.AddBuilding(building);
		return building;
	}

	[Fact]
	public void ABuildingBringsAQuarterOfItsShieldsInGoldOnceATurn() {
		Building barracks = Add("Barracks"), temple = Add("Temple");
		us.gold = 5;
		city.SetStoredShields(3);

		us.civilization.traits.Clear();
		Assert.Equal(barracks.shieldCost / 4, Price(us, barracks));
		Assert.True(Sell(game, us, city, barracks));
		Assert.Equal(5 + barracks.shieldCost / 4, us.gold);
		Assert.Equal(3, city.shieldsStored);
		Assert.DoesNotContain(city.constructed_buildings, b => b.building == barracks);

		Assert.Equal(Refusal.AlreadySold, WhyNot(game, us, city, temple));
		Assert.False(Sell(game, us, city, temple));
		var loaded = SaveGame.FromGameData(game).Clone().ToGameData(fixture.behaviors);
		Assert.Equal(game.turn, loaded.cities.Single(c => c.id == city.id).lastSaleTurn);
		game.turn++;
		Assert.True(Sell(game, us, city, temple));
	}

	[Fact]
	public void RecyclingReturnsShieldsWhereTheProjectTakesThem() {
		Building barracks = Add("Barracks");
		us.civilization.traits.Clear();
		Tech recycling = game.techs.Single(t => t.EnablesRecycling);
		Assert.Equal("Recycling", recycling.Name);
		us.knownTechs.Add(recycling.id);

		city.SetItemBeingProduced(game.Buildings.Find(b => b.name == "The Pyramids"));
		Assert.Equal(0, RecycledShields(game, city, barracks));
		city.SetItemBeingProduced(game.unitPrototypes.Find(u => u.name == "Spearman"));
		city.SetStoredShields(1);
		Assert.True(Sell(game, us, city, barracks));
		Assert.Equal(1 + barracks.shieldCost / 4, city.shieldsStored);
	}

	[Fact]
	public void ThePriceFollowsTheCostToTheOwnerAndTheWealthRate() {
		Building barracks = Add("Barracks");
		us.civilization.traits.Clear();
		int full = Price(us, barracks);
		game.rules.ShieldCostPerGold *= 2;
		Assert.Equal(barracks.shieldCost / (2 * 4), Price(us, barracks));
		game.rules.ShieldCostPerGold /= 2;
		us.civilization.traits.Add(Civilization.Trait.Militaristic);
		Assert.Equal(full / 2, Price(us, barracks));
	}

	[Fact]
	public void RecycledShieldsNeverExceedTheProject() {
		Building barracks = Add("Barracks");
		us.civilization.traits.Clear();
		us.knownTechs.Add(game.techs.Single(t => t.EnablesRecycling).id);
		int cost = us.ShieldCost(city.itemBeingProduced);
		city.SetStoredShields(cost - 1);
		Assert.True(Sell(game, us, city, barracks));
		Assert.Equal(cost, city.shieldsStored);
		foreach (string project in new[] { "Palace", "Heroic Epic", "The Pyramids" }) {
			city.SetItemBeingProduced(game.Buildings.Find(b => b.name == project));
			Assert.False(city.TakesDisbandShields());
		}
	}

	[Fact]
	public void ANewPowerPlantSellsTheOldOne() {
		Building coal = Add("Coal Plant");
		Building solar = game.Buildings.Find(b => b.name == "Solar Plant");
		us.civilization.traits.Clear();
		us.gold = 0;
		city.SetItemBeingProduced(solar);
		city.SetStoredShields(us.ShieldCost(solar));
		city.HandleCityProduction(game);
		Assert.Equal(Price(us, coal), us.gold);
		Assert.Same(solar, city.constructed_buildings.Single(b => b.building.replacesOtherBuildings).building);
	}

	[Fact]
	public void SomeBuildingsStay() {
		Building palace = city.constructed_buildings.Single().building;
		foreach (Building b in new[] { palace, Add("Aqueduct"), Add("Hospital"), Add("The Pyramids"), Add("Heroic Epic") })
			Assert.Equal(Refusal.NotForSale, WhyNot(game, us, city, b));

		Building library = Add("Library"), university = Add("University");
		Assert.Equal(Refusal.Needed, WhyNot(game, us, city, library));
		Assert.Equal(Refusal.None, WhyNot(game, us, city, university));
		city.RemoveBuilding(city.constructed_buildings.Last());
		Assert.Equal(Refusal.None, WhyNot(game, us, city, library));
		city.SetItemBeingProduced(university);
		Assert.Equal(Refusal.Needed, WhyNot(game, us, city, library));

		// A wonder's granary is nobody's to sell, nor is another nation's building.
		Assert.Equal(Refusal.NotOurs, WhyNot(game, us, city, game.Buildings.Find(b => b.name == "Granary")));
		Assert.Equal(Refusal.NotOurs, WhyNot(game, them, city, library));
	}

	[Fact]
	public void SomeTerrainTakesNoFortress() {
		Assert.False(game.terrainTypes.Single(t => t.Key == "marsh").allowForts);
		Assert.True(game.terrainTypes.Single(t => t.Key == "hills").allowForts);
		var fortress = game.Terraforms.Single(t => t.Improvement?.key == Tile.TileOverlays.FORTRESS);
		Tile tile = game.map.tiles.First(t => t.IsLand() && !t.HasCity() && fortress.BuildsFortification()
			&& t.overlayTerrainType.allowForts);
		us.knownTechs.Add(fortress.RequiredTech);
		Assert.True(fortress.MeetsRequirements(us, tile));
		tile.overlayTerrainType.allowForts = false;
		Assert.False(fortress.MeetsRequirements(us, tile));
	}

	[Theory]
	[InlineData(false, 0)]
	[InlineData(true, 40)]
	public void AConquerorKeepsTheCultureOnlyWithTheOption(bool retain, int kept) {
		game.rules.RetainCultureOnCapture = retain;
		city.perPlayerCulture[us] = 40;
		CityInteractions.CaptureCity(them, city);
		Assert.Same(them, city.owner);
		Assert.Equal(kept, city.perPlayerCulture[them]);
	}

	[Fact]
	public void PeopleAddressTheirRulerByGovernmentAndGender() {
		us.government = game.governments.Find(g => g.name == "Monarchy");
		us.civilization.leaderGender = Gender.Female;
		Assert.Equal("Madam", RulerTitle.For(us, new Fixed(0)));
		Assert.Equal("Your Majesty", RulerTitle.For(us, new Fixed(1)));
		us.civilization.leaderGender = Gender.Male;
		Assert.Equal("Sire", RulerTitle.For(us, new Fixed(0)));
		us.government.rulerTitles.Clear();
		Assert.Null(RulerTitle.For(us, new Fixed(0)));
	}

	private class Fixed(int value) : Random {
		public override int Next(int maxValue) => value;
	}

	[Fact]
	public void ScientificWondersMakeTheirCityLiterate() {
		double Literacy() => Demographics.For(game, us).Single(e => e.Measure == Demographics.Measure.Literacy).Value;
		Add("Copernicus' Observatory");
		Assert.Equal(0, Literacy());
		Add("Apollo Program");
		Assert.Equal(50, Literacy());
		us.knownTechs.Add(game.techs.Single(t => t.Name == "Literature").id);
		Assert.Equal(53, Literacy());
		Add("Newton's University");
		Assert.Equal(100, Literacy());
	}

	[Fact]
	public void OlderSavesReceiveTheTitlesAndTheNewTerrainRule() {
		SaveGame old = fixture.saveGame.Clone();
		old.RulesetRevision = 20;
		old.ScenarioSearchPath = null;
		foreach (var t in old.TerrainTypes) t.allowForts = true;
		foreach (var t in old.Techs) t.flags.Remove(SaveTech.Flag.EnablesRecycling);
		foreach (var g in old.Governments) g.rulerTitles.Clear();
		foreach (var c in old.Civilizations) c.leaderTitle = null;
		SaveGame upgraded = SaveUpgrade.FromRuleset(old, fixture.ruleset);
		Assert.False(upgraded.TerrainTypes.Single(t => t.Key == "marsh").allowForts);
		Assert.Single(upgraded.Techs, t => t.flags.Contains(SaveTech.Flag.EnablesRecycling));
		Assert.All(upgraded.Governments, g => Assert.NotEmpty(g.rulerTitles));
		Assert.Equal("Empress", upgraded.Civilizations.Single(c => c.leader == "Catherine").leaderTitle);
	}
}
