using System.Linq;
using System.Threading.Tasks;
using C7Engine;
using C7Engine.AI.UnitAI;
using C7GameData;
using C7GameData.AIData;
using EngineTests.Utils;
using Xunit;

namespace EngineTests.AI.UnitAI;

public class DefenderAITest : IClassFixture<SaveGameFixture>, System.IDisposable {
	private readonly C7GameData.GameData game;
	private readonly Player ai;
	private readonly Tile home;

	public DefenderAITest(SaveGameFixture fixture) {
		game = fixture.saveGame.Clone().ToGameData(fixture.behaviors);
		EngineStorage.InitializeGameDataForTests(game);
		ai = game.players.First(p => !p.isHuman && !p.isBarbarians);
		home = game.map.tiles.First(t => t.IsLand() && t.IsAllowCities() && !t.unitsOnTile.Any());
	}

	public void Dispose() => EngineStorage.messagesToUI.Clear();

	private MapUnit Defender() {
		game.SpawnUnit(ai, game.unitPrototypes.First(p => p.name == "Spearman"), home);
		var unit = ai.units.Last();
		unit.OnBeginTurn();
		return unit;
	}

	[Fact]
	public async Task ReassignsDefendersAfterTheirDestinationChangesHands() {
		CityInteractions.BuildCity(home, ai, "Home");
		Tile destination = game.map.tiles.First(t => t.IsLand() && t.IsAllowCities()
			&& !t.unitsOnTile.Any() && t.DistanceTo(home) >= 5);
		var town = CityInteractions.BuildCity(destination, ai, "Outpost");
		var guard = Defender();
		guard.currentAI = new DefenderAI(new DefenderAIData { destination = destination });

		CityInteractions.TradeCity(town, game.players.Single(p => p.isHuman));
		Assert.NotSame(ai, town.owner);
		var plan = DefenderAI.MakeAiDataForDefendAtRiskCity(Defender(), ai, int.MaxValue);
		Assert.Same(home, plan.destination);
		Assert.Equal(C7GameData.UnitAI.Result.Done, await guard.currentAI.PlayTurn(ai, guard));
		Assert.Same(home, guard.location);
	}

	[Fact]
	public void DefendsInPlaceWhenThereAreNoCitiesLeft() {
		var plan = DefenderAI.MakeAiDataForDefendAtRiskCity(Defender(), ai, int.MaxValue);
		Assert.Same(home, plan.destination);
	}
}
