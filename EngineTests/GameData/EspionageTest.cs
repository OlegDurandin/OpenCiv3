using System;
using System.Collections.Generic;
using System.Linq;
using C7Engine;
using C7GameData;
using C7GameData.Save;
using EngineTests.Utils;
using Xunit;
using Agent = C7GameData.Espionage.Agent;
using Mission = C7GameData.Espionage.Mission;
using Risk = C7GameData.Espionage.Risk;

namespace EngineTests.GameData;

// Diplomatic and espionage missions, in a real generated game.
public class EspionageTest : IClassFixture<SaveGameFixture> {
	private readonly C7GameData.GameData gameData;
	private readonly Player actor;
	private readonly Player target;
	private readonly City actorCity;
	private readonly City capital;
	private readonly City town;

	private class FixedRandom(double value) : Random {
		protected override double Sample() => value;
	}

	// Gives the numbers out of 100 in turn.
	private class Rolls(params int[] rolls) : Random {
		private int next;
		public override int Next(int max) {
			Assert.Equal(100, max);
			return rolls[next++];
		}
		public bool Spent => next == rolls.Length;
	}

	private static readonly Random Lucky = new FixedRandom(0);
	private static readonly Random Unlucky = new FixedRandom(0.999);

	public EspionageTest(SaveGameFixture fixture) {
		gameData = fixture.saveGame.Clone().ToGameData(fixture.behaviors);
		EngineStorage.InitializeGameDataForTests(gameData);
		EngineStorage.messagesToUI.Clear();

		List<Player> ais = gameData.players.Where(p => !p.isHuman && !p.isBarbarians).ToList();
		actor = ais[0];
		target = ais[1];
		actor.EnsureRelationshipExists(target);
		target.EnsureRelationshipExists(actor);

		Tile actorSite = gameData.map.tiles.First(IsFreeLand);
		actorCity = CityInteractions.BuildCity(actorSite, actor, "Spy Town");
		Tile capitalSite = gameData.map.tiles.First(t => IsFreeLand(t) && t.DistanceTo(actorSite) >= 10);
		capital = CityInteractions.BuildCity(capitalSite, target, "Target Capital");
		capital.capital = true;
		Tile townSite = gameData.map.tiles.First(t => IsFreeLand(t) && t.DistanceTo(actorSite) >= 10 && t.DistanceTo(capitalSite) >= 6);
		town = CityInteractions.BuildCity(townSite, target, "Target Town");
		town.capital = false;
		actor.gold = 100000;
		actorCity.capital = true;
		actor.government = GovernmentNamed("Monarchy");
		target.government = GovernmentNamed("Monarchy");
		foreach (Tech t in gameData.techs.Where(t => t.EnablesDiplomats)) {
			actor.knownTechs.Add(t.id);
		}
		actor.tileKnowledge.LearnTilesFrom(target.tileKnowledge, new[] { town.location, capital.location });
	}

	private bool IsFreeLand(Tile t) => t.IsLand() && t.IsAllowCities() && t.cityAtTile == null && t.unitsOnTile.Count == 0
		&& t.OwningPlayer() == null;

	private void GiveEmbassy() => actor.playerRelationships[target.id].hasEmbassy = true;

	private void GiveSpy() => actor.playerRelationships[target.id].hasSpy = true;

	private void BuildIntelligenceAgency() {
		actorCity.AddBuilding(gameData.Buildings.Find(b => b.HasWonderFlag(SaveBuilding.WonderFlag.AllowsSpyMissions)));
	}

	private Government GovernmentNamed(string name) => gameData.governments.Find(g => g.name == name);

	[Fact]
	public void InvalidTargetsAndPricesNeverChargeTheTreasury() {
		GiveSpy();
		BuildIntelligenceAgency();
		int gold = actor.gold;
		town.SetStoredShields(120_000_000);
		Assert.Null(Espionage.Cost(gameData, actor, target, Mission.Sabotage, town, Risk.Safely));
		Assert.Null(Espionage.Execute(gameData, actor, target, Mission.Sabotage, town, Risk.Safely, Lucky));
		town.SetStoredShields(20);
		Assert.Null(Espionage.Execute(gameData, actor, target, Mission.Sabotage, town, (Risk)9, Lucky));
		target.cities.Remove(town);
		Assert.Null(Espionage.Execute(gameData, actor, target, Mission.InvestigateCity, town, Risk.Immediate));
		actor.defeated = true;
		Assert.Null(Espionage.Execute(gameData, actor, target, Mission.InvestigateCity, capital, Risk.Immediate));
		Assert.Equal(gold, actor.gold);
		Assert.Equal(20, town.shieldsStored);
	}

	[Fact]
	public void DiplomaticMissionsNeedAnOpenEmbassyOrASpy() {
		Assert.False(Espionage.IsAvailable(gameData, actor, target, Mission.InvestigateCity));

		GiveEmbassy();
		Assert.True(Espionage.IsAvailable(gameData, actor, target, Mission.InvestigateCity));

		actor.DeclareWarOn(target, gameData.turn);
		Assert.False(Espionage.IsAvailable(gameData, actor, target, Mission.InvestigateCity));

		// A spy works in war, but never without the Intelligence Agency.
		GiveSpy();
		Assert.False(Espionage.IsAvailable(gameData, actor, target, Mission.InvestigateCity));
		BuildIntelligenceAgency();
		Assert.Equal([Agent.Spy], Espionage.Agents(gameData, actor, target, Mission.InvestigateCity));
	}

	[Fact]
	public void EitherAgentCanRunADiplomaticMission() {
		GiveEmbassy();
		GiveSpy();
		BuildIntelligenceAgency();
		Assert.Equal([Agent.Embassy, Agent.Spy], Espionage.Agents(gameData, actor, target, Mission.InvestigateCity));
		Assert.Equal([Agent.Spy], Espionage.Agents(gameData, actor, target, Mission.StealPlans));

		// A caught spy is lost, a caught diplomat costs nothing but the scandal.
		LetThemKnowMore();
		Assert.Equal(Agent.Embassy, Espionage.Execute(gameData, actor, target, Mission.StealTech, null, Risk.Safely, Unlucky, Agent.Embassy).agent);
		Assert.True(Espionage.HasSpy(actor, target));
		if (PlayerRelationship.AtPeace(actor, target)) {
			Espionage.Execute(gameData, actor, target, Mission.StealTech, null, Risk.Safely, Unlucky, Agent.Spy);
			Assert.False(Espionage.HasSpy(actor, target));
		}
	}

	[Fact]
	public void NoMissionsDuringAnarchyOrWithoutACapital() {
		GiveEmbassy();
		GiveSpy();
		BuildIntelligenceAgency();
		actor.government = gameData.governments.Find(g => g.transitionType);
		Assert.All(Espionage.Missions, m => Assert.False(Espionage.IsAvailable(gameData, actor, target, m)));

		actor.government = GovernmentNamed("Monarchy");
		actorCity.capital = false;
		Assert.Equal([Agent.Spy], Espionage.Agents(gameData, actor, target, Mission.InvestigateCity));
	}

	// Each government may be immune to one mission, whichever it is.
	[Fact]
	public void AScenarioGovernmentCanBeImmuneToAnyMission() {
		GiveSpy();
		BuildIntelligenceAgency();
		target.government = new Government { name = "Closed", immuneToMission = Espionage.RuleIndex(Mission.Sabotage) };
		Assert.False(Espionage.IsAvailable(gameData, actor, target, Mission.Sabotage));
		Assert.True(Espionage.IsAvailable(gameData, actor, target, Mission.Propaganda));
	}

	// The standard data, and a scenario with its own prices and agents.
	[Fact]
	public void TheRulesSayWhoRunsAMissionAndWhatItCosts() {
		Assert.Equal([20, 10, 10, 1, 60, 10, 100, 10, 80], gameData.rules.EspionageMissions.Select(m => m.baseCost));
		GiveEmbassy();
		gameData.rules.EspionageMissions[Espionage.RuleIndex(Mission.StealPlans)] = new() { baseCost = 6, byDiplomat = true };
		Assert.Equal([Agent.Embassy], Espionage.Agents(gameData, actor, target, Mission.StealPlans));
		int distance = actorCity.location.DistanceTo(capital.location);
		Assert.Equal(distance * capital.SizeLevel() + 6 * target.units.Count,
			Espionage.Cost(gameData, actor, target, Mission.StealPlans, null, Risk.Immediate));
	}

	// How sure an agent is: conscript, regular, veteran or elite.
	[Theory]
	[InlineData(0, 10, 30, 40, 25, 45, 55, 20)]
	[InlineData(1, 40, 60, 70, 55, 75, 85, 50)]
	[InlineData(2, 50, 70, 80, 65, 85, 95, 60)]
	[InlineData(3, 65, 85, 95, 80, 100, 100, 75)]
	public void ExperienceChangesTheChances(int level, int e1, int e2, int e3, int s1, int s2, int s3, int plant) {
		actor.government = new Government { name = "Test", diplomatLevel = level, spyLevel = level };
		Risk[] risks = [Risk.Immediate, Risk.Carefully, Risk.Safely];
		// Nothing but the agent's own work gets it caught stealing a tech.
		Assert.Equal([e1, e2, e3], risks.Select(r => Espionage.GetawayChance(actor, Mission.StealTech, r, Agent.Embassy)));
		Assert.Equal([s1, s2, s3], risks.Select(r => Espionage.GetawayChance(actor, Mission.StealTech, r, Agent.Spy)));
		Assert.Equal(s1 * 80 / 100, Espionage.SuccessChance(actor, Mission.StealTech, Risk.Immediate, Agent.Spy));
		Assert.Equal(s1, Espionage.SuccessChance(actor, Mission.Sabotage, Risk.Immediate, Agent.Spy));
		Assert.Equal(s1 * 80 / 100, Espionage.GetawayChance(actor, Mission.Sabotage, Risk.Immediate, Agent.Spy));
		Assert.Equal(plant, Espionage.SuccessChance(actor, Mission.PlantSpy, Risk.Immediate, Agent.Spy));
	}

	// Older saves only say whether spies are veterans and propaganda works.
	[Fact]
	public void OlderGovernmentsKeepTheirSpies() {
		var options = new System.Text.Json.JsonSerializerOptions { IncludeFields = true };
		Government old = System.Text.Json.JsonSerializer.Deserialize<Government>("""{"immuneToPropaganda":true,"veteranSpies":true}""", options);
		Assert.Equal((6, 2, 1), (old.immuneToMission, old.spyLevel, old.diplomatLevel));
		Government plain = System.Text.Json.JsonSerializer.Deserialize<Government>("""{"immuneToPropaganda":false,"veteranSpies":false}""", options);
		Assert.Equal((-1, 1, 1), (plain.immuneToMission, plain.spyLevel, plain.diplomatLevel));
	}

	[Fact]
	public void SpyMissionsNeedTheIntelligenceAgencyAndASpy() {
		Assert.False(Espionage.IsAvailable(gameData, actor, target, Mission.PlantSpy));

		BuildIntelligenceAgency();
		Assert.True(Espionage.IsAvailable(gameData, actor, target, Mission.PlantSpy));
		Assert.False(Espionage.IsAvailable(gameData, actor, target, Mission.Sabotage));

		// Neither an embassy nor peace is needed, but a capital is.
		actor.DeclareWarOn(target, gameData.turn);
		Assert.True(Espionage.IsAvailable(gameData, actor, target, Mission.PlantSpy));
		capital.capital = false;
		Assert.False(Espionage.IsAvailable(gameData, actor, target, Mission.PlantSpy));

		GiveSpy();
		Assert.False(Espionage.IsAvailable(gameData, actor, target, Mission.PlantSpy));
		Assert.True(Espionage.IsAvailable(gameData, actor, target, Mission.Sabotage));

		target.government = GovernmentNamed("Democracy");
		Assert.False(Espionage.IsAvailable(gameData, actor, target, Mission.Propaganda));
	}

	[Fact]
	public void CostsGrowWithDistanceSizeAndRisk() {
		int distance = actorCity.location.DistanceTo(town.location);
		int expected = distance * town.SizeLevel() + 10 * town.residents.Count;
		Assert.Equal(expected, Espionage.Cost(gameData, actor, target, Mission.InvestigateCity, town, Risk.Safely));

		town.SetStoredShields(40);
		int sabotage = distance * town.SizeLevel() + 10 * 40;
		Assert.Equal(sabotage, Espionage.Cost(gameData, actor, target, Mission.Sabotage, town, Risk.Immediate));
		Assert.Equal(sabotage * 3 / 2, Espionage.Cost(gameData, actor, target, Mission.Sabotage, town, Risk.Carefully));
		Assert.Equal(sabotage * 2, Espionage.Cost(gameData, actor, target, Mission.Sabotage, town, Risk.Safely));
	}

	// Conquests 0x523ee0: half the base again per treasury of theirs in ours,
	// and the base again per culture of theirs in ours.
	[Fact]
	public void RichAndCulturedCitiesCostMoreToSway() {
		int distance = actorCity.location.DistanceTo(town.location) * town.SizeLevel();
		actor.gold = 1000;
		target.gold = 500;
		actorCity.perPlayerCulture[actor] = 100;
		town.perPlayerCulture[target] = 250;
		int ours = CultureFlip.TotalCulture(actor), theirs = CultureFlip.TotalCulture(target);
		Assert.True(ours > 0 && theirs > 0);
		Assert.Equal(distance + 100 + 50 * 500 / 1000 + 100 * theirs / ours,
			Espionage.Cost(gameData, actor, target, Mission.Propaganda, town, Risk.Immediate));

		actor.gold = 0;
		Assert.NotNull(Espionage.Cost(gameData, actor, target, Mission.Propaganda, town, Risk.Immediate));
	}

	[Fact]
	public void OurNationalsInTheCityMakeAMissionCheaper() {
		while (town.residents.Count < 4) {
			town.residents.Add(new CityResident { nationality = target.civilization, city = town, citizenType = town.residents[0].citizenType });
		}
		int full = actorCity.location.DistanceTo(town.location) * town.SizeLevel() + 40;
		Assert.Equal(full, Espionage.Cost(gameData, actor, target, Mission.InvestigateCity, town, Risk.Immediate));
		town.residents[0].nationality = actor.civilization;
		town.residents[1].nationality = actor.civilization;
		Assert.Equal(full * 7 / 9, Espionage.Cost(gameData, actor, target, Mission.InvestigateCity, town, Risk.Immediate));
	}

	[Fact]
	public void AFailedPlantMarksTheTargetUntilTheMarkClears() {
		target.isHuman = true;
		GiveEmbassy();
		BuildIntelligenceAgency();

		Espionage.Result failed = Espionage.Execute(gameData, actor, target, Mission.PlantSpy, null, Risk.Immediate, Unlucky);
		Assert.False(failed.succeeded);
		Assert.True(failed.caught);
		Assert.Contains(EngineStorage.messagesToUI, m => m is MsgEspionageIncident i && i.actor == actor);

		// Marked: even a lucky try fails.
		Assert.False(Espionage.Execute(gameData, actor, target, Mission.PlantSpy, null, Risk.Immediate, Lucky).succeeded);

		Espionage.DoTurn(gameData, Lucky);
		Espionage.Result planted = Espionage.Execute(gameData, actor, target, Mission.PlantSpy, null, Risk.Immediate, Lucky);
		Assert.True(planted.succeeded);
		Assert.True(Espionage.HasSpy(actor, target));
	}

	[Fact]
	public void MissionsArePaidFor() {
		GiveEmbassy();
		int gold = actor.gold;
		Espionage.Result result = Espionage.Execute(gameData, actor, target, Mission.InvestigateCity, town, Risk.Immediate, Lucky);
		Assert.True(result.succeeded);
		Assert.Equal(gold - result.cost, actor.gold);

		actor.gold = 0;
		Assert.Null(Espionage.Execute(gameData, actor, target, Mission.InvestigateCity, town, Risk.Immediate, Lucky));
	}

	[Fact]
	public void ACaughtSpyIsLost() {
		BuildIntelligenceAgency();
		GiveSpy();
		int attitude = target.playerRelationships[actor.id].attitudeMemory;

		Espionage.Result result = Espionage.Execute(gameData, actor, target, Mission.StealWorldMap, null, Risk.Safely, Unlucky);

		Assert.Equal(1, target.playerRelationships[actor.id].spiesCaught);
		Assert.True(target.playerRelationships[actor.id].attitudeMemory >= attitude + 4);

		Assert.True(result.caught);
		Assert.False(result.succeeded);
		Assert.False(Espionage.HasSpy(actor, target));
		Assert.Equal(result.war, PlayerRelationship.AtWar(actor, target));
	}

	// An agent who succeeds may still be found out: 20% after sabotage, 10%
	// after stealing plans or exposing a spy. The map is stolen 4 times in 5.
	[Theory]
	[InlineData(Mission.Sabotage, 54, 20, true, false)]
	[InlineData(Mission.Sabotage, 54, 19, true, true)]
	[InlineData(Mission.Sabotage, 55, null, false, true)]
	[InlineData(Mission.StealPlans, 54, 10, true, false)]
	[InlineData(Mission.StealPlans, 54, 9, true, true)]
	[InlineData(Mission.ExposeSpy, 54, 10, true, false)]
	[InlineData(Mission.ExposeSpy, 54, 9, true, true)]
	[InlineData(Mission.StealWorldMap, 54, 79, true, false)]
	[InlineData(Mission.StealWorldMap, 54, 80, false, false)]
	[InlineData(Mission.StealWorldMap, 55, null, false, true)]
	public void EachMissionHasItsOwnWayToFail(Mission mission, int first, int? second, bool succeeded, bool caught) {
		target.isHuman = true;
		BuildIntelligenceAgency();
		GiveSpy();
		target.playerRelationships[actor.id].hasSpy = true;
		town.SetStoredShields(41);
		Rolls rolls = second is int s ? new(first, s) : new(first);

		Espionage.Result result = Espionage.Execute(gameData, actor, target, mission, town, Risk.Immediate, rolls);

		Assert.True(rolls.Spent);
		Assert.Equal((succeeded, caught), (result.succeeded, result.caught));
		Assert.Equal(!caught, Espionage.HasSpy(actor, target));
		if (mission == Mission.Sabotage) {
			Assert.Equal(succeeded ? 20 : 41, town.shieldsStored);
			Assert.Equal(succeeded ? 21 : 0, result.shieldsDestroyed);
		}
	}

	[Fact]
	public void PropagandaWinsACityWhenThreeInFourCitizensAreSwayed() {
		BuildIntelligenceAgency();
		GiveSpy();
		actor.government = GovernmentNamed("Democracy");
		target.government = GovernmentNamed("Despotism");
		Assert.True(Espionage.PropagandaChance(gameData, actor, town, town.residents[0]) > 0);
		Assert.Equal(0, Espionage.PropagandaChance(gameData, actor, capital, capital.residents[0]));

		town.perPlayerCulture[target] = 10; // Or the town would fall apart.
		Espionage.Result result = Espionage.Execute(gameData, actor, target, Mission.Propaganda, town, Risk.Immediate, Lucky);

		Assert.True(result.cityJoined);
		Assert.False(result.caught);
		Assert.Equal(actor, town.owner);
	}

	[Fact]
	public void TheMoodOfTheCityMattersToPropaganda() {
		actor.government = GovernmentNamed("Democracy");
		target.government = GovernmentNamed("Despotism");
		town.residents[0].nationality = actor.civilization;
		int Chance() => Espionage.PropagandaChance(gameData, actor, town, town.residents[0]);
		int normal = Chance();
		Assert.InRange(normal, 11, 84);

		town.celebratingWeLoveTheKingDay = true;
		Assert.Equal(normal - 10, Chance());

		town.celebratingWeLoveTheKingDay = false;
		town.isInCivilDisorder = true;
		Assert.Equal(normal + 10, Chance());

		actor.government.briberyModifiers[target.government.name] = 200;
		Assert.Equal(95, Chance());
	}

	[Fact]
	public void FailedPropagandaLeavesTheSwayedConfusedForATime() {
		BuildIntelligenceAgency();
		GiveSpy();
		while (town.residents.Count < 4) {
			town.residents.Add(new CityResident { nationality = target.civilization, city = town, citizenType = town.residents[0].citizenType });
		}
		// Our own nationals are easier to sway: only this one is.
		town.residents[0].nationality = actor.civilization;
		int others = Espionage.PropagandaChance(gameData, actor, town, town.residents[1]);
		Random oneSwayed = new FixedRandom((others + 10) / 100.0);

		Espionage.Result result = Espionage.Execute(gameData, actor, target, Mission.Propaganda, town, Risk.Immediate, oneSwayed);

		Assert.False(result.cityJoined);
		Assert.Equal(1, result.citizensSwayed);
		Assert.Equal(target, town.owner);
		Assert.Equal(1, town.confusedCitizens);

		// Not added to: raised to the newly swayed, or kept.
		town.confusedCitizens = 3;
		Espionage.Execute(gameData, actor, target, Mission.Propaganda, town, Risk.Immediate, oneSwayed);
		Assert.Equal(3, town.confusedCitizens);

		Espionage.DoTurn(gameData, Unlucky);
		Assert.Equal(2, town.confusedCitizens);
	}

	[Fact]
	public void ExposingASpyNeedsOneToExpose() {
		BuildIntelligenceAgency();
		GiveSpy();

		Espionage.Result none = Espionage.Execute(gameData, actor, target, Mission.ExposeSpy, null, Risk.Immediate, Lucky);
		Assert.False(none.succeeded);
		Assert.True(none.caught);

		GiveSpy();
		target.playerRelationships[actor.id].hasSpy = true;
		Espionage.Result exposed = Espionage.Execute(gameData, actor, target, Mission.ExposeSpy, null, Risk.Immediate, Lucky);
		Assert.True(exposed.succeeded);
		Assert.False(Espionage.HasSpy(target, actor));
	}

	[Fact]
	public void StolenPlansShowTheUnitsForTheTurn() {
		BuildIntelligenceAgency();
		GiveSpy();

		Espionage.Execute(gameData, actor, target, Mission.StealPlans, null, Risk.Immediate, Lucky);
		Assert.True(Espionage.SeesUnitsOf(gameData, actor, target));

		gameData.turn++;
		Assert.False(Espionage.SeesUnitsOf(gameData, actor, target));
	}

	private List<Espionage.Result> AISpies(Random random) {
		Random original = C7GameData.GameData.rng;
		C7GameData.GameData.rng = random;
		try {
			return PlayerAI.MaybeRunEspionage(actor, gameData);
		} finally {
			C7GameData.GameData.rng = original;
		}
	}

	[Fact]
	public void TheAISpiesOnlyOnHumans() {
		BuildIntelligenceAgency();
		foreach (Player p in gameData.players) {
			p.isHuman = false;
		}
		Assert.Empty(AISpies(Lucky));

		target.isHuman = true;
		actor.gold = actor.cities.Count * 32;
		Assert.Empty(AISpies(Lucky));

		actor.gold = 100000;
		Assert.Equal(Mission.PlantSpy, AISpies(Lucky)[0].mission);
		Assert.True(Espionage.HasSpy(actor, target));
	}

	[Fact]
	public void AnAIWithASpyStealsTechsFromTheLearned() {
		BuildIntelligenceAgency();
		GiveSpy();
		target.isHuman = true;
		Assert.Empty(AISpies(Lucky)); // They know nothing more.

		LetThemKnowMore();
		Espionage.Result result = Assert.Single(AISpies(Lucky));
		Assert.Equal((Mission.StealTech, Agent.Spy, true), (result.mission, result.agent, result.succeeded));
		Assert.Empty(AISpies(Unlucky));
	}

	[Fact]
	public void TheAIAimsAtTheWorkThatMatters() {
		Building wonder = gameData.Buildings.Find(b => b.IsGreatWonder());
		capital.SetStoredShields(30);
		town.SetStoredShields(10);
		Assert.Equal(capital, PlayerAI.CityToSabotage(target));
		town.itemBeingProduced = wonder;
		Assert.Equal(town, PlayerAI.CityToSabotage(target));

		// The capital counts half; our nationals double a town's worth.
		town.residents[0].nationality = actor.civilization;
		Assert.Equal(town, PlayerAI.CityToSway(actor, target));
	}

	private Tech LetThemKnowMore() {
		Tech tech = actor.GetAvailableTechsToResearch(gameData.techs).First();
		target.knownTechs.Clear();
		foreach (ID known in actor.knownTechs) {
			target.knownTechs.Add(known);
		}
		target.knownTechs.Add(tech.id);
		return tech;
	}

	[Fact]
	public void StealingATechGivesOneTheTargetKnows() {
		GiveEmbassy();
		Tech tech = LetThemKnowMore();

		Espionage.Result result = Espionage.Execute(gameData, actor, target, Mission.StealTech, null, Risk.Safely, Lucky);

		Assert.True(result.succeeded);
		Assert.Equal(tech, result.stolenTech);
		Assert.Contains(tech.id, actor.knownTechs);
	}

	[Fact]
	public void TheTechToStealCanBeNamed() {
		GiveEmbassy();
		List<Tech> techs = actor.GetAvailableTechsToResearch(gameData.techs).Take(3).ToList();
		Assert.Equal(3, techs.Count);
		target.knownTechs.UnionWith(techs.Select(t => t.id));

		foreach (Tech tech in techs) {
			if (!actor.knownTechs.Contains(tech.id)) {
				Assert.Equal(tech, Espionage.Execute(gameData, actor, target, Mission.StealTech, null, Risk.Safely, Lucky, tech: tech).stolenTech);
			}
		}
	}

	[Fact]
	public void OnlyKnownCitiesCanBeAimedAt() {
		Assert.Contains(town, Espionage.TargetCities(actor, target, Mission.Sabotage));
		Assert.DoesNotContain(actorCity, Espionage.TargetCities(target, actor, Mission.Sabotage));
		Assert.Equal([capital], Espionage.TargetCities(actor, target, Mission.StealPlans));
	}
}
