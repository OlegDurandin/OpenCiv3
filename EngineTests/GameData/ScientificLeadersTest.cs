using System;
using System.Collections.Generic;
using System.Linq;
using C7Engine;
using C7GameData;
using C7GameData.Save;
using EngineTests.Utils;
using Xunit;

namespace EngineTests.GameData;

// Civ3's scientific leaders: being the first to research a technology can
// bring one to the capital, and it can start an Age of Science or rush any
// building, great wonders included.
public class ScientificLeadersTest : IClassFixture<SaveGameFixture>, IDisposable {
	private readonly C7GameData.GameData gameData;
	private readonly Player player;
	private readonly Player other;
	private readonly City capital;
	private readonly Random originalRng = C7GameData.GameData.rng;

	private class FixedRandom(double value) : Random {
		public override double NextDouble() => value;
	}

	public ScientificLeadersTest(SaveGameFixture fixture) {
		EngineStorage.animationsEnabled = false;
		// Engine message queue is static; parallelization is disabled repo-wide (XunitSettings.cs)
		EngineStorage.messagesToUI.Clear();
		gameData = fixture.saveGame.Clone().ToGameData(fixture.behaviors);
		EngineStorage.InitializeGameDataForTests(gameData);
		player = gameData.players.First(p => !p.isHuman && !p.isBarbarians);
		other = gameData.players.First(p => p != player && !p.isBarbarians);
		capital = Found(player, "Capital");
	}

	public void Dispose() {
		C7GameData.GameData.rng = originalRng;
		EngineStorage.messagesToUI.Clear();
	}

	private City Found(Player owner, string name) {
		Tile site = gameData.map.tiles
			.Where(t => t.IsLand() && t.unitsOnTile.Count == 0 && t.cityAtTile == null)
			.First(t => gameData.cities.All(c => c.location.DistanceTo(t) >= 3));
		return CityInteractions.BuildCity(site, owner, name);
	}

	private UnitPrototype LeaderType => gameData.unitPrototypes.Find(u => u.name == "Leader");

	private MapUnit Scientist(City city) {
		MapUnit leader = gameData.SpawnUnit(player, LeaderType, city.location);
		leader.isScientificLeader = true;
		return leader;
	}

	// A technology nobody knows yet that the player can research now.
	private Tech NewTech() {
		return player.GetAvailableTechsToResearch(gameData.techs)
			.First(t => gameData.players.All(p => !p.knownTechs.Contains(t.id)));
	}

	private void Research(Tech tech) {
		// Research finishes once the maximum research time has passed.
		player.SetCurrentlyResearchedTech(tech.id);
		player.scienceRate = 10;
		player.luxuryRate = 0;
		player.taxRate = 0;
		player.turnsResearched = gameData.rules.MaximumResearchTime;
		player.DoPerTurnScienceUpdates(gameData);
		Assert.Contains(tech.id, player.knownTechs);
	}

	[Fact]
	public void ExcessResearchWaitsForTheMinimumAndDoesNotCarryToTheNextAdvance() {
		var tech = NewTech();
		player.isHuman = true;
		player.SetCurrentlyResearchedTech(tech.id);
		player.beakers = gameData.TechCostFor(tech, player) + 100;
		player.turnsResearched = gameData.rules.MinimumResearchTime - 2;
		player.DoPerTurnScienceUpdates(gameData, 1);
		Assert.False(player.HasTech(tech.id));
		Assert.Equal(1, player.EstimateTurnsToResearch(gameData, tech, 1));
		player.DoPerTurnScienceUpdates(gameData, 1);
		Assert.True(player.HasTech(tech.id));
		Assert.Equal(0, player.beakers);
		Assert.Equal(0, player.turnsResearched);
	}

	[Fact]
	public void ScientificLeadersAreImported() {
		Assert.True(gameData.rules.AllowScientificLeaders);
		Assert.Equal(1.25f, gameData.rules.ScienceAgeMultiplier);
		Assert.Equal("Leonardo da Vinci", gameData.civilizations.Find(c => c.name == "Rome").scientificLeaderNames[0]);
	}

	[Fact]
	public void BeingTheFirstToResearchATechCanBringAScientistToTheCapital() {
		Assert.True(capital.IsCapital());
		C7GameData.GameData.rng = new FixedRandom(0);

		Research(NewTech());

		MapUnit scientist = player.units.Single(u => u.IsScientificLeader());
		Assert.Equal(capital.location, scientist.location);
		Assert.Equal(player.civilization.scientificLeaderNames.FirstOrDefault() ?? "Scientific Leader", scientist.name);
		Assert.Equal("SciLeader", scientist.GetArtName());
		Assert.Equal(1, player.scientificLeadersCreated);
	}

	[Fact]
	public void ResearchingATechAnotherCivKnowsBringsNoScientist() {
		Tech tech = NewTech();
		other.knownTechs.Add(tech.id);
		C7GameData.GameData.rng = new FixedRandom(0);

		Research(tech);

		Assert.DoesNotContain(player.units, u => u.IsScientificLeader());
	}

	[Fact]
	public void MilitaryAndScientificLeadersAreCountedApart() {
		gameData.SpawnUnit(player, LeaderType, capital.location);
		C7GameData.GameData.rng = new FixedRandom(0);

		Research(NewTech());
		Assert.Single(player.units, u => u.IsScientificLeader());

		// A second scientist has to wait until the first is used.
		Research(NewTech());
		Assert.Single(player.units, u => u.IsScientificLeader());
		Assert.Single(player.units, u => u.IsMilitaryLeader());
	}

	[Fact]
	public void AScientistStartsAnAgeOfScienceFromAnyCity() {
		City city = Found(player, "Second");
		MapUnit scientist = Scientist(city);
		Assert.Contains(UnitAction.ScienceAge, scientist.GetAvailableActions());
		Assert.DoesNotContain(UnitAction.BuildArmy, scientist.GetAvailableActions());

		player.scienceRate = 10;
		player.luxuryRate = 0;
		player.taxRate = 0;
		int beakers = capital.CurrentCommerceYieldRaw().beakers;
		Assert.True(beakers > 0);

		Assert.True(scientist.StartScienceAge());

		Assert.True(player.IsInScienceAge);
		Assert.Equal(gameData.turn + gameData.rules.GoldenAgeDuration, player.scienceAgeEnds);
		Assert.DoesNotContain(scientist, player.units);
		Assert.Equal((int)Math.Floor(beakers * 1.25), capital.CurrentCommerceYieldRaw().beakers);
	}

	[Fact]
	public void AnotherAgeOfScienceRestartsTheFirst() {
		Scientist(capital).StartScienceAge();
		gameData.turn += 5;

		Scientist(capital).StartScienceAge();

		Assert.Equal(gameData.turn + gameData.rules.GoldenAgeDuration, player.scienceAgeEnds);
	}

	[Fact]
	public void OnlyAScientistRushesAGreatWonder() {
		capital.SetItemBeingProduced(gameData.Buildings.Find(b => b.IsGreatWonder()));
		MapUnit general = gameData.SpawnUnit(player, LeaderType, capital.location);
		Assert.False(general.CanHurryBuilding());

		MapUnit scientist = Scientist(capital);
		Assert.True(scientist.HurryBuilding());
		Assert.Equal(player.ShieldCost(capital.itemBeingProduced), capital.shieldsStored);
	}

	[Fact]
	public void ScientistsAndAgesOfScienceAreSaved() {
		MapUnit scientist = Scientist(capital);
		player.scienceAgeEnds = 30;
		player.scientificLeadersCreated = 2;

		Assert.True(new SaveUnit(scientist).isScientificLeader);
		Player loaded = new SavePlayer(player).ToPlayer(
			gameData.map,
			gameData.players.Select(p => p.civilization).ToList(),
			gameData.governments,
			gameData.techs,
			gameData.rules,
			new HashSet<Alliance>());
		Assert.Equal(30, loaded.scienceAgeEnds);
		Assert.Equal(2, loaded.scientificLeadersCreated);
	}
}
