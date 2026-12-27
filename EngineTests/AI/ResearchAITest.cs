using System.Linq;
using C7Engine;
using C7Engine.AI;
using C7GameData;
using EngineTests.Utils;
using Xunit;

namespace EngineTests.AI;

// What an AI sees in an advance besides units, resources and the economy.
public class ResearchAITest : IClassFixture<SaveGameFixture> {
	private readonly C7GameData.GameData game;
	private readonly Player ai;
	private readonly Player rival;
	private readonly City capital;

	public ResearchAITest(SaveGameFixture fixture) {
		EngineStorage.animationsEnabled = false;
		EngineStorage.messagesToUI.Clear();
		game = fixture.saveGame.Clone().ToGameData(fixture.behaviors);
		EngineStorage.InitializeGameDataForTests(game);
		var players = game.players.Where(p => !p.isHuman && !p.isBarbarians).ToList();
		(ai, rival) = (players[0], players[1]);
		capital = CityInteractions.BuildCity(ai.units.First(u => u.unitType.isSettler).location, ai, "Capital");
		ai.playerRelationships.Clear();
	}

	private static Tech Advance(int id) => new() {
		id = ID.FromString($"tech-{id}"), Name = $"Advance {id}", Cost = 10, EraCivilopediaName = EraUtils.ANCIENT_TIMES_CVLPD,
	};

	private double Value(Tech tech, bool war = false) =>
		new ResearchAI(ai, game, war).Value(tech, new TechEffects(game, tech, ai.civilization));

	private Building Named(string entry) => game.Buildings.Single(b => b.civilopediaEntry == entry);

	[Fact]
	public void AnAdvanceThatOpensNothingAddsNothing() {
		Assert.Equal(0, Value(Advance(501)));
	}

	[Fact]
	public void UnrestMakesTemplesMoreUrgent() {
		var temples = Named("BLDG_Temple").requiredTech;
		double calm = Value(temples);
		capital.isInCivilDisorder = true;
		Assert.True(calm > 0);
		Assert.True(Value(temples) > calm + 5);
	}

	[Fact]
	public void AWonderSomebodyBuiltIsNoReasonToHurry() {
		var bach = game.Buildings.First(b => b.IsGreatWonder() && b.requiredTech?.CivilopediaEntry == "TECH_Music_Theory");
		double open = Value(bach.requiredTech);
		capital.AddBuilding(bach);
		Assert.True(open > 0);
		Assert.Equal(0, Value(bach.requiredTech));
	}

	[Fact]
	public void TheAiPutsOffWhatWouldEndItsOwnWonder() {
		var oracle = game.Buildings.Single(b => b.name == "The Oracle");
		var theology = oracle.renderedObsoleteBy;
		double before = Value(theology);
		capital.AddBuilding(oracle);
		Assert.True(Value(theology) < before);
		// Put off, but never ruled out.
		Assert.True(DomesticAI.ResearchPriority(ai, game)(theology) > 0);
	}

	[Fact]
	public void WorkersFarmsAndTheMapCount() {
		Assert.True(ai.units.Any(u => u.unitType.isWorker));
		Assert.True(Value(new Tech { id = ID.FromString("tech-502"), DoublesWorkerRate = true }) >= 4);
		Assert.True(Value(new Tech { id = ID.FromString("tech-503"), EnablesIrrigationEverywhere = true }) >= 2);
		var satellites = new Tech { id = ID.FromString("tech-504"), RevealsWorldMap = true };
		Assert.True(Value(satellites) > 3);
		ai.tileKnowledge.RevealWorld(game.map.tiles);
		Assert.Equal(0, Value(satellites));
	}

	[Fact]
	public void DiplomacyIsWorthNothingUntilWeMeetSomebody() {
		var treaties = new Tech { id = ID.FromString("tech-505"), EnablesMutualProtection = true, EnablesTradeEmbargoes = true };
		Assert.Equal(0, Value(treaties));
		ai.EnsureRelationshipExists(rival);
		rival.EnsureRelationshipExists(ai);
		double peace = Value(treaties);
		Assert.True(peace > 0);
		Assert.True(Value(treaties, war: true) > peace);
	}
}
