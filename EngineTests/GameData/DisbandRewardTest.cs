using System.Linq;
using System.Threading.Tasks;
using C7Engine;
using C7GameData;
using EngineTests.Utils;
using Xunit;

namespace EngineTests.GameData;

// A unit disbanded in one of its owner's cities adds part of its cost to the
// city's production, unless the city builds a great wonder or an inflow.
public class DisbandRewardTest : IClassFixture<SaveGameFixture> {
	private readonly C7GameData.GameData gameData;
	private readonly Player player;
	private readonly City city;

	public DisbandRewardTest(SaveGameFixture fixture) {
		EngineStorage.animationsEnabled = false;
		// Engine message queue is static; parallelization is disabled repo-wide (XunitSettings.cs)
		EngineStorage.messagesToUI.Clear();
		gameData = fixture.saveGame.Clone().ToGameData(fixture.behaviors);
		EngineStorage.InitializeGameDataForTests(gameData);
		player = gameData.players.First(p => !p.isHuman && !p.isBarbarians);
		Tile site = gameData.map.tiles.First(t => t.IsLand() && t.unitsOnTile.Count == 0 && t.cityAtTile == null);
		city = CityInteractions.BuildCity(site, player, "Test");
	}

	private async Task<int> ShieldsFromDisbanding(IProducible production) {
		city.SetItemBeingProduced(production);
		city.SetStoredShields(0);
		UnitPrototype warrior = gameData.unitPrototypes.Find(u => u.name == "Warrior");
		await gameData.SpawnUnit(player, warrior, city.location).Disband();
		return city.shieldsStored;
	}

	[Fact]
	public async Task DisbandingInACityAddsShieldsToUnitsAndBuildings() {
		UnitPrototype warrior = gameData.unitPrototypes.Find(u => u.name == "Warrior");
		int reward = (int)(warrior.shieldCost * gameData.rules.ShieldRateForDisbanding);

		Assert.Equal(reward, await ShieldsFromDisbanding(warrior));
		Assert.Equal(reward, await ShieldsFromDisbanding(gameData.Buildings.Find(b => b.name == "Barracks")));
	}

	[Fact]
	public async Task GreatWondersAndInflowsGetNothingFromDisbanding() {
		Assert.Equal(0, await ShieldsFromDisbanding(gameData.Buildings.Find(b => b.IsGreatWonder())));
		Assert.Equal(0, await ShieldsFromDisbanding(gameData.Inflows.First()));
	}
}
