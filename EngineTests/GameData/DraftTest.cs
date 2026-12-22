using System;
using System.Linq;
using C7Engine;
using C7GameData;
using C7GameData.Save;
using EngineTests.Utils;
using Xunit;

namespace EngineTests.GameData;

public class DraftTest : IClassFixture<SaveGameFixture> {
	private readonly SaveGameFixture fixture;
	private readonly C7GameData.GameData gameData;
	private readonly Player human;
	private readonly Player enemy;

	public DraftTest(SaveGameFixture fixture) {
		this.fixture = fixture;
		EngineStorage.animationsEnabled = false;
		EngineStorage.messagesToUI.Clear();
		gameData = fixture.saveGame.Clone().ToGameData(fixture.behaviors);
		EngineStorage.InitializeGameDataForTests(gameData);
		human = gameData.players.First(p => p.isHuman);
		enemy = gameData.players.First(p => !p.isHuman && !p.isBarbarians);
		human.government = Government("Despotism");
	}

	private Government Government(string name) => gameData.governments.Find(g => g.name == name);
	private Tech TechNamed(string name) => gameData.techs.Find(t => t.Name == name);
	private UnitPrototype Proto(string name) => gameData.unitPrototypes.Find(u => u.name == name);

	private void Learn(params string[] techs) {
		foreach (string t in techs) {
			human.knownTechs.Add(TechNamed(t).id);
		}
	}

	private void LearnFor(string unitName) {
		human.knownTechs.Add(Proto(unitName).requiredTech.id);
	}

	private City CityOfSize(Player owner, int size, int skip = 0) {
		Tile tile = gameData.map.tiles.Where(t => t.IsLand() && !t.HasCity() && t.unitsOnTile.Count == 0
			&& t.GetTilesWithinRankDistance(2).All(n => Tile.IsTileValid(n) && n.IsLand() && !n.HasCity() && n.unitsOnTile.Count == 0))
			.Skip(skip).First();
		City city = CityInteractions.BuildCity(tile, owner, "Barracksburg");
		while (city.residents.Count < size) {
			city.residents.Add(new CityResident { nationality = owner.civilization, city = city, citizenType = city.residents[0].citizenType });
		}
		return city;
	}

	[Fact]
	public void TheRulesComeFromTheEditor() {
		Assert.True(TechNamed("Nationalism").EnablesConscription);
		Assert.True(Proto("Rifleman").draftable);
		Assert.True(Proto("Spearman").draftable);
		Assert.False(Proto("Cavalry").draftable);
		Assert.Equal(0, Government("Anarchy").draftLimit);
		Assert.Equal(2, Government("Despotism").draftLimit);
		Assert.Equal(1, Government("Republic").draftLimit);
		Assert.Equal(20, gameData.rules.TurnPenaltyForEachDraftedCitizen);
	}

	[Fact]
	public void DraftingNeedsNationalism() {
		City city = CityOfSize(human, 8);
		LearnFor("Spearman");
		Assert.False(Draft.CanDraft(gameData, city));

		Learn("Nationalism");
		Assert.True(Draft.CanDraft(gameData, city));
	}

	[Fact]
	public void TheDraftGivesTheBestDraftableUnitAsAConscript() {
		City city = CityOfSize(human, 8);
		human.knownTechs.Clear();
		LearnFor("Spearman");
		Learn("Nationalism");
		// Nationalism also brings Riflemen, which beat Spearmen.
		Assert.Equal(TechNamed("Nationalism"), Proto("Rifleman").requiredTech);
		MapUnit unit = Draft.DraftUnit(gameData, city);

		Assert.Equal("Rifleman", unit.unitType.name);
		Assert.Same(city.location, unit.location);
		Assert.Equal(2, unit.experienceLevel.baseHitPoints);
		Assert.Equal(7, city.residents.Count);
		Assert.Equal(1, city.unitsDraftedThisTurn);
		Assert.Equal(20, city.turnsOfUnhappinessDueToDrafting);
	}

	[Fact]
	public void EachCityDraftsUpToTheGovernmentsLimitATurn() {
		City city = CityOfSize(human, 12);
		City other = CityOfSize(human, 12, skip: 40);
		Learn("Nationalism");
		LearnFor("Spearman");

		Assert.NotNull(Draft.DraftUnit(gameData, city));
		Assert.NotNull(Draft.DraftUnit(gameData, city));
		Assert.Null(Draft.DraftUnit(gameData, city));
		Assert.NotNull(Draft.DraftUnit(gameData, other));

		human.DecrementCityUnhappinessPenalties(gameData);
		Assert.Equal(0, city.unitsDraftedThisTurn);
		Assert.Equal(39, city.turnsOfUnhappinessDueToDrafting);

		human.government = Government("Republic");
		Assert.NotNull(Draft.DraftUnit(gameData, city));
		Assert.Null(Draft.DraftUnit(gameData, city));

		human.government = Government("Anarchy");
		Assert.Null(Draft.DraftUnit(gameData, other));
	}

	[Fact]
	public void OnlyBigCitiesDraftAndOnlyTheirOwnPeople() {
		Learn("Nationalism");
		LearnFor("Spearman");
		City small = CityOfSize(human, 6);
		Assert.False(Draft.CanDraft(gameData, small));
		small.residents.Add(new CityResident { nationality = human.civilization, city = small, citizenType = small.residents[0].citizenType });
		Assert.True(Draft.CanDraft(gameData, small));

		foreach (CityResident r in small.residents) {
			r.nationality = enemy.civilization;
		}
		Assert.False(Draft.CanDraft(gameData, small));
	}

	[Fact]
	public void DraftedCitizensLeaveUnhappiness() {
		City city = CityOfSize(human, 8);
		int Unhappy() {
			city.RecalculateCitizenMoods(gameData);
			return city.residents.Count(r => r.mood == CityResident.Mood.Unhappy);
		}
		int unhappyBefore = Unhappy();

		// Two drafts' worth of turns: two more unhappy faces.
		city.turnsOfUnhappinessDueToDrafting = 2 * gameData.rules.TurnPenaltyForEachDraftedCitizen;
		Assert.Equal(unhappyBefore + 2, Unhappy());

		// Halfway through, one.
		city.turnsOfUnhappinessDueToDrafting = gameData.rules.TurnPenaltyForEachDraftedCitizen;
		Assert.Equal(unhappyBefore + 1, Unhappy());
	}

	[Fact]
	public void TheAIDraftsDefendersOnlyAtWar() {
		Learn("Nationalism");
		LearnFor("Spearman");
		CityOfSize(human, 10);

		Assert.Equal(0, PlayerAI.MaybeDraft(human, gameData));

		human.EnsureRelationshipExists(enemy);
		enemy.EnsureRelationshipExists(human);
		human.DeclareWarOn(enemy, gameData.turn);
		int drafted = PlayerAI.MaybeDraft(human, gameData);
		Assert.True(drafted >= 1);

		// Not again while the last draft still rankles.
		Assert.Equal(0, PlayerAI.MaybeDraft(human, gameData));
	}

	[Fact]
	public void TheDraftIsSaved() {
		City city = CityOfSize(human, 9);
		city.turnsOfUnhappinessDueToDrafting = 25;
		city.unitsDraftedThisTurn = 1;

		C7GameData.GameData loaded = SaveGame.FromGameData(gameData).ToGameData(fixture.behaviors);

		City back = loaded.cities.First(c => c.location.XCoordinate == city.location.XCoordinate && c.location.YCoordinate == city.location.YCoordinate);
		Assert.Equal(25, back.turnsOfUnhappinessDueToDrafting);
		Assert.Equal(1, back.unitsDraftedThisTurn);
	}
}
