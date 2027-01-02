using System;
using System.Linq;
using System.Threading.Tasks;
using C7Engine;
using C7GameData;
using C7GameData.Save;
using EngineTests.Utils;
using Xunit;

namespace EngineTests.GameData;

// Civ3's resistance and assimilation: citizens of a taken city may resist,
// resisters don't work, troops quell them, and foreigners slowly take on
// their city's nationality.
public class ResistanceTest : IClassFixture<SaveGameFixture>, IDisposable {
	private readonly SaveGameFixture fixture;
	private readonly C7GameData.GameData gameData;
	private readonly Player us;
	private readonly Player them;
	private readonly City ourCapital;
	private readonly City theirCapital;
	private readonly City target;
	private readonly Random originalRng = C7GameData.GameData.rng;

	private class FixedRandom(double value) : Random {
		public override double NextDouble() => value;
		protected override double Sample() => value;
	}

	public ResistanceTest(SaveGameFixture fixture) {
		this.fixture = fixture;
		EngineStorage.animationsEnabled = false;
		// Engine message queue is static; parallelization is disabled repo-wide (XunitSettings.cs)
		EngineStorage.messagesToUI.Clear();
		gameData = fixture.saveGame.Clone().ToGameData(fixture.behaviors);
		EngineStorage.InitializeGameDataForTests(gameData);
		us = gameData.players.First(p => !p.isHuman && !p.isBarbarians);
		them = gameData.players.First(p => p != us && !p.isHuman && !p.isBarbarians);
		us.DeclareWarOn(them, 0);
		gameData.rules.AllowCulturalConversions = false;

		ourCapital = Found(us, _ => true);
		theirCapital = Found(them, t => t.DistanceTo(ourCapital.location) >= 12);
		target = Found(them, t => t.DistanceTo(theirCapital.location) >= 4);
	}

	public void Dispose() {
		C7GameData.GameData.rng = originalRng;
		EngineStorage.messagesToUI.Clear();
	}

	private City Found(Player owner, Func<Tile, bool> where) {
		Tile site = gameData.map.tiles
			.Where(t => t.IsLand() && t.IsAllowCities() && t.unitsOnTile.Count == 0 && t.cityAtTile == null)
			.Where(t => gameData.cities.All(c => c.location.DistanceTo(t) >= 4))
			.First(where);
		return CityInteractions.BuildCity(site, owner, $"City {gameData.cities.Count}");
	}

	private void Grow(City city, Player nationality, int count) {
		for (int i = 0; i < count; ++i) {
			CityResident resident = new() {
				nationality = nationality.civilization,
				city = city,
				citizenType = gameData.citizenTypes.Find(x => x.IsDefaultCitizen),
			};
			city.AddCitizen(resident);
			C7Engine.AI.CityTileAssignmentAI.AssignNewCitizenToTile(gameData, resident);
		}
	}

	private void MakeResisters(City city, int count) {
		foreach (CityResident r in city.residents.Where(r => !r.isResisting).Take(count).ToList()) {
			Resistance.StartResisting(r);
		}
	}

	private MapUnit Spawn(Player owner, string unitName, Tile tile) {
		MapUnit unit = gameData.SpawnUnit(owner, gameData.unitPrototypes.Find(u => u.name == unitName), tile);
		unit.OnBeginTurn();
		return unit;
	}

	private void Roll(double value) => C7GameData.GameData.rng = new FixedRandom(value);

	private Government Government(string name) => gameData.governments.Find(g => g.name == name);

	private double CityDefense() => target.GetDefenseBonuses().Sum(b => b.amount);

	[Theory]
	[InlineData(3)]
	[InlineData(9)]
	[InlineData(15)]
	public void OneResisterCancelsTheSizeAndBuildingDefense(int size) {
		Grow(target, them, size - target.residents.Count);
		target.AddBuilding(gameData.Buildings.Find(b => b.name == "Walls"));
		target.AddBuilding(gameData.Buildings.Find(b => b.name == "Civil Defense"));
		MapUnit guard = Spawn(them, "Spearman", target.location);
		MapUnit attacker = Spawn(us, "Swordsman", target.location.neighbors.Values.First(t => t.IsLand()));
		double Guard() => guard.StrengthVersus(attacker, CombatRole.Defense, null);
		double BuildingHit() => attacker.StaticBombardChance(target.location, 16);
		attacker.unitType.bombard = 12;

		double calm = CityDefense(), calmGuard = Guard(), calmHit = BuildingHit();
		Assert.True(calm >= 0.5);

		MakeResisters(target, 1);
		Assert.Equal(0, CityDefense(), 6);
		Assert.True(Guard() < calmGuard);
		Assert.True(BuildingHit() > calmHit);

		// Order is restored as soon as the last resister gives up.
		foreach (CityResident r in target.residents) r.isResisting = false;
		Assert.Equal(calm, CityDefense(), 6);
		Assert.Equal(calmGuard, Guard(), 6);
	}

	[Fact]
	public void ACoastalFortressDoesNotHelpTheGarrison() {
		MapUnit guard = Spawn(them, "Spearman", target.location);
		MapUnit ship = new() { unitType = gameData.unitPrototypes.Find(u => u.name == "Frigate"), owner = us, location = target.location };
		double Guard() => guard.StrengthVersus(ship, CombatRole.Defense, null);
		double before = Guard();
		target.AddBuilding(gameData.Buildings.Find(b => b.name == "Coastal Fortress"));
		Assert.Equal(before, Guard(), 6);
	}

	[Fact]
	public void TheOpinionFollowsTheCultureRatio() {
		Rules rules = gameData.rules;
		Assert.Equal("In Awe Of", Resistance.Opinion(rules, 100, 300).name);
		Assert.Equal("Admirers Of", Resistance.Opinion(rules, 100, 200).name);
		Assert.Equal("Impressed With", Resistance.Opinion(rules, 100, 100).name);
		Assert.Equal("Unimpressed By", Resistance.Opinion(rules, 100, 75).name);
		Assert.Equal("Dismissive Of", Resistance.Opinion(rules, 100, 50).name);
		Assert.Equal("Disdainful Of", Resistance.Opinion(rules, 100, 34).name);
		Assert.Equal("Disdainful Of", Resistance.Opinion(rules, 100, 0).name);
		Assert.Equal("Disdainful Of", Resistance.Opinion(rules, 0, 0).name);
		Assert.Equal("In Awe Of", Resistance.Opinion(rules, 0, 10).name);
	}

	[Fact]
	public void TheRulesetHasCiv3sGovernmentValues() {
		Assert.Equal(4, Government("Democracy").assimilationChance);
		Assert.Equal(1, Government("Despotism").assimilationChance);
		Assert.Equal(-5, Government("Democracy").resistanceModifiers["Anarchy"]);
		Assert.Equal(5, Government("Democracy").resistanceModifiers["Communism"]);
		Assert.Equal(5, Government("Republic").resistanceModifiers["Monarchy"]);
	}

	[Fact]
	public void TheGovernmentsChangeTheChance() {
		ourCapital.perPlayerCulture[us] = 100;
		theirCapital.perPlayerCulture[them] = 100;
		target.perPlayerCulture[them] = 0;
		us.government = Government("Despotism");
		them.government = Government("Despotism");
		Assert.Equal(60, Resistance.InitialChance(us, them));
		Assert.Equal(50, Resistance.ContinuedChance(us, them));

		us.government = Government("Democracy");
		them.government = Government("Anarchy");
		Assert.Equal(55, Resistance.InitialChance(us, them));
		Assert.Equal(45, Resistance.ContinuedChance(us, them));
	}

	[Fact]
	public void CitizensOfTheLoserResistWhenTheCityIsTaken() {
		Grow(target, them, 3);
		Grow(target, us, 1);
		Roll(0);
		CityInteractions.CaptureCity(us, target);

		Assert.Equal(us, target.owner);
		Assert.All(target.residents.Where(r => r.nationality == them.civilization), r => Assert.True(r.isResisting));
		Assert.All(target.residents.Where(r => r.nationality == us.civilization), r => Assert.False(r.isResisting));
		Assert.Equal(4, target.ResisterCount());
		Assert.All(target.residents.Where(r => r.isResisting), r => Assert.Equal(Tile.NONE, r.tileWorked));
	}

	[Fact]
	public async Task FirstInterturnAfterConquestIsSafeEvenAfterReload() {
		gameData.rules.AllowCulturalConversions = true;
		gameData.turn = 17;
		Grow(target, them, 2);
		target.perPlayerCulture[them] = 100;
		theirCapital.perPlayerCulture[them] = 200;
		Roll(.999);
		CityInteractions.CaptureCity(us, target);
		var guard = Spawn(us, "Warrior", target.location);
		var loaded = SaveGame.FromGameData(gameData).Clone().ToGameData(fixture.behaviors);
		EngineStorage.InitializeGameDataForTests(loaded);
		var town = loaded.cities.Single(c => c.id == target.id);
		var oldOwner = loaded.players.Single(p => p.id == them.id);
		Assert.Equal(17, town.lastConquestTurn);
		Roll(0);
		loaded.turn++;
		Assert.Equal(0, CultureFlip.Chance(town, oldOwner));
		await CultureFlip.CheckCity(town, loaded);
		Assert.Equal(us.id, town.owner.id);
		Assert.Contains(loaded.mapUnits, u => u.id == guard.id);
		loaded.turn++;
		Assert.True(CultureFlip.Chance(town, oldOwner) > 0);
		await CultureFlip.CheckCity(town, loaded);
		Assert.Same(oldOwner, town.owner);
		Assert.DoesNotContain(loaded.mapUnits, u => u.id == guard.id);
	}

	[Theory]
	[InlineData(true)]
	[InlineData(false)]
	public void NewRulerDoesNotInheritCelebrationOrRiot(bool riot) {
		target.isInCivilDisorder = riot;
		target.turnsInCivilDisorder = riot ? 3 : 0;
		target.celebratingWeLoveTheKingDay = !riot;
		Roll(.999);
		CityInteractions.CaptureCity(us, target);
		Assert.False(target.isInCivilDisorder);
		Assert.Equal(0, target.turnsInCivilDisorder);
		Assert.False(target.celebratingWeLoveTheKingDay);
		Assert.Equal(1, target.rankIndex);
		Assert.Equal(target.corruption, target.waste);
		Assert.True(target.CurrentProductionYield().useful > 0);
	}

	[Theory]
	[InlineData(true)]
	[InlineData(false)]
	public void OnlyAvailableSpecialistsSurviveTransfer(bool trained) {
		var citizen = target.residents.Single();
		var police = gameData.citizenTypes.First(t => t.Corruption > 0);
		Assert.NotNull(police.PrerequisiteTech);
		if (trained) us.knownTechs.Add(police.PrerequisiteTech);
		else us.knownTechs.Remove(police.PrerequisiteTech);
		citizen.tileWorked.personWorkingTile = null;
		citizen.tileWorked = Tile.NONE;
		citizen.citizenType = police;
		CityInteractions.TradeCity(target, us);
		Assert.Equal(trained ? 1 : 0, target.PoliceReduction());
		Assert.Same(them.civilization, citizen.nationality);
		if (trained) Assert.Same(police, citizen.citizenType);
		else Assert.Same(citizen, citizen.tileWorked.personWorkingTile);
	}

	[Fact]
	public void PeacefulThirdPartyStillNeedsAGarrisonAfterTransfer() {
		var neutral = gameData.players.First(p => p != us && p != them && !p.isHuman && !p.isBarbarians);
		Grow(target, neutral, 1);
		MakeResisters(target, 2);
		target.perPlayerCulture[us] = 1; // Otherwise a citizen would leave.
		CityInteractions.FlipCity(target, us);
		Assert.Null(target.lastConquestTurn);
		Assert.True(target.residents.Single(r => r.nationality == them.civilization).isResisting);
		var worker = target.residents.Single(r => r.nationality == neutral.civilization);
		Assert.True(worker.isResisting);
		Spawn(us, "Warrior", target.location);
		Roll(0); // The enemy citizen would keep resisting, the neutral one stops.
		target.residents.Sort((a, b) => (b == worker).CompareTo(a == worker));
		Resistance.QuellResisters(target, gameData);
		Assert.False(worker.isResisting);
		Assert.Same(worker, worker.tileWorked.personWorkingTile);
	}

	[Fact]
	public void AssimilationEndsHomelandUnrestAndRemovesForeignPopulationPressure() {
		gameData.rules.AllowCulturalConversions = true;
		them.government = Government("Democracy");
		Grow(target, us, 1);
		var foreign = target.residents.Last();
		var field = foreign.tileWorked;
		target.turnsSafeFromFlips = 0;
		double risk = CultureFlip.Chance(target, us);
		Assert.Equal(1, Resistance.HomeCountryUnhappiness(target, gameData));
		Roll(0);
		Resistance.Assimilate(target);
		Assert.Same(them.civilization, foreign.nationality);
		Assert.Same(field, foreign.tileWorked);
		Assert.Equal(0, Resistance.HomeCountryUnhappiness(target, gameData));
		Assert.True(CultureFlip.Chance(target, us) < risk);
	}

	[Fact]
	public void NoOneResistsWhenTheRollFails() {
		Grow(target, them, 3);
		Roll(0.999);
		CityInteractions.CaptureCity(us, target);
		Assert.Equal(0, target.ResisterCount());
	}

	[Fact]
	public void CitizensOfACivilizationAtPeaceDontResist() {
		Player stranger = gameData.players.First(p => p != us && p != them && !p.isHuman && !p.isBarbarians);
		Grow(target, stranger, 2);
		Roll(0);
		CityInteractions.CaptureCity(us, target);
		Assert.All(target.residents.Where(r => r.nationality == stranger.civilization), r => Assert.False(r.isResisting));
	}

	[Fact]
	public void ForeignLaborersObjectToWarWithTheirHomeUntilPeace() {
		them.PersonalDifficulty(gameData).NumberOfCitizensBornContent = 6;
		them.luxuryRate = 0;
		Grow(target, us, 2);
		Assert.Equal(2, Resistance.HomeCountryUnhappiness(target, gameData));
		Assert.Equal(City.Mood.Unhappy, target.RecalculateCitizenMoods(gameData));
		Assert.Equal(2, target.residents.Count(r => r.mood == CityResident.Mood.Unhappy));

		PlayerRelationship.SignPeaceAfterWar(us, them, gameData);
		Assert.Equal(0, Resistance.HomeCountryUnhappiness(target, gameData));
		Assert.Equal(City.Mood.Happy, target.RecalculateCitizenMoods(gameData));
		Assert.All(target.residents, r => Assert.Equal(CityResident.Mood.Content, r.mood));
	}

	[Fact]
	public void OnlyLaborersWithALivingEnemyHomelandCount() {
		var neutral = gameData.players.First(p => p != us && p != them && !p.isHuman && !p.isBarbarians);
		Grow(target, neutral, 1);
		Grow(target, us, 3);
		var foreigners = target.residents.Where(r => r.nationality == us.civilization).ToList();
		foreigners[0].isResisting = true;
		foreigners[1].citizenType = gameData.citizenTypes.First(c => !c.IsDefaultCitizen);
		Assert.Equal(1, Resistance.HomeCountryUnhappiness(target, gameData));
		foreigners[2].nationality = them.civilization;
		Assert.Equal(0, Resistance.HomeCountryUnhappiness(target, gameData));
		foreigners[2].nationality = us.civilization;
		us.defeated = true;
		Assert.Equal(0, Resistance.HomeCountryUnhappiness(target, gameData));
	}

	[Fact]
	public void ResistersNeitherEatNorCountForMoods() {
		Grow(target, them, 3);
		MakeResisters(target, 2);

		Assert.Equal(2, target.ResisterCount());
		Assert.Equal(2 * (target.residents.Count - 2), target.FoodConsumedPerTurn());
		target.RecalculateCitizenMoods(gameData);
		Assert.False(target.isInCivilDisorder);
		Assert.Equal(target.residents.Count - 2, target.residents.Count(r => r.IsLaborer));
		Assert.False(target.QualifiesForWeLoveTheKingDay());
		Assert.Equal("The city has resisters and cannot hurry production.", target.GetHurryProductionDetails().errorMessage);
	}

	[Fact]
	public void ResistersAreTheFirstToStarve() {
		Grow(target, them, 3);
		MakeResisters(target, 1);
		target.foodStored = -100;
		int size = target.residents.Count;

		target.HandleCityGrowth(gameData);

		Assert.Equal(size - 1, target.residents.Count);
		Assert.Equal(0, target.ResisterCount());
	}

	[Theory]
	[InlineData(0, 3)]
	[InlineData(1, 2)]
	[InlineData(2, 1)]
	public void ScenarioControlsHowManyResistersOneGuardCanQuell(int rate, int remaining) {
		CityInteractions.CaptureCity(us, target);
		Grow(target, them, 2);
		MakeResisters(target, 3);
		Spawn(us, "Spearman", target.location);
		us.corruptionDifficultyIndex = -1;
		gameData.gameDifficulty.MilitaryLaw = rate;
		Roll(0.999);
		Resistance.QuellResisters(target, gameData);
		Assert.Equal(remaining, target.ResisterCount());
	}

	[Fact]
	public void TroopsInPortMustDisembarkBeforeServingAsAGarrison() {
		CityInteractions.CaptureCity(us, target);
		MakeResisters(target, 1);
		var ship = Spawn(us, "Galley", target.location);
		var guard = Spawn(us, "Spearman", target.location);
		guard.loadedOnUnitId = ship.id;
		Roll(0.999);
		Resistance.QuellResisters(target, gameData);
		Assert.Equal(1, target.ResisterCount());
		Assert.Equal(0, CultureFlip.Garrison(target));
		Assert.Equal(0, target.MilitaryPoliceCount());
		guard.loadedOnUnitId = null;
		Resistance.QuellResisters(target, gameData);
		Assert.Equal(0, target.ResisterCount());
		Assert.Equal(1, CultureFlip.Garrison(target));
	}

	[Fact]
	public void EachUnitQuellsAtMostOneResister() {
		CityInteractions.CaptureCity(us, target);
		Grow(target, them, 3);
		MakeResisters(target, 4);
		Spawn(us, "Spearman", target.location);
		Spawn(us, "Spearman", target.location);
		Spawn(us, "Worker", target.location);

		Roll(0.999);
		Resistance.QuellResisters(target, gameData);

		Assert.Equal(2, target.ResisterCount());
		Assert.All(target.residents.Where(r => !r.isResisting), r => Assert.True(r.IsLaborer));
	}

	[Fact]
	public void ResistersMayKeepResisting() {
		CityInteractions.CaptureCity(us, target);
		Grow(target, them, 1);
		MakeResisters(target, 2);
		Spawn(us, "Spearman", target.location);

		Roll(0);
		Resistance.QuellResisters(target, gameData);
		Assert.Equal(2, target.ResisterCount());
	}

	// A unit that fails doesn't get to try the next resister, and the next
	// unit takes on the same one.
	[Theory]
	[InlineData(1, 3)]
	[InlineData(2, 2)]
	[InlineData(3, 1)]
	public void EveryUnitMakesOneAttempt(int units, int remaining) {
		CityInteractions.CaptureCity(us, target);
		Grow(target, them, 2);
		MakeResisters(target, 3);
		for (int i = 0; i < units; i++) Spawn(us, "Spearman", target.location);
		var first = target.residents.First(r => r.isResisting);

		C7GameData.GameData.rng = new FailsOnce();
		Resistance.QuellResisters(target, gameData);

		Assert.Equal(remaining, target.ResisterCount());
		Assert.Equal(units == 1, first.isResisting);
	}

	private class FailsOnce : System.Random {
		private bool failed;
		public override double NextDouble() {
			if (failed) return 0.999;
			failed = true;
			return 0;
		}
	}

	[Fact]
	public void WithoutTroopsResistanceGoesOn() {
		CityInteractions.CaptureCity(us, target);
		Grow(target, them, 1);
		MakeResisters(target, 2);

		Roll(0.999);
		Resistance.QuellResisters(target, gameData);
		Assert.Equal(2, target.ResisterCount());
	}

	[Fact]
	public void WithoutWarTroopsAlwaysQuell() {
		Player stranger = gameData.players.First(p => p != us && p != them && !p.isHuman && !p.isBarbarians);
		Grow(ourCapital, stranger, 2);
		MakeResisters(ourCapital, 2);
		Spawn(us, "Spearman", ourCapital.location);
		Spawn(us, "Spearman", ourCapital.location);

		Roll(0);
		Resistance.QuellResisters(ourCapital, gameData);
		Assert.Equal(0, ourCapital.ResisterCount());
	}

	[Fact]
	public void ForeignersAssimilateWithTheGovernmentsChance() {
		us.government = Government("Democracy");
		Grow(ourCapital, them, 2);
		Roll(0.039);
		Resistance.Assimilate(ourCapital);
		Assert.All(ourCapital.residents, r => Assert.Equal(us.civilization, r.nationality));
	}

	[Fact]
	public void ForeignersStayForeignWhenTheRollFails() {
		us.government = Government("Democracy");
		Grow(ourCapital, them, 2);
		Roll(0.041);
		Resistance.Assimilate(ourCapital);
		Assert.Equal(2, ourCapital.residents.Count(r => r.nationality == them.civilization));
	}

	[Fact]
	public void ResistersDontAssimilate() {
		us.government = Government("Democracy");
		Grow(ourCapital, them, 1);
		Resistance.StartResisting(ourCapital.residents.First(r => r.nationality == them.civilization));
		Roll(0);
		Resistance.Assimilate(ourCapital);
		Assert.Contains(ourCapital.residents, r => r.isResisting && r.nationality == them.civilization);
	}

	[Fact]
	public void ReassigningCitizensKeepsWhoTheyAre() {
		Grow(ourCapital, them, 2);
		MakeResisters(ourCapital, 1);
		int foreigners = ourCapital.residents.Count(r => r.nationality == them.civilization);

		ourCapital.ReassignCitizens(gameData, manageMoods: true);

		Assert.Equal(foreigners, ourCapital.residents.Count(r => r.nationality == them.civilization));
		Assert.Equal(1, ourCapital.ResisterCount());
		Assert.All(ourCapital.residents.Where(r => r.isResisting), r => Assert.Equal(Tile.NONE, r.tileWorked));
	}

	[Fact]
	public void EndingResistanceNotifiesOnceAndRestoresWork() {
		them.isHuman = true;
		Grow(target, us, 2);
		foreach (var worker in target.residents.Where(r => r.nationality == us.civilization))
			Resistance.StartResisting(worker);
		Spawn(them, "Spearman", target.location);
		EngineStorage.messagesToUI.Clear();
		Roll(.999);
		Resistance.QuellResisters(target, gameData);
		Assert.Equal(1, target.ResisterCount());
		Assert.Empty(EngineStorage.messagesToUI.OfType<MsgShowTemporaryPopup>());
		Resistance.QuellResisters(target, gameData);
		Resistance.QuellResisters(target, gameData);
		Assert.Equal(0, target.ResisterCount());
		var notice = Assert.Single(EngineStorage.messagesToUI.OfType<MsgShowTemporaryPopup>());
		Assert.Equal(them.id, notice.controllerId);
		Assert.Same(target.location, notice.location);
		Assert.All(target.residents.Where(r => r.IsLaborer), r => Assert.Same(r, r.tileWorked.personWorkingTile));
	}

	[Fact]
	public void SavedResistersCannotSupplyPoliceBenefits() {
		MakeResisters(target, 1);
		SaveCity saved = new(target);
		saved.residents.Single().citizenType = gameData.citizenTypes.First(t => t.Corruption > 0).Id;
		var loaded = saved.ToCity(gameData.map, gameData.players, gameData.unitPrototypes, gameData.civilizations,
			gameData.Buildings, gameData.citizenTypes, gameData.Inflows);
		Assert.Equal(1, loaded.ResisterCount());
		Assert.Equal(0, loaded.PoliceReduction());
	}

	[Fact]
	public void ResistersAreSaved() {
		Grow(target, them, 2);
		MakeResisters(target, 1);

		SaveCity saved = new(target);
		Assert.Single(saved.residents, r => r.resisting);
		City loaded = saved.ToCity(gameData.map, gameData.players, gameData.unitPrototypes, gameData.civilizations,
			gameData.Buildings, gameData.citizenTypes, gameData.Inflows);
		Assert.Equal(1, loaded.ResisterCount());
	}

	[Fact]
	public void ResistersCountTwiceTowardsACultureFlip() {
		gameData.rules.AllowCulturalConversions = true;
		Grow(target, us, 1);
		target.turnsSafeFromFlips = 0;
		double before = CultureFlip.Chance(target, us);
		Assert.True(before > 0);
		Resistance.StartResisting(target.residents.Single(r => r.nationality == us.civilization));

		Assert.Equal(2 * before, CultureFlip.Chance(target, us), 9);
	}
}
