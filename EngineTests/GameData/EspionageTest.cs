using System;
using System.Collections.Generic;
using System.Linq;
using C7Engine;
using C7GameData;
using C7GameData.Save;
using EngineTests.Utils;
using Xunit;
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

		GiveSpy();
		Assert.True(Espionage.IsAvailable(gameData, actor, target, Mission.InvestigateCity));
	}

	[Fact]
	public void SpyMissionsNeedTheIntelligenceAgencyAndASpy() {
		GiveEmbassy();
		Assert.False(Espionage.IsAvailable(gameData, actor, target, Mission.PlantSpy));

		BuildIntelligenceAgency();
		Assert.True(Espionage.IsAvailable(gameData, actor, target, Mission.PlantSpy));
		Assert.False(Espionage.IsAvailable(gameData, actor, target, Mission.Sabotage));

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

		Espionage.Result result = Espionage.Execute(gameData, actor, target, Mission.StealWorldMap, null, Risk.Safely, Unlucky);

		Assert.True(result.caught);
		Assert.False(result.succeeded);
		Assert.False(Espionage.HasSpy(actor, target));
		Assert.Equal(result.war, PlayerRelationship.AtWar(actor, target));
	}

	[Fact]
	public void SabotageDestroysHalfTheShields() {
		BuildIntelligenceAgency();
		GiveSpy();
		town.SetStoredShields(41);

		Espionage.Result result = Espionage.Execute(gameData, actor, target, Mission.Sabotage, town, Risk.Immediate, Lucky);

		Assert.True(result.succeeded);
		Assert.Equal(20, result.shieldsDestroyed);
		Assert.Equal(21, town.shieldsStored);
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

	// The manual: a celebration "significantly increases the chance of
	// failure" of enemy propaganda. Halved here.
	[Fact]
	public void PropagandaIsHalvedInACelebratingCity() {
		actor.government = GovernmentNamed("Democracy");
		target.government = GovernmentNamed("Despotism");
		town.residents[0].nationality = actor.civilization;
		int normal = Espionage.PropagandaChance(gameData, actor, town, town.residents[0]);
		Assert.True(normal > 1);

		town.celebratingWeLoveTheKingDay = true;

		Assert.Equal(normal / 2, Espionage.PropagandaChance(gameData, actor, town, town.residents[0]));
	}

	[Fact]
	public void FailedPropagandaLeavesTheSwayedConfusedForATime() {
		BuildIntelligenceAgency();
		GiveSpy();
		actor.government = GovernmentNamed("Despotism");
		target.government = GovernmentNamed("Despotism");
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
		Assert.True(none.noSpyFound);
		Assert.False(none.succeeded);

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

	[Fact]
	public void TheAIPlantsASpyWhenItCanEasilyAffordIt() {
		GiveEmbassy();
		BuildIntelligenceAgency();
		Random original = C7GameData.GameData.rng;
		C7GameData.GameData.rng = Lucky;
		try {
			actor.gold = 0;
			Assert.Null(PlayerAI.MaybeRunEspionage(actor, gameData));

			actor.gold = 100000;
			Espionage.Result result = PlayerAI.MaybeRunEspionage(actor, gameData);
			Assert.Equal(Mission.PlantSpy, result.mission);
			Assert.True(Espionage.HasSpy(actor, target));
		} finally {
			C7GameData.GameData.rng = original;
		}
	}

	[Fact]
	public void StealingATechGivesOneTheTargetKnows() {
		GiveEmbassy();
		Tech tech = actor.GetAvailableTechsToResearch(gameData.techs).First();
		target.knownTechs.Clear();
		foreach (ID known in actor.knownTechs) {
			target.knownTechs.Add(known);
		}
		target.knownTechs.Add(tech.id);

		Espionage.Result result = Espionage.Execute(gameData, actor, target, Mission.StealTech, null, Risk.Safely, Lucky);

		Assert.True(result.succeeded);
		Assert.Equal(tech, result.stolenTech);
		Assert.Contains(tech.id, actor.knownTechs);
	}
}
