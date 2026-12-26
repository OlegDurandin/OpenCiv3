using System.Linq;
using C7Engine;
using C7GameData;
using EngineTests.Utils;
using Xunit;

namespace EngineTests.GameData;

public class TouchGovernmentTest : IClassFixture<SaveGameFixture>, System.IDisposable {
	private readonly C7GameData.GameData game;
	private readonly Player player;
	private readonly Tech tech;
	private readonly Government feudalism;

	public TouchGovernmentTest(SaveGameFixture fixture) {
		game = fixture.saveGame.Clone().ToGameData(fixture.behaviors);
		EngineStorage.InitializeGameDataForTests(game);
		player = game.players.First(p => p.isHuman);
		tech = game.techs.Single(t => t.Name == "Feudalism");
		feudalism = game.governments.Single(g => g.name == "Feudalism");
		player.knownTechs.Clear();
		var tile = game.map.tiles.First(t => t.IsLand() && !t.HasCity() && t.IsAllowCities());
		CityInteractions.BuildCity(tile, player, "Home");
	}

	public void Dispose() => EngineStorage.messagesToUI.Clear();

	[Fact]
	public void FeudalismPromptsOnceAndCanBeChosenAfterAnarchy() {
		var notices = new TouchGovernment(player);
		Assert.Equal(tech.id, feudalism.prerequisiteTech);
		Assert.False(TouchGovernment.CanStart(game, player));
		player.SetCurrentlyResearchedTech(tech.id);
		player.turnsResearched = player.rules.MaximumResearchTime - 1;
		player.DoPerTurnScienceUpdates(game, 1);
		Assert.True(notices.Changed(player));
		var state = game.RandomState;
		Assert.Same(feudalism, Assert.Single(notices.Collect(game, player)));
		Assert.Empty(notices.Collect(game, player));
		Assert.Empty(new TouchGovernment(player).Collect(game, player));
		Assert.True(TouchGovernment.CanStart(game, player));
		int longest = player.GetTurnsOfAnarchyForTransition(game, longest: true);
		Assert.Equal(state, game.RandomState);
		Assert.False(player.government.transitionType);
		new StartGovernmentTransitionMsg(player).process();
		Assert.True(player.government.transitionType);
		Assert.InRange(player.inAnarchyUntilTurn - game.turn, 1, longest);
		Assert.False(TouchGovernment.MustChoose(game, player));
		Assert.False(TouchGovernment.CanStart(game, player));
		game.turn = player.inAnarchyUntilTurn;
		Assert.True(TouchGovernment.MustChoose(game, player));
		new SelectGovernmentMsg(player, feudalism).process();
		Assert.Same(feudalism, player.government);
		Assert.False(TouchGovernment.MustChoose(game, player));
	}

	[Fact]
	public void TradeCollectsMultipleUnlocksWithoutRepeatingOldGovernments() {
		var notices = new TouchGovernment(player);
		var republic = game.governments.Single(g => g.name == "Republic");
		player.AcquireTechs(game, [tech, game.techs.Single(t => t.id == republic.prerequisiteTech)]);
		var unlocked = notices.Collect(game, player);
		Assert.Contains(feudalism, unlocked);
		Assert.Contains(republic, unlocked);
		player.AcquireTechs(game, [tech, game.techs.Single(t => t.Name == "Pottery")]);
		Assert.Empty(notices.Collect(game, player));
	}

	[Fact]
	public void UnlockDuringAnarchyDoesNotStartAnotherRevolution() {
		player.AcquireTechs(game, [tech]);
		var notices = new TouchGovernment(player);
		Assert.True(player.BeginRevolution(game));
		var republic = game.governments.Single(g => g.name == "Republic");
		player.AcquireTechs(game, [game.techs.Single(t => t.id == republic.prerequisiteTech)]);
		Assert.Empty(notices.Collect(game, player));
		Assert.Contains(republic, TouchGovernment.Alternatives(game, player));
	}
}
