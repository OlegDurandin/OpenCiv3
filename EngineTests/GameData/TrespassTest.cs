using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using C7Engine;
using C7Engine.Pathing;
using C7GameData;
using EngineTests.Utils;
using Xunit;

namespace EngineTests.GameData;

// Troops in another civ's territory at peace, in a real generated game.
public class TrespassTest : IClassFixture<SaveGameFixture> {
	private readonly C7GameData.GameData gameData;
	private readonly Player host;
	private readonly Player guest;
	private readonly City hostCity;
	private readonly City guestCity;

	public TrespassTest(SaveGameFixture fixture) {
		gameData = fixture.saveGame.Clone().ToGameData(fixture.behaviors);
		EngineStorage.InitializeGameDataForTests(gameData);
		EngineStorage.messagesToUI.Clear();

		List<Player> ais = gameData.players.Where(p => !p.isHuman && !p.isBarbarians).ToList();
		host = ais[0];
		guest = ais[1];
		host.EnsureRelationshipExists(guest);

		Tile hostSite = gameData.map.tiles.First(t => IsFreeLand(t) && t.neighbors.Values.All(n => n != Tile.NONE && n.IsLand()));
		hostCity = CityInteractions.BuildCity(hostSite, host, "Host Town");
		Tile guestSite = gameData.map.tiles.First(t => IsFreeLand(t) && t.DistanceTo(hostSite) >= 10 && t.continent == hostSite.continent);
		guestCity = CityInteractions.BuildCity(guestSite, guest, "Guest Town");
	}

	private bool IsFreeLand(Tile t) => t.IsLand() && t.IsAllowCities() && t.cityAtTile == null && t.unitsOnTile.Count == 0
		&& t.OwningPlayer() == null;

	private Tile HostLand() => hostCity.location.neighbors.Values.First(t => t.IsLand() && t.OwningPlayer() == host && t.unitsOnTile.Count == 0);

	private MapUnit Spawn(Player owner, string name, Tile tile) {
		return gameData.SpawnUnit(owner, gameData.unitPrototypes.Find(p => p.name == name), tile);
	}

	[Fact]
	public void MilitaryUnitsAtPeaceWithoutARightOfPassageTrespass() {
		MapUnit spearman = Spawn(guest, "Spearman", HostLand());
		Spawn(guest, "Worker", HostLand());

		Assert.Equal(new[] { spearman }, Trespass.Trespassers(host, guest));
		Assert.Empty(Trespass.Trespassers(guest, host));
	}

	[Fact]
	public void ARightOfPassageOrAWarMakesNoTrespassers() {
		Spawn(guest, "Spearman", HostLand());
		TradeOffer passage = new() { rightOfPassage = true };
		host.ExecuteDeal(gameData, guest, passage, passage);
		Assert.Empty(Trespass.Trespassers(host, guest));

		guest.DeclareWarOn(host, gameData.turn);
		Assert.Empty(Trespass.Trespassers(host, guest));
	}

	[Fact]
	public void WithdrawnUnitsLandOutsideTheTerritory() {
		Tile tile = HostLand();
		MapUnit spearman = Spawn(guest, "Spearman", tile);
		MapUnit archer = Spawn(guest, "Archer", tile);

		Trespass.Answer(gameData, host, guest, withdraw: true);

		Assert.Empty(Trespass.Trespassers(host, guest));
		foreach (MapUnit u in new[] { spearman, archer }) {
			Assert.NotEqual(host, u.location.OwningPlayer());
			Assert.True(u.location.IsLand());
			Assert.Contains(u, u.location.unitsOnTile);
			Assert.DoesNotContain(u, tile.unitsOnTile);
		}
		Assert.True(PlayerRelationship.AtPeace(host, guest));
	}

	[Fact]
	public void RefusingToWithdrawMeansWar() {
		Spawn(guest, "Spearman", HostLand());

		Trespass.Answer(gameData, host, guest, withdraw: false);

		Assert.True(PlayerRelationship.AtWar(host, guest));
		Assert.Contains(EngineStorage.messagesToUI, m => m is MsgWarDeclarationNotification w && w.aggressor == guest);
	}

	[Fact]
	public void AnAIAskedToLeaveCanWithdrawOrEscalate() {
		var report = guest.playerRelationships[host.id];
		report.attitudeMemory = -30;
		Assert.True(Trespass.AskAIToLeave(gameData, host, guest));
		Assert.Equal(-30, report.attitudeMemory);
		MapUnit spearman = Spawn(guest, "Spearman", HostLand());
		Assert.True(Trespass.AskAIToLeave(gameData, host, guest));
		Assert.NotEqual(host, spearman.location.OwningPlayer());
		Assert.Equal(-29, report.attitudeMemory);

		Spawn(guest, "Spearman", HostLand());
		guest.playerRelationships[host.id].attitudeMemory = 30;
		for (int i = 0; i < 5; i++) {
			Spawn(guest, "Swordsman", guestCity.location);
		}
		Assert.False(Trespass.AskAIToLeave(gameData, host, guest));
		Assert.True(PlayerRelationship.AtWar(host, guest));
	}

	private int PathLength(MapUnit unit, Tile destination) {
		return PathingAlgorithmChooser.GetAlgorithm(unit).PathFrom(unit.location, destination, unit).PathLength();
	}

	[Fact]
	public void AnAIKeepsItsTroopsOutOfLandItIsAtPeaceWith() {
		MapUnit spearman = Spawn(guest, "Spearman", guestCity.location);
		MapUnit worker = Spawn(guest, "Worker", guestCity.location);
		Tile inside = HostLand();

		Assert.Equal(0, PathLength(spearman, inside));
		Assert.True(PathLength(worker, inside) > 0);

		TradeOffer passage = new() { rightOfPassage = true };
		host.ExecuteDeal(gameData, guest, passage, passage);
		Assert.True(PathLength(spearman, inside) > 0);
	}

	[Fact]
	public void TroopsInLandTheyMayNotBeInCanWalkOut() {
		MapUnit spearman = Spawn(guest, "Spearman", HostLand());

		Assert.True(PathLength(spearman, guestCity.location) > 0);
	}

	[Fact]
	public async Task AnAIAsksAnotherToWithdraw() {
		MapUnit spearman = Spawn(guest, "Spearman", HostLand());

		await PlayerAI.MaybeAskTrespassersToLeave(host, gameData);

		Assert.NotEqual(host, spearman.location.OwningPlayer());
		Assert.Equal(gameData.turn, host.playerRelationships[guest.id].lastTrespassRequestTurn);
		Assert.True(PlayerRelationship.AtPeace(host, guest));
	}

	[Fact]
	public async Task HumanReceivesTheLocationAndTheTurnWaitsForTheirReply() {
		guest.isHuman = true;
		EngineStorage.pendingMessages.Clear();
		for (int warning = 0; warning < 2; warning++) {
			MapUnit unit = Spawn(guest, "Spearman", HostLand());
			EngineStorage.messagesToUI.Clear();
			Task waiting = PlayerAI.MaybeAskTrespassersToLeave(host, gameData);
			Assert.False(waiting.IsCompleted);
			var message = Assert.Single(EngineStorage.messagesToUI.OfType<MsgLeaveTerritoryDemand>());
			Assert.Equal(unit.location, message.location);
			Assert.Equal(warning > 0, message.repeated);
			new MsgLeaveTerritoryAnswer(true).send();
			EngineStorage.ProcessNextMessageToEngine();
			await waiting.WaitAsync(System.TimeSpan.FromSeconds(2));
			Assert.NotEqual(host, unit.location.OwningPlayer());
			gameData.turn += Trespass.TurnsBetweenRequests;
		}
	}

	[Fact]
	public async Task RepeatedIncursionsCountOnlyWhenAWarningIsActuallyIssued() {
		var relation = host.playerRelationships[guest.id];
		int original = relation.attitudeMemory;
		Spawn(guest, "Spearman", HostLand());
		await PlayerAI.MaybeAskTrespassersToLeave(host, gameData);
		Assert.Equal(original, relation.attitudeMemory);
		Spawn(guest, "Spearman", HostLand());
		gameData.turn += Trespass.TurnsBetweenRequests - 1;
		await PlayerAI.MaybeAskTrespassersToLeave(host, gameData);
		Assert.Equal(original, relation.attitudeMemory);
		Assert.Single(Trespass.Trespassers(host, guest));
		gameData.turn++;
		await PlayerAI.MaybeAskTrespassersToLeave(host, gameData);
		Assert.Equal(original + 1, relation.attitudeMemory);
		Assert.Empty(Trespass.Trespassers(host, guest));
		gameData.turn += Trade.DealDuration(gameData);
		Spawn(guest, "Spearman", HostLand());
		await PlayerAI.MaybeAskTrespassersToLeave(host, gameData);
		Assert.Equal(original + 1, relation.attitudeMemory);
	}

	[Fact]
	public async Task HiddenTroopsNeitherTriggerWarningsNorMoveWithVisibleTrespassers() {
		MapUnit hidden = Spawn(guest, "Spearman", HostLand());
		hidden.unitType.invisible = true;
		await PlayerAI.MaybeAskTrespassersToLeave(host, gameData);
		Assert.Equal(-1, host.playerRelationships[guest.id].lastTrespassRequestTurn);
		MapUnit visible = Spawn(guest, "Archer", HostLand());
		await PlayerAI.MaybeAskTrespassersToLeave(host, gameData);
		Assert.Equal(host, hidden.location.OwningPlayer());
		Assert.NotEqual(host, visible.location.OwningPlayer());
		Trespass.Withdraw(gameData, host, guest);
		Assert.NotEqual(host, hidden.location.OwningPlayer());
	}

	[Fact]
	public void LockedAlliesMustWithdrawEvenIfFuriousOrRefusing() {
		host.alliance = guest.alliance = new Alliance(1, "League");
		guest.playerRelationships[host.id].attitudeMemory = 30;
		Spawn(guest, "Swordsman", HostLand());
		Assert.True(Trespass.AskAIToLeave(gameData, host, guest));
		Spawn(guest, "Spearman", HostLand());
		Trespass.Answer(gameData, host, guest, withdraw: false);
		Assert.Empty(Trespass.Trespassers(host, guest));
		Assert.True(PlayerRelationship.AtPeace(guest, host));
	}

	[Fact]
	public void StaleWithdrawalDemandCannotStartAWar() {
		MapUnit unit = Spawn(guest, "Spearman", HostLand());
		TradeOffer passage = new() { rightOfPassage = true };
		host.ExecuteDeal(gameData, guest, passage, passage);
		Trespass.Answer(gameData, host, guest, withdraw: false);
		Assert.True(PlayerRelationship.AtPeace(guest, host));
		Assert.Equal(host, unit.location.OwningPlayer());
	}

	[Fact]
	public void PeaceSendsTroopsInTheEnemysLandHome() {
		guest.DeclareWarOn(host, gameData.turn);
		MapUnit spearman = Spawn(guest, "Spearman", HostLand());
		MapUnit worker = Spawn(guest, "Worker", HostLand());

		PlayerRelationship.SignPeaceAfterWar(host, guest, gameData);

		Assert.NotEqual(host, spearman.location.OwningPlayer());
		Assert.Equal(host, worker.location.OwningPlayer());
		Assert.Empty(Trespass.Trespassers(host, guest));
	}
}
