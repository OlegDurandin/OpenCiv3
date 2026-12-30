using System;
using System.Linq;
using C7Engine;
using C7Engine.AI;
using C7GameData;
using EngineTests.Utils;
using Xunit;

namespace EngineTests.AI;

// The AI's own offers of maps and contacts.
public class KnowledgeTradeAITest : IClassFixture<SaveGameFixture> {
	private readonly C7GameData.GameData game;
	private readonly Player us;
	private readonly Player them;
	private readonly Player stranger;
	private readonly int share;

	public KnowledgeTradeAITest(SaveGameFixture fixture) {
		game = fixture.saveGame.Clone().ToGameData(fixture.behaviors);
		EngineStorage.InitializeGameDataForTests(game);
		EngineStorage.messagesToUI.Clear();
		var ais = game.players.Where(p => !p.isHuman && !p.isBarbarians).ToList();
		(us, them, stranger) = (ais[0], ais[1], ais[2]);
		foreach (Player p in game.players) {
			p.playerRelationships.Clear();
			p.gold = 1000;
		}
		us.EnsureRelationshipExists(them);
		share = game.map.tiles.Count / 10;
	}

	private void Learn(Func<Tech, bool> flag, params Player[] players) {
		foreach (Player p in players) p.knownTechs.Add(game.techs.First(flag).id);
	}

	private void Explore(Player p, int from) =>
		p.tileKnowledge.AddTilesToKnown(game.map.tiles.Skip(from).Take(share).ToArray(), true);

	private void MakeHuman(Player p) {
		foreach (Player other in game.players) other.isHuman = other == p;
	}

	[Fact]
	public void MapPriceCountsNewSquaresAndExclusiveLandOnlyForHumanBuyers() {
		foreach (var p in game.players) p.tileKnowledge.knownTiles.Clear();
		var water = game.map.tiles.Where(t => t.IsWater()).Take(32).ToArray();
		var land = game.map.tiles.Where(t => t.IsLand()).Take(8).ToArray();
		us.tileKnowledge.knownTiles.UnionWith(water);
		int Price() => Trade.MapValue(game, us, them, false);
		Assert.Equal(2, Price());
		them.tileKnowledge.knownTiles.Add(water[0]);
		Assert.Equal(1, Price());
		them.tileKnowledge.knownTiles.UnionWith(water);
		Assert.Equal(0, Price());
		us.tileKnowledge.knownTiles.UnionWith(land);
		Assert.Equal(2, Price());
		MakeHuman(them);
		Assert.Equal(6, Price());
		stranger.tileKnowledge.knownTiles.UnionWith(land);
		Assert.Equal(2, Price());
		Assert.Equal(0, Trade.MapValue(game, us, them, true));
	}

	[Fact]
	public void MapExchangeBalancesTheTwoChartsOnceBothKnowHow() {
		Explore(us, 0);
		Explore(them, share * 5);
		Assert.Null(KnowledgeTradeAI.Exchange(us, them, game));
		Learn(t => t.EnablesMapTrading, us, them);
		int difference = Trade.MapValue(game, us, them, false) - Trade.MapValue(game, them, us, false);
		(int ours, int theirs) = (us.gold, them.gold);

		KnowledgeTradeAI.TradeWithAIs(us, game);

		Assert.True(us.tileKnowledge.isTileKnown(game.map.tiles[share * 5]));
		Assert.True(them.tileKnowledge.isTileKnown(game.map.tiles[0]));
		Assert.Equal((ours + difference, theirs - difference), (us.gold, them.gold));
		// Nothing new is left to show.
		Assert.Null(KnowledgeTradeAI.Exchange(us, them, game));
	}

	[Fact]
	public void AFewNewSquaresAreNotWorthAConversation() {
		Learn(t => t.EnablesMapTrading, us, them);
		foreach (Player p in new[] { us, them })
			p.tileKnowledge.AddTilesToKnown(game.map.tiles.Skip(10).ToArray(), true);
		us.tileKnowledge.AddTilesToKnown(game.map.tiles.Take(10).ToArray(), true);
		Assert.Null(KnowledgeTradeAI.Exchange(us, them, game));
		Assert.Null(KnowledgeTradeAI.Exchange(them, us, game));
	}

	[Fact]
	public void AnIntroductionIsSoldForGoldAndOnlyOnce() {
		Learn(t => t.EnablesCommunicationTrading, us, them);
		us.EnsureRelationshipExists(stranger);

		KnowledgeTradeAI.TradeWithAIs(them, game);

		Assert.True(them.playerRelationships.ContainsKey(stranger.id));
		Assert.Equal(1000 - Trade.ContactValue(them), them.gold);
		Assert.Equal(1000 + Trade.ContactValue(them), us.gold);
		Assert.Null(KnowledgeTradeAI.Exchange(them, us, game));
	}

	[Fact]
	public void BuyOnlyAnAffordableChartedShrineContact() {
		Learn(t => t.EnablesCommunicationTrading, us, them);
		them.EnsureRelationshipExists(stranger);
		them.EnsureRelationshipExists(game.players.First(p => p.isHuman));
		var shrine = game.map.tiles.First(t => t.IsLand() && t.IsAllowCities() && !t.unitsOnTile.Any());
		CityInteractions.BuildCity(shrine, stranger, "Shrine");
		shrine.overlays.Add(game.terrainImprovements.Single(i => i.key == Tile.TileOverlays.VICTORY_LOCATION));
		game.victoryConditions.ReverseCaptureTheFlag = true;
		var carrier = game.SpawnUnit(us, game.unitPrototypes.First(u => u.name == "Warrior"), us.units.First().location);
		carrier.flagOrigin = new FlagOrigin("Relic", us.id, new C7GameData.Save.TileLocation(carrier.location));
		us.gold = 2 * Trade.ContactValue(us);
		us.tileKnowledge.knownTiles.Remove(shrine);
		Assert.Null(KnowledgeTradeAI.Exchange(us, them, game));
		us.tileKnowledge.knownTiles.Add(shrine);
		var offer = KnowledgeTradeAI.Exchange(us, them, game).Value;
		Assert.Same(stranger, Assert.Single(offer.want.contacts));
		Assert.Equal(Trade.ContactValue(us), offer.give.gold);
	}

	[Fact]
	public void WithoutGoldThereIsNoDeal() {
		Learn(t => t.EnablesCommunicationTrading, us, them);
		us.EnsureRelationshipExists(stranger);
		them.gold = 0;
		Assert.Null(KnowledgeTradeAI.Exchange(us, them, game));
	}

	[Fact]
	public void OurEnemiesGetNoIntroductionsAndOurTargetsNoMaps() {
		Learn(t => t.EnablesCommunicationTrading, us, them);
		us.EnsureRelationshipExists(stranger);
		us.DeclareWarOn(stranger, game.turn);
		Assert.Null(KnowledgeTradeAI.Exchange(us, them, game));

		Learn(t => t.EnablesMapTrading, us, them);
		Explore(us, 0);
		Explore(them, share * 5);
		Assert.NotNull(KnowledgeTradeAI.Exchange(us, them, game));
		us.DeclareWarOn(them, game.turn);
		Assert.Null(KnowledgeTradeAI.Exchange(us, them, game));
	}

	[Fact]
	public void AHumanIsAskedForTheSameSwapAndTheAiWouldAcceptItBack() {
		MakeHuman(them);
		Learn(t => t.EnablesMapTrading, us, them);
		Explore(us, 0);
		Explore(them, share * 5);

		var (want, give) = PlayerAI.ProposalFor(us, them, game).Value;

		Assert.True(want.worldMap && give.worldMap);
		Assert.True(us.WouldAcceptDealFrom(game, them, want, give));
		us.playerRelationships[them.id].lastProposalTurn = game.turn;
		Assert.Null(PlayerAI.ProposalFor(us, them, game));
	}
}
