using System.Collections.Generic;
using System.Linq;
using C7Engine;
using C7Engine.AI;
using C7GameData;
using C7GameData.Save;
using EngineTests.Utils;
using Xunit;

namespace EngineTests.GameData;

// Trading gold per turn, resources, maps and contacts in a real generated game.
public class TradeTest : IClassFixture<SaveGameFixture> {
	private readonly C7GameData.GameData gameData;
	private readonly Player seller;
	private readonly Player buyer;
	private readonly Player stranger;
	private readonly City sellerCapital;
	private readonly City buyerCapital;
	private readonly Resource wine;
	private readonly Resource silk;

	[Theory]
	[InlineData(40, Negotiation.Response.StrongRejection)]
	[InlineData(41, Negotiation.Response.NeutralRejection)]
	[InlineData(70, Negotiation.Response.NeutralRejection)]
	[InlineData(71, Negotiation.Response.WeakRejection)]
	[InlineData(80, Negotiation.Response.Accept)]
	public void ReplyAndAcceptanceUseTheSameStrictThresholds(int bid, Negotiation.Response expected) {
		seller.gold = buyer.gold = 100;
		var give = new TradeOffer { gold = bid };
		var ask = new TradeOffer { gold = 80 };
		Assert.Equal(expected, Negotiation.Evaluate(gameData, seller, buyer, give, ask));
		Assert.Equal(expected == Negotiation.Response.Accept, seller.WouldAcceptDealFrom(gameData, buyer, give, ask));
	}

	[Fact]
	public void MissingContactOnEitherSideRejectsTheEntireDraftBeforePayment() {
		GiveSources(sellerCapital, wine, 2);
		buyer.gold = 100;
		int before = seller.gold;
		var price = new TradeOffer { gold = 50 };
		var goods = new TradeOffer { resources = { wine } };
		seller.playerRelationships.Remove(buyer.id);
		Assert.False(buyer.WouldAcceptDealFrom(gameData, seller, goods, price));
		buyer.ExecuteDeal(gameData, seller, goods, price);
		Assert.Equal(100, buyer.gold);
		Assert.Equal(before, seller.gold);
		Assert.Contains(wine, Trade.ResourcesFor(gameData, seller, buyer));
	}

	[Fact]
	public void InvalidSuppliesAndExcludedRivalsCannotCollectCash() {
		GiveSources(sellerCapital, wine, 2);
		buyer.gold = 100;
		var price = new TradeOffer { gold = 50 };
		var goods = new TradeOffer { resources = { wine, wine } };
		buyer.ExecuteDeal(gameData, seller, goods, price);
		Assert.Equal(100, buyer.gold);
		goods.resources.RemoveAt(1);
		seller.isIncludedInGame = false;
		buyer.ExecuteDeal(gameData, seller, goods, price);
		Assert.Equal(100, buyer.gold);
		Assert.False(seller.WouldAcceptDealFrom(gameData, buyer, price, goods));
	}

	[Fact]
	public void LargeInstallmentsDoNotTurnIntoNegativePrices() {
		var deal = new TradeOffer { goldPerTurn = int.MaxValue, gold = 10, resources = { wine } };
		Assert.Equal(int.MaxValue, deal.GoldEquivalentFor(gameData, buyer, seller));
	}

	[Fact]
	public void ScenarioRestrictionPreventsAnOtherwiseLegalTechnologyTrade() {
		var tech = gameData.techs.First(t => !t.Prerequisites.Any() && t.EraCivilopediaName == "ERAS_Ancient_Times");
		seller.knownTechs.Add(tech.id);
		buyer.knownTechs.Remove(tech.id);
		Assert.True(Trade.CanTransferTech(seller, buyer, tech));
		tech.CannotBeTraded = true;
		Assert.False(Trade.CanTransferTech(seller, buyer, tech));
	}

	[Theory]
	[InlineData(true)]
	[InlineData(false)]
	public void ProhibitedTechRejectsEntireDealInEitherDirection(bool sellerInitiates) {
		var tech = gameData.techs.First(t => !t.Prerequisites.Any() && t.EraCivilopediaName == "ERAS_Ancient_Times");
		seller.knownTechs.Add(tech.id);
		buyer.knownTechs.Remove(tech.id);
		TradeOffer knowledge = new() { techs = { tech } };
		TradeOffer payment = new() { gold = 20 };
		buyer.gold = 100;
		int before = seller.gold;
		tech.CannotBeTraded = true;
		Assert.Null(Negotiation.CounterOffer(gameData, seller, buyer, payment, knowledge));
		Assert.Null(Negotiation.CounterOffer(gameData, buyer, seller, knowledge, payment));
		Assert.Null(Negotiation.WhatDoYouWant(gameData, seller, buyer, knowledge));
		Assert.Null(Negotiation.WhatWillYouGive(gameData, buyer, seller, knowledge));
		if (sellerInitiates) seller.ExecuteDeal(gameData, buyer, payment, knowledge);
		else buyer.ExecuteDeal(gameData, seller, knowledge, payment);
		Assert.Equal(100, buyer.gold);
		Assert.Equal(before, seller.gold);
		Assert.False(buyer.HasTech(tech.id));
		tech.CannotBeTraded = false;
		buyer.ExecuteDeal(gameData, seller, knowledge, payment);
		Assert.True(buyer.HasTech(tech.id));
		Assert.Equal(80, buyer.gold);
		buyer.ExecuteDeal(gameData, seller, knowledge, payment);
		Assert.Equal(80, buyer.gold);
	}

	public TradeTest(SaveGameFixture fixture) {
		gameData = fixture.saveGame.Clone().ToGameData(fixture.behaviors);
		EngineStorage.InitializeGameDataForTests(gameData);
		EngineStorage.messagesToUI.Clear();

		List<Player> ais = gameData.players.Where(p => !p.isHuman && !p.isBarbarians).ToList();
		seller = ais[0];
		buyer = ais[1];
		stranger = ais[2];
		seller.EnsureRelationshipExists(buyer);
		seller.EnsureRelationshipExists(stranger);

		List<Resource> luxuries = gameData.Resources.Where(r => r.Category == ResourceCategory.LUXURY && r.Prerequisite == null).ToList();
		wine = luxuries[0];
		silk = luxuries[1];

		(sellerCapital, buyerCapital) = TwoCitiesWithARoad();
	}

	// Two capitals four squares apart, with a road between them.
	private (City, City) TwoCitiesWithARoad() {
		TerrainImprovement road = gameData.terrainImprovements.Find(t => t.key == Tile.TileOverlays.ROAD);
		foreach (Tile a in gameData.map.tiles.Where(IsFreeLand)) {
			foreach (Tile b in gameData.map.tiles.Where(t => IsFreeLand(t) && t.DistanceTo(a) == 4)) {
				List<Tile> path = LandPath(a, b);
				if (path == null) {
					continue;
				}
				City first = CityInteractions.BuildCity(a, seller, "Seller Town");
				City second = CityInteractions.BuildCity(b, buyer, "Buyer Town");
				foreach (Tile t in path) {
					t.overlays.Add(road);
				}
				gameData.InvalidateCachedTradeNetwork();
				return (first, second);
			}
		}
		throw new System.Exception("No room for two cities");
	}

	private bool IsFreeLand(Tile t) => t.IsLand() && t.IsAllowCities() && t.cityAtTile == null && t.unitsOnTile.Count == 0;

	private static List<Tile> LandPath(Tile from, Tile to) {
		List<Tile> path = new() { from };
		Tile current = from;
		while (current != to) {
			Tile next = current.neighbors.Values.Where(t => t != Tile.NONE && t.IsLand())
				.OrderBy(t => t.DistanceTo(to)).FirstOrDefault();
			if (next == null || next.DistanceTo(to) >= current.DistanceTo(to)) {
				return null;
			}
			path.Add(next);
			current = next;
		}
		return path;
	}

	// Puts the resource under the city and on a roaded square next to it.
	private void GiveSources(City city, Resource resource, int count, int skip = 0) {
		List<Tile> squares = new() { city.location };
		squares.AddRange(city.location.neighbors.Values.Where(t => t != Tile.NONE && t.IsLand() && t.cityAtTile == null));
		TerrainImprovement road = gameData.terrainImprovements.Find(t => t.key == Tile.TileOverlays.ROAD);
		foreach (Tile t in squares.Skip(skip).Take(count)) {
			t.Resource = resource;
			t.owningCity = city;
			t.overlays.Add(road);
		}
		gameData.InvalidateCachedTradeNetwork();
	}

	private bool Has(City city, Resource resource) {
		return gameData.GetTradeNetwork().GetResourcesAvailableToCity(city.owner, city).ContainsKey(resource);
	}

	private void Sell(Resource resource) {
		TradeOffer goods = new();
		goods.resources.Add(resource);
		buyer.ExecuteDeal(gameData, seller, goods, new TradeOffer());
	}

	private void KnowTech(Player p, System.Func<Tech, bool> flag) {
		p.knownTechs.Add(gameData.techs.First(flag).id);
	}

	[Fact]
	public void AContactTakesPrecedenceOverResourcesAndGoldForTribute() {
		GiveSources(sellerCapital, wine, 2);
		KnowTech(seller, t => t.EnablesCommunicationTrading);
		KnowTech(buyer, t => t.EnablesCommunicationTrading);
		seller.gold = 300;
		var demand = Tribute.BuildDemand(gameData, buyer, seller);
		Assert.Equal(stranger, Assert.Single(demand.contacts));
		Assert.Empty(demand.resources);
		Assert.Null(demand.gold);
		Tribute.Pay(gameData, buyer, seller, demand);
		Assert.True(buyer.playerRelationships.ContainsKey(stranger.id));
		Assert.Equal(300, seller.gold);
	}

	[Fact]
	public void TributeCanSecureASurplusLuxuryWithoutMakingItAGift() {
		GiveSources(sellerCapital, wine, 2);
		Assert.False(Has(buyerCapital, wine));
		var demand = Tribute.BuildDemand(gameData, buyer, seller);
		Assert.Equal(wine, Assert.Single(demand.resources));
		Assert.Empty(demand.techs);
		Assert.Null(demand.gold);
		Tribute.Pay(gameData, buyer, seller, demand);
		Assert.True(Has(buyerCapital, wine));
		Assert.Equal(0, buyer.playerRelationships[seller.id].giftGold);
		Assert.False(Tribute.CanDemand(gameData, buyer, seller));
	}

	[Fact]
	public void AMapAndGoldDemandMustRemainPayableAsAWhole() {
		KnowTech(seller, t => t.EnablesMapTrading);
		buyer.knownTechs.UnionWith(seller.knownTechs);
		gameData.UpdateTileOwners();
		seller.tileKnowledge.AddTileToKnown(sellerCapital.location, true);
		seller.gold = 100;
		var demand = Tribute.BuildDemand(gameData, buyer, seller);
		Assert.True(demand.territoryMap);
		Assert.False(demand.worldMap);
		int price = Trade.MapValue(gameData, seller, buyer, true);
		int gap = 20 - price;
		Assert.Equal(gap + (100 - gap) / 20, demand.gold);
		// The information has already reached the buyer through another deal.
		buyer.ExecuteDeal(gameData, seller, new() { territoryMap = true }, new());
		Tribute.Pay(gameData, buyer, seller, demand);
		Assert.Equal(100, seller.gold);
	}

	[Fact]
	public void ASurplusLuxuryIsForSale() {
		GiveSources(sellerCapital, wine, 2);

		Assert.Contains(wine, Trade.ResourcesFor(gameData, seller, buyer));
		Assert.Empty(Trade.ResourcesFor(gameData, buyer, seller));
	}

	[Fact]
	public void AnAIProposesASpareLuxuryForGold() {
		GiveSources(sellerCapital, wine, 2);
		buyer.gold = 1000;

		var proposal = PlayerAI.ProposalFor(seller, buyer, gameData).Value;

		Assert.Equal(new[] { wine }, proposal.aiGives.resources);
		Assert.Equal(proposal.aiGives.GoldEquivalentFor(gameData, buyer, seller), proposal.aiWants.gold);
		Assert.True(seller.WouldAcceptDealFrom(gameData, buyer, proposal.aiWants, proposal.aiGives));
	}

	[Fact]
	public void AnAIProposesToSwapLuxuries() {
		GiveSources(sellerCapital, wine, 2);
		GiveSources(buyerCapital, silk, 2);
		buyer.gold = 1000;

		var proposal = PlayerAI.ProposalFor(seller, buyer, gameData).Value;

		Assert.Equal(new[] { wine }, proposal.aiGives.resources);
		Assert.Equal(new[] { silk }, proposal.aiWants.resources);
		Assert.True(seller.WouldAcceptDealFrom(gameData, buyer, proposal.aiWants, proposal.aiGives));
	}

	[Fact]
	public void AnAngryAIProposesNoTrade() {
		GiveSources(sellerCapital, wine, 2);
		buyer.gold = 1000;
		seller.playerRelationships[buyer.id].attitudeMemory = 20;

		Assert.Null(PlayerAI.ProposalFor(seller, buyer, gameData));
	}

	[Fact]
	public void AskedWhatItWouldGiveTheAIOffersWhatItWouldAccept() {
		GiveSources(sellerCapital, wine, 2);
		seller.gold = 1000;
		buyer.gold = 300;
		TradeOffer humanGives = new() { gold = 300 };

		TradeOffer counter = Negotiation.WhatWillYouGive(gameData, seller, buyer, humanGives);

		Assert.Contains(wine, counter.resources);
		Assert.True(counter.GoldEquivalentFor(gameData, buyer, seller) <= 300);
		Assert.True(counter.GoldEquivalentFor(gameData, buyer, seller) >= 290);
		Assert.True(seller.WouldAcceptDealFrom(gameData, buyer, humanGives, counter));
	}

	[Fact]
	public void MixedQuoteCombinesTheChartAdvanceAndShipmentWithoutChangingTheDraft() {
		GiveSources(sellerCapital, wine, 2);
		KnowTech(seller, t => t.EnablesMapTrading);
		KnowTech(buyer, t => t.EnablesMapTrading);
		var tech = gameData.techs.First(t => !t.Prerequisites.Any() && !t.CannotBeTraded
			&& t.EraCivilopediaName == "ERAS_Ancient_Times" && !t.EnablesMapTrading
			&& !EconomicAI.WithholdTech(seller, buyer, t, gameData));
		seller.knownTechs.Add(tech.id);
		buyer.knownTechs.Remove(tech.id);
		buyer.taxRate = 10;
		buyer.scienceRate = buyer.luxuryRate = 0;
		buyer.gold = 2000;
		var goods = new TradeOffer { techs = { tech }, resources = { wine }, worldMap = true };
		var payment = new TradeOffer { gold = 1, goldPerTurn = 1 };
		int map = Trade.MapValue(gameData, seller, buyer, false);
		Assert.True(map > 0);
		int price = Trade.TechnologyValue(gameData, tech, buyer) + Trade.ResourceValue(gameData, wine, buyer) + map;
		var quote = Negotiation.CounterOffer(gameData, seller, buyer, payment, goods).Value;
		Assert.Equal(price - 18, quote.otherGives.gold);
		Assert.Equal(1, quote.otherGives.goldPerTurn);
		Assert.True(seller.WouldAcceptDealFrom(gameData, buyer, quote.otherGives, quote.aiGives));
		quote.otherGives.gold--;
		Assert.False(seller.WouldAcceptDealFrom(gameData, buyer, quote.otherGives, quote.aiGives));
		Assert.Equal(1, payment.gold);
		Assert.False(buyer.HasTech(tech.id));
		Assert.False(Has(buyerCapital, wine));
		Assert.Equal(map, Trade.MapValue(gameData, seller, buyer, false));
	}

	[Fact]
	public void CounterPricesTheExistingItemsWithoutChangingTheDraft() {
		GiveSources(sellerCapital, wine, 2);
		buyer.gold = 500;
		TradeOffer bid = new() { gold = 5 };
		TradeOffer ask = new() { resources = { wine }, gold = 10 };

		var quote = Negotiation.CounterOffer(gameData, seller, buyer, bid, ask).Value;

		Assert.Equal(ask.GoldEquivalentFor(gameData, buyer, seller) - 10, quote.otherGives.gold);
		Assert.Null(quote.aiGives.gold);
		Assert.Contains(wine, quote.aiGives.resources);
		Assert.True(seller.WouldAcceptDealFrom(gameData, buyer, quote.otherGives, quote.aiGives));
		quote.aiGives.resources.Clear();
		Assert.Contains(wine, ask.resources);
		Assert.Equal(10, ask.gold);
		Assert.Equal(5, bid.gold);
		Assert.Equal(500, buyer.gold);
	}

	[Fact]
	public void CounterCannotPromiseUntrustedCreditOrAnUnaffordablePrice() {
		buyer.gold = 0;
		buyer.dealsBroken = 1;
		seller.gold = 100;
		// A map changes hands at once, unlike an ongoing delivery of wine.
		buyer.scienceRate = 0;
		buyer.taxRate = 10;
		Assert.True(Trade.MaxGoldPerTurn(buyer) >= 2);
		TradeOffer credit = new() { goldPerTurn = 2 };
		TradeOffer goods = new() { territoryMap = true };
		Assert.Null(Negotiation.WhatWillYouGive(gameData, seller, buyer, credit));
		Assert.Null(Negotiation.CounterOffer(gameData, seller, buyer, credit, goods));
		Assert.Null(Negotiation.CounterOffer(gameData, seller, buyer, new(), goods));
	}

	[Fact]
	public void InstallmentsReduceCashInsteadOfOverchargingTheBuyer() {
		seller.knownTechs.UnionWith(buyer.knownTechs);
		GiveSources(sellerCapital, wine, 2);
		buyer.taxRate = 10;
		buyer.scienceRate = buyer.luxuryRate = 0;
		var goods = new TradeOffer { resources = { wine } };
		int value = goods.GoldEquivalentFor(gameData, buyer, seller);
		buyer.gold = value - 1;
		var ask = Negotiation.WhatDoYouWant(gameData, seller, buyer, goods);
		var quote = Negotiation.CounterOffer(gameData, seller, buyer, new(), goods).Value;
		Assert.Equal(1, ask.goldPerTurn);
		Assert.Equal(value - 18, ask.gold);
		Assert.Equal(quote.otherGives.gold, ask.gold);
		Assert.Equal(value, ask.GoldEquivalentFor(gameData, seller, buyer));
		Assert.Equal(value - 1, buyer.gold);
	}

	[Fact]
	public void AStaleShipmentCannotCollectCashOrStartTheOtherDelivery() {
		GiveSources(sellerCapital, wine, 2);
		GiveSources(buyerCapital, silk, 2);
		buyer.gold = 100;
		var goods = new TradeOffer { resources = { wine } };
		var payment = new TradeOffer { gold = 70, resources = { silk } };
		Assert.True(Trade.ValidDraft(gameData, buyer, payment, seller, goods));
		GiveSources(buyerCapital, wine, 1, skip: 2);
		Assert.Contains(silk, Trade.ResourcesFor(gameData, buyer, seller));
		Assert.DoesNotContain(wine, Trade.ResourcesFor(gameData, seller, buyer));
		var before = (buyer.gold, seller.gold, buyer.playerRelationships[seller.id].multiTurnDeals.Count,
			seller.playerRelationships[buyer.id].multiTurnDeals.Count);
		buyer.ExecuteDeal(gameData, seller, goods, payment);
		Assert.Equal(before, (buyer.gold, seller.gold, buyer.playerRelationships[seller.id].multiTurnDeals.Count,
			seller.playerRelationships[buyer.id].multiTurnDeals.Count));
		Assert.False(Has(sellerCapital, silk));
	}

	[Fact]
	public void AskedWhatItWantsTheAIAsksForEnough() {
		// Isolate the resource counteroffer. An equally priced starting tech
		// would otherwise be considered first and cover the entire price.
		seller.knownTechs.UnionWith(buyer.knownTechs);
		GiveSources(sellerCapital, wine, 2);
		GiveSources(buyerCapital, silk, 2);
		buyer.gold = 1000;
		TradeOffer aiGives = new() { resources = { wine } };

		TradeOffer counter = Negotiation.WhatDoYouWant(gameData, seller, buyer, aiGives);

		Assert.Contains(silk, counter.resources);
		Assert.True(seller.WouldAcceptDealFrom(gameData, buyer, counter, aiGives));
	}

	[Fact]
	public void ABrokeCivHasNothingThatWouldBeEnough() {
		GiveSources(sellerCapital, wine, 2);
		buyer.gold = 0;

		Assert.Null(Negotiation.WhatDoYouWant(gameData, seller, buyer, new TradeOffer { gold = 5000 }));
	}

	// The buyer, made human, bought the seller's wine for gold 20 turns ago.
	private void ADealWithAHumanRunsOut() {
		buyer.isHuman = true;
		GiveSources(sellerCapital, wine, 2);
		buyer.gold = 1000;
		buyer.ExecuteDeal(gameData, seller, new TradeOffer { resources = { wine } }, new TradeOffer { gold = 100 });
		gameData.turn = 20;
		Trade.ExpireDeals(gameData);
	}

	[Fact]
	public void TheHumanIsToldWhenADealRunsOut() {
		ADealWithAHumanRunsOut();

		MsgDealsEnded notice = EngineStorage.messagesToUI.OfType<MsgDealsEnded>().Single();
		Assert.Equal(buyer, notice.humanPlayer);
		Assert.Equal(seller, notice.partner);
		MultiTurnDeal deal = Assert.Single(notice.deals);
		Assert.Equal(wine.Key, deal.resourcePerTurn);
		Assert.Equal(DealDetails.Inbound, deal.dealDetails);
	}

	[Fact]
	public void TheAIOffersToRenewADealThatRanOut() {
		ADealWithAHumanRunsOut();
		Assert.False(Has(buyerCapital, wine));

		var renewal = Trade.RenewalFor(gameData, seller, buyer).Value;

		Assert.Equal(new[] { wine }, renewal.aiGives.resources);
		Assert.False(renewal.aiWants.IsEmpty());
		Assert.True(seller.WouldAcceptDealFrom(gameData, buyer, renewal.aiWants, renewal.aiGives));
		Assert.Null(Trade.RenewalFor(gameData, seller, buyer));
	}

	[Fact]
	public void WithoutRenegotiationABarterRunsOnButASaleForCashEnds() {
		buyer.isHuman = true;
		GiveSources(sellerCapital, wine, 2);
		GiveSources(buyerCapital, silk, 2);
		buyer.gold = 1000;
		buyer.ExecuteDeal(gameData, seller, new TradeOffer { resources = { wine } }, new TradeOffer { resources = { silk } });
		gameData.turn = Trade.DealDuration(gameData);
		C7Settings.SetBool(C7Settings.Orders.SectionName, C7Settings.Orders.RenegotiateDeals, false);
		try {
			Trade.ExpireDeals(gameData);
			Assert.True(Has(buyerCapital, wine));
			Assert.True(Has(sellerCapital, silk));
			Assert.Empty(EngineStorage.messagesToUI.OfType<MsgDealsEnded>());
			foreach (var (a, b) in new[] { (buyer, seller), (seller, buyer) }) {
				var supplies = a.playerRelationships[b.id].multiTurnDeals.Where(d => d.supplyId != 0).ToList();
				Assert.Equal(2, supplies.Count);
				Assert.All(supplies, d => Assert.Equal(Trade.DealDuration(gameData), d.TurnsRemaining(gameData.turn)));
			}
			// A separate luxury for cash on the same turn as the barter's
			// new term. The buyer already receives wine under that barter.
			var extra = gameData.Resources.First(r => r.Category == ResourceCategory.LUXURY
				&& r.Prerequisite == null && r != wine && r != silk);
			GiveSources(sellerCapital, extra, 2, skip: 2);
			buyer.ExecuteDeal(gameData, seller, new TradeOffer { resources = { extra } }, new TradeOffer { gold = 100 });
			Assert.True(Has(buyerCapital, extra));
			gameData.turn += Trade.DealDuration(gameData);
			Trade.ExpireDeals(gameData);
			Assert.Equal(extra.Key, Assert.Single(EngineStorage.messagesToUI.OfType<MsgDealsEnded>().Single().deals).resourcePerTurn);
			Assert.True(Has(buyerCapital, wine));
			Assert.False(Has(buyerCapital, extra));
			Assert.Equal(2, buyer.playerRelationships[seller.id].multiTurnDeals.Count(d => d.supplyId != 0));
		} finally {
			C7Settings.SetBool(C7Settings.Orders.SectionName, C7Settings.Orders.RenegotiateDeals, true);
		}
	}

	private void TwoIndependentSalesExpire() {
		buyer.isHuman = true;
		GiveSources(sellerCapital, wine, 2);
		GiveSources(buyerCapital, silk, 2);
		buyer.gold = seller.gold = 1000;
		buyer.ExecuteDeal(gameData, seller, new TradeOffer { resources = { wine } }, new TradeOffer { gold = 100 });
		seller.ExecuteDeal(gameData, buyer, new TradeOffer { resources = { silk } }, new TradeOffer { gold = 100 });
		gameData.turn = Trade.DealDuration(gameData);
		Trade.ExpireDeals(gameData);
	}

	[Fact]
	public void IndependentSalesAreReviewedOneAtATimeEvenAcrossASave() {
		TwoIndependentSalesExpire();
		var first = Trade.RenewalFor(gameData, seller, buyer).Value;
		Assert.Equal(new[] { wine }, first.aiGives.resources);
		Assert.Null(Trade.RenewalFor(gameData, seller, buyer));
		Assert.Null(PlayerAI.ProposalFor(seller, buyer, gameData));
		var saved = SaveGame.FromGameData(gameData).Clone();
		var relationship = saved.Players.Single(p => p.id == seller.id).playerRelationships[buyer.id.ToString()];
		Assert.Equal(gameData.turn, relationship.lastRenewalTurn);
		Assert.Equal(silk.Key, Assert.Single(relationship.dealsToRenew).resourcePerTurn);
		gameData.turn++;
		var second = Trade.RenewalFor(gameData, seller, buyer).Value;
		Assert.Equal(new[] { silk }, second.aiWants.resources);
		Assert.False(second.aiGives.IsEmpty());
		Assert.True(seller.WouldAcceptDealFrom(gameData, buyer, second.aiWants, second.aiGives));
		Assert.False(Has(sellerCapital, silk));
	}

	[Fact]
	public void AnUnrelatedDebtIsNotRenewedAsPaymentForWine() {
		PlayerRelationship.RegisterMultiTurnDeal(buyer, seller, new MultiTurnDeal(
			DealType.Gold, DealSubType.GoldPerTurn, DealDetails.Outbound, 1));
		ADealWithAHumanRunsOut();
		var renewal = Trade.RenewalFor(gameData, seller, buyer).Value;
		Assert.Equal(new[] { wine }, renewal.aiGives.resources);
		Assert.Null(renewal.aiWants.goldPerTurn);
		Assert.Empty(seller.playerRelationships[buyer.id].dealsToRenew);
	}

	[Fact]
	public void NewCreditRiskStopsRenewalOfHumanExports() {
		TwoIndependentSalesExpire();
		Assert.NotNull(Trade.RenewalFor(gameData, seller, buyer));
		Reputation.OnWordBroken(buyer, "test", seller);
		gameData.turn++;
		Assert.Null(Trade.RenewalFor(gameData, seller, buyer));
		Assert.Empty(seller.playerRelationships[buyer.id].dealsToRenew);
	}

	[Fact]
	public void WarClearsPendingReviewsImmediately() {
		TwoIndependentSalesExpire();
		buyer.DeclareWarOn(seller, gameData.turn);
		Assert.Empty(seller.playerRelationships[buyer.id].dealsToRenew);
	}

	[Fact]
	public void AnExpiredPassageAgreementStaysOnBothSidesUntilCancelled() {
		PlayerRelationship.RegisterMultiTurnDeal(seller, buyer, new MultiTurnDeal(
			DealType.DiplomaticAgreement, DealSubType.RightOfPassage, DealDetails.Exchange));
		ADealWithAHumanRunsOut();
		Assert.Single(Treaties.AgreementsBetween(buyer, seller));
		Assert.Single(Treaties.AgreementsBetween(seller, buyer));
		Assert.Single(seller.playerRelationships[buyer.id].dealsToRenew);
	}

	[Fact]
	public void AFuriousAIRenewsNothing() {
		ADealWithAHumanRunsOut();
		seller.playerRelationships[buyer.id].attitudeMemory = 30;

		Assert.Null(Trade.RenewalFor(gameData, seller, buyer));
	}

	[Fact]
	public void TheLastSourceIsNotForSale() {
		GiveSources(sellerCapital, wine, 1);

		Assert.Empty(Trade.ResourcesFor(gameData, seller, buyer));
	}

	[Fact]
	public void NothingIsForSaleWithoutATradeRoute() {
		GiveSources(sellerCapital, wine, 2);
		foreach (Tile t in gameData.map.tiles.Where(t => t.HasRoad() && t.cityAtTile == null)) {
			t.overlays.Remove(t.overlays.ImprovementAtLayer(TerrainImprovement.Layer.Roads));
		}
		gameData.InvalidateCachedTradeNetwork();

		Assert.Empty(Trade.ResourcesFor(gameData, seller, buyer));
	}

	[Fact]
	public void ABoughtLuxuryReachesTheBuyerForTheLengthOfTheDeal() {
		GiveSources(sellerCapital, wine, 2);

		Sell(wine);

		Assert.True(Has(buyerCapital, wine));
		Assert.True(Has(sellerCapital, wine));
		Assert.Empty(Trade.ResourcesFor(gameData, seller, buyer));

		gameData.turn += Trade.DealDuration(gameData) - 1;
		Trade.ExpireDeals(gameData);
		Assert.True(Has(buyerCapital, wine));

		gameData.turn += 1;
		Trade.ExpireDeals(gameData);
		Assert.False(Has(buyerCapital, wine));
		Assert.True(PlayerRelationship.AtPeace(seller, buyer));
	}

	[Fact]
	public void SeveredRouteStopsGoodsAndLinkedPaymentsOnlyAtSettlement() {
		GiveSources(sellerCapital, wine, 2);
		var goods = new TradeOffer { resources = { wine } };
		buyer.ExecuteDeal(gameData, seller, goods, new TradeOffer { goldPerTurn = 2 });
		buyer.ExecuteDeal(gameData, seller, new(), new TradeOffer { goldPerTurn = 3 });
		Assert.True(Has(buyerCapital, wine));
		var roads = gameData.map.tiles.Where(t => t.HasRoad() && !t.HasCity()).ToList();
		foreach (var tile in roads) tile.overlays.Remove(tile.overlays.ImprovementAtLayer(TerrainImprovement.Layer.Roads));
		gameData.InvalidateCachedTradeNetwork();
		Assert.False(Has(buyerCapital, wine));
		Assert.Null(Negotiation.CounterOffer(gameData, seller, buyer, new(), goods));
		Trade.EndInterruptedSupplies(gameData);
		Assert.Equal(3, buyer.AggregateFlows().toOtherCivs);
		Assert.Equal(3, seller.AggregateFlows().fromOtherCivs);
		Assert.True(PlayerRelationship.AtPeace(seller, buyer));
		Assert.Equal(0, seller.dealsBroken);
		var road = gameData.terrainImprovements.Find(t => t.key == Tile.TileOverlays.ROAD);
		foreach (var tile in roads) tile.overlays.Add(road);
		gameData.InvalidateCachedTradeNetwork();
		Assert.False(Has(buyerCapital, wine));
		Assert.Contains(wine, Trade.ResourcesFor(gameData, seller, buyer));
	}

	[Fact]
	public void RepairBeforeSettlementKeepsTheOriginalShipmentAndPayment() {
		GiveSources(sellerCapital, wine, 2);
		buyer.ExecuteDeal(gameData, seller, new() { resources = { wine } }, new() { goldPerTurn = 2 });
		var roads = gameData.map.tiles.Where(t => t.HasRoad() && !t.HasCity()).ToList();
		foreach (var tile in roads) tile.overlays.Remove(tile.overlays.ImprovementAtLayer(TerrainImprovement.Layer.Roads));
		gameData.InvalidateCachedTradeNetwork();
		Assert.False(Has(buyerCapital, wine));
		var road = gameData.terrainImprovements.Find(t => t.key == Tile.TileOverlays.ROAD);
		foreach (var tile in roads) tile.overlays.Add(road);
		gameData.InvalidateCachedTradeNetwork();
		Trade.EndInterruptedSupplies(gameData);
		Assert.True(Has(buyerCapital, wine));
		Assert.Equal(2, buyer.AggregateFlows().toOtherCivs);
		Assert.Equal(2, seller.AggregateFlows().fromOtherCivs);
	}

	[Fact]
	public void SeparateSameTurnSuppliesSurviveReloadAndLoseOnlyTheMissingSource() {
		GiveSources(sellerCapital, wine, 2);
		GiveSources(buyerCapital, silk, 2);
		buyer.ExecuteDeal(gameData, seller, new() { resources = { wine } }, new() { goldPerTurn = 2 });
		seller.ExecuteDeal(gameData, buyer, new() { resources = { silk } }, new() { goldPerTurn = 4 });
		var save = new SaveGame();
		foreach (var (a, b) in new[] { (buyer, seller), (seller, buyer) })
			save.Players.Add(new SavePlayer { playerRelationships = { [b.id.ToString()] = a.playerRelationships[b.id] } });
		var loaded = save.Clone();
		buyer.playerRelationships[seller.id] = loaded.Players[0].playerRelationships[seller.id.ToString()];
		seller.playerRelationships[buyer.id] = loaded.Players[1].playerRelationships[buyer.id.ToString()];
		foreach (var tile in gameData.map.tiles.Where(t => t.Resource == wine)) tile.Resource = Resource.NONE;
		gameData.InvalidateCachedTradeNetwork();
		Trade.EndInterruptedSupplies(gameData);
		Assert.False(Has(buyerCapital, wine));
		Assert.True(Has(sellerCapital, silk));
		Assert.Equal(0, buyer.AggregateFlows().toOtherCivs);
		Assert.Equal(4, seller.AggregateFlows().toOtherCivs);
	}

	[Fact]
	public void QuoteCannotSellTheLastCopyOrChargeForDuplicateGoods() {
		GiveSources(sellerCapital, wine, 2);
		buyer.gold = 500;
		var goods = new TradeOffer { resources = { wine, wine } };
		Assert.Null(Negotiation.CounterOffer(gameData, seller, buyer, new(), goods));
		goods.resources.Remove(wine);
		Assert.NotNull(Negotiation.CounterOffer(gameData, seller, buyer, new(), goods));
		sellerCapital.location.Resource = Resource.NONE;
		gameData.InvalidateCachedTradeNetwork();
		Assert.Null(Negotiation.CounterOffer(gameData, seller, buyer, new(), goods));
	}

	[Fact]
	public void TheSellerKeepsOnlyWhatItDidntSell() {
		GiveSources(sellerCapital, wine, 3);

		Sell(wine);

		Assert.Equal(1, gameData.GetTradeNetwork().SurplusOf(seller, wine));
	}

	[Fact]
	public void WarCutsTradeOff() {
		GiveSources(sellerCapital, wine, 2);
		Sell(wine);

		seller.DeclareWarOn(buyer, gameData.turn);

		Assert.False(Has(buyerCapital, wine));
	}

	[Fact]
	public void OnlyTheSelectedObjectiveReceivesTheSiegeMultiplier() {
		SetUpReparations();
		Tile approach = sellerCapital.location.neighbors.Values.First(t => t.IsLand() && t.unitsOnTile.Count == 0);
		gameData.SpawnUnit(buyer, gameData.unitPrototypes.First(p => p.name == "Swordsman"), approach);
		seller.tileKnowledge.activeTiles.Add(approach);
		Assert.Equal(60, PeaceTalks.PeaceValue(seller, buyer, gameData, 1));
		buyer.playerRelationships[seller.id].importedWarTargets = [sellerCapital.id];
		Assert.Equal(200, PeaceTalks.PeaceValue(seller, buyer, gameData, 1));
		gameData.SpawnUnit(seller, gameData.unitPrototypes.First(p => p.name == "Spearman"), sellerCapital.location);
		Assert.Equal(100, PeaceTalks.PeaceValue(seller, buyer, gameData, 1));
		Attitude.DoTurn(buyer);
		Assert.Equal(60, PeaceTalks.PeaceValue(seller, buyer, gameData, 1));
	}

	[Fact]
	public void AllianceAndProtectionEachHalveBeforeConvertingToGold() {
		SetUpReparations();
		seller.EnsureRelationshipExists(stranger);
		stranger.EnsureRelationshipExists(buyer);
		Assert.Equal(100, PeaceTalks.PeaceValue(seller, buyer, gameData, 3));
		Treaties.Sign(gameData, seller, stranger, new TradeOffer { allianceAgainst = buyer });
		Assert.Equal(40, PeaceTalks.PeaceValue(seller, buyer, gameData, 3));
		Treaties.Sign(gameData, seller, stranger, new TradeOffer { mutualProtection = true });
		Assert.Equal(20, PeaceTalks.PeaceValue(seller, buyer, gameData, 3));
	}

	[Fact]
	public void PeaceUsesBothRankingsAndTheExactDamageThreshold() {
		SetUpReparations();
		seller.gold = 200;
		TradeOffer peace = new() { partOfPeaceTreaty = true };
		Assert.Equal(60, PeaceTalks.PeaceValue(buyer, seller, gameData, 1));
		Attitude.OnUnitKilled(seller, buyer);
		// One point of damage across two cities adds 8 / 2 * 20.
		Assert.Equal(120, PeaceTalks.Price(buyer, seller, gameData));
		Assert.Equal(-120, PeaceTalks.Price(seller, buyer, gameData));
		var quote = Negotiation.CounterOffer(gameData, buyer, seller, peace, peace).Value;
		Assert.Equal(120, quote.otherGives.gold);
		Assert.True(buyer.WouldAcceptDealFrom(gameData, seller, quote.otherGives, peace));
		quote.otherGives.gold--;
		Assert.False(buyer.WouldAcceptDealFrom(gameData, seller, quote.otherGives, peace));
	}

	private void SetUpReparations() {
		seller.taxRate = 10;
		seller.scienceRate = 0;
		seller.gold = 25;
		buyer.gold = 0;
		PlayerRelationship.DeclareWar(buyer, seller, false, gameData.turn, gameData.turn);
		gameData.turn += 30;
		// The two capitals share a continent. Two places of separation
		// in the previous power ranking make peace worth 40 gold more
		// to the seller, requiring both cash and installments.
		foreach (var p in gameData.players)
			gameData.history[p.id.ToString()] = [new HistTurnRecord { Power = p == buyer ? 4 : p == stranger ? 3 : p == seller ? 2 : 1 }];
		Assert.Equal(40, PeaceTalks.Price(buyer, seller, gameData));
		Assert.Equal(-40, PeaceTalks.Price(seller, buyer, gameData));
		Assert.True(Trade.MaxGoldPerTurn(seller) >= 2);
	}

	[Theory]
	[InlineData(true)]
	[InlineData(false)]
	public void PeaceCanCombineCashAndAffordableInstallments(bool payerInitiates) {
		SetUpReparations();
		PlayerAI.MaybeMakePeaceWithOtherAIs(payerInitiates ? seller : buyer, gameData);
		Assert.True(PlayerRelationship.AtPeace(seller, buyer));
		Assert.Equal(3, seller.gold);
		Assert.Equal(22, buyer.gold);
		Assert.Equal(1, seller.AggregateFlows().toOtherCivs);
		Assert.Equal(1, buyer.AggregateFlows().fromOtherCivs);
		gameData.turn += Trade.DealDuration(gameData);
		Trade.ExpireDeals(gameData);
		Assert.Equal(0, seller.AggregateFlows().toOtherCivs);
		Assert.Equal(0, buyer.AggregateFlows().fromOtherCivs);
		Assert.True(PlayerRelationship.AtPeace(seller, buyer));
	}

	[Fact]
	public void AutomaticFinancingNeedsTrustButAnAffordablePeaceOfferCanStillPass() {
		SetUpReparations();
		seller.gold = 15;
		Assert.Null(PeaceTalks.Payment(seller, buyer, 17, gameData));
		seller.gold = 25;
		int allIncome = Trade.MaxGoldPerTurn(seller) * Trade.DealDuration(gameData);
		Assert.Null(PeaceTalks.Payment(seller, buyer, allIncome, gameData));
		seller.dealsBroken = 1;
		PlayerAI.MaybeMakePeaceWithOtherAIs(seller, gameData);
		Assert.True(PlayerRelationship.AtWar(seller, buyer));
		Assert.Equal(25, seller.gold);
		Assert.False(buyer.WouldAcceptDealFrom(gameData, seller,
			new TradeOffer { partOfPeaceTreaty = true, gold = 20, goldPerTurn = Trade.MaxGoldPerTurn(seller) + 1 },
			new TradeOffer { partOfPeaceTreaty = true }));
		Assert.True(buyer.WouldAcceptDealFrom(gameData, seller,
			new TradeOffer { partOfPeaceTreaty = true, gold = 22, goldPerTurn = 1 },
			new TradeOffer { partOfPeaceTreaty = true }));
		seller.gold = 40;
		PlayerAI.MaybeMakePeaceWithOtherAIs(seller, gameData);
		Assert.True(PlayerRelationship.AtPeace(seller, buyer));
		Assert.Equal(40, buyer.gold);
	}

	[Fact]
	public void HumanGetsAQuoteWithoutAnAutomaticSettlement() {
		SetUpReparations();
		seller.isHuman = true;
		var offer = PlayerAI.PeaceOfferFor(buyer, seller, gameData).Value;
		Assert.Equal(22, offer.aiWants.gold);
		Assert.Equal(1, offer.aiWants.goldPerTurn);
		Assert.True(buyer.WouldAcceptDealFrom(gameData, seller, offer.aiWants, offer.aiGives));
		TradeOffer peace = new() { partOfPeaceTreaty = true };
		var quote = Negotiation.CounterOffer(gameData, buyer, seller, peace, peace).Value;
		Assert.Equal(offer.aiWants.gold, quote.otherGives.gold);
		Assert.Equal(offer.aiWants.goldPerTurn, quote.otherGives.goldPerTurn);
		Assert.Null(peace.goldPerTurn);
		PlayerAI.MaybeMakePeaceWithOtherAIs(buyer, gameData);
		PlayerAI.MaybeMakePeaceWithOtherAIs(seller, gameData);
		Assert.True(PlayerRelationship.AtWar(seller, buyer));
		Assert.Equal(25, seller.gold);
	}

	[Fact]
	public void GoldPerTurnIsPaidForTheLengthOfTheDeal() {
		TradeOffer payment = new() { goldPerTurn = 5 };
		buyer.ExecuteDeal(gameData, seller, payment, new TradeOffer());

		Assert.Equal(5, seller.AggregateFlows().toOtherCivs);
		Assert.Equal(5, buyer.AggregateFlows().fromOtherCivs);

		gameData.turn += Trade.DealDuration(gameData);
		Trade.ExpireDeals(gameData);
		Assert.Equal(0, seller.AggregateFlows().toOtherCivs);
		Assert.Equal(0, buyer.AggregateFlows().fromOtherCivs);
	}

	[Theory]
	[InlineData(true)]
	[InlineData(false)]
	public void DefaultCancelsOnlyLinkedShipmentBeforeCreditingSeller(bool sellerFirst) {
		GiveSources(sellerCapital, wine, 2);
		GiveSources(buyerCapital, silk, 2);
		buyer.ExecuteDeal(gameData, seller, new() { resources = { wine } }, new() { goldPerTurn = 500 });
		seller.ExecuteDeal(gameData, buyer, new() { resources = { silk } }, new());
		Assert.True(Has(buyerCapital, wine));
		Assert.True(Has(sellerCapital, silk));
		buyer.gold = 0;
		seller.gold = 100;
		int expected = seller.gold + seller.CalculateGoldPerTurn() - 500;
		gameData.players.Remove(seller);
		gameData.players.Insert(sellerFirst ? 0 : gameData.players.Count, seller);
		Player.SettleAllBudgets(gameData);
		Assert.Equal(expected, seller.gold);
		Assert.False(Has(buyerCapital, wine));
		Assert.True(Has(sellerCapital, silk));
		Assert.Equal(0, seller.AggregateFlows().fromOtherCivs);
		Assert.Equal(0, buyer.AggregateFlows().toOtherCivs);
		Assert.Equal(1, buyer.dealsBroken);
	}

	[Theory]
	[InlineData(false, false)]
	[InlineData(true, false)]
	[InlineData(false, true)]
	[InlineData(true, true)]
	public void LosingAnInstallmentAllowsOneLastBudgetCorrection(bool sellerFirst, bool human) {
		seller.isHuman = human;
		seller.government.allUnitsFree = true;
		seller.gold = buyer.gold = 0;
		seller.scienceRate = 10;
		seller.taxRate = seller.luxuryRate = 0;
		sellerCapital.AddBuilding(new Building(new SaveBuilding { name = "Upkeep", maintenanceCost = 1 }, gameData));
		Assert.Equal(-1, seller.CalculateGoldPerTurn());
		buyer.ExecuteDeal(gameData, seller, new TradeOffer(), new TradeOffer { goldPerTurn = 500 });
		Assert.True(seller.CalculateGoldPerTurn() > 0);
		gameData.players.Remove(seller);
		gameData.players.Insert(sellerFirst ? 0 : gameData.players.Count, seller);

		Player.SettleAllBudgets(gameData);

		Assert.Equal(0, seller.AggregateFlows().fromOtherCivs);
		Assert.Equal(human ? 1 : 0, seller.LastSettlement.Value.Shortfall);
		Assert.Equal(human, seller.scienceRate == 10);
		Assert.Equal(10, seller.scienceRate + seller.taxRate);
		Assert.Equal(1, buyer.dealsBroken);
	}

	[Fact]
	public void ACivThatCantPayStopsPaying() {
		TradeOffer payment = new() { goldPerTurn = 500 };
		buyer.ExecuteDeal(gameData, seller, payment, new TradeOffer());
		seller.gold = 0;

		seller.DoPerTurnFinanceUpdates(gameData);

		Assert.True(seller.gold >= 0);
		Assert.Equal(0, seller.AggregateFlows().toOtherCivs);
		Assert.Equal(0, buyer.AggregateFlows().fromOtherCivs);
		Assert.True(PlayerRelationship.AtPeace(seller, buyer));
	}

	[Fact]
	public void MapsNeedNavigationOnBothSides() {
		seller.tileKnowledge.AddTileToKnown(sellerCapital.location, true);
		Assert.False(Trade.CanGiveWorldMap(seller, buyer));

		KnowTech(seller, t => t.EnablesMapTrading);
		Assert.False(Trade.CanGiveWorldMap(seller, buyer));

		KnowTech(buyer, t => t.EnablesMapTrading);
		Assert.True(Trade.CanGiveWorldMap(seller, buyer));
	}

	[Fact]
	public void MapsAreValuedOnlyOnceAndOnlyWhileTheyRevealNewLand() {
		KnowTech(seller, t => t.EnablesMapTrading);
		KnowTech(buyer, t => t.EnablesMapTrading);
		gameData.UpdateTileOwners();
		seller.tileKnowledge.AddTileToKnown(sellerCapital.location, true);
		buyer.gold = 10;
		var maps = new TradeOffer { worldMap = true, territoryMap = true };
		var payment = new TradeOffer { gold = 1 };
		Assert.True(Trade.CanGiveTerritoryMap(seller, buyer));
		Assert.False(buyer.WouldAcceptDealFrom(gameData, seller, maps, payment));
		maps.territoryMap = false;
		Assert.True(buyer.WouldAcceptDealFrom(gameData, seller, maps, payment));
		buyer.ExecuteDeal(gameData, seller, maps, payment);
		Assert.False(buyer.WouldAcceptDealFrom(gameData, seller, maps, payment));
		buyer.ExecuteDeal(gameData, seller, maps, payment);
		Assert.Equal(9, buyer.gold);
	}

	[Fact]
	public void TheWorldMapShowsEverythingTheGiverKnows() {
		KnowTech(seller, t => t.EnablesMapTrading);
		KnowTech(buyer, t => t.EnablesMapTrading);
		Tile far = gameData.map.tiles.First(t => !buyer.tileKnowledge.isTileKnown(t) && t.cityAtTile == null);
		seller.tileKnowledge.AddTilesToKnown(new[] { far }, true);

		buyer.ExecuteDeal(gameData, seller, new TradeOffer() { worldMap = true }, new TradeOffer());

		Assert.True(buyer.tileKnowledge.isTileKnown(far));
		Assert.False(Trade.CanGiveWorldMap(seller, buyer));
	}

	[Fact]
	public void TheTerritoryMapShowsOnlyTheGiversLand() {
		KnowTech(seller, t => t.EnablesMapTrading);
		KnowTech(buyer, t => t.EnablesMapTrading);
		gameData.UpdateTileOwners();
		seller.tileKnowledge.AddTileToKnown(sellerCapital.location, true);
		Tile outside = gameData.map.tiles.First(t => !buyer.tileKnowledge.isTileKnown(t) && t.OwningPlayer() == null);
		seller.tileKnowledge.AddTilesToKnown(new[] { outside }, true);

		buyer.ExecuteDeal(gameData, seller, new TradeOffer() { territoryMap = true }, new TradeOffer());

		Assert.True(buyer.tileKnowledge.isTileKnown(sellerCapital.location));
		Assert.False(buyer.tileKnowledge.isTileKnown(outside));
	}

	[Fact]
	public void TheSameContactCannotBeSoldTwiceOrAfterMeeting() {
		KnowTech(seller, t => t.EnablesCommunicationTrading);
		KnowTech(buyer, t => t.EnablesCommunicationTrading);
		var intro = new TradeOffer { contacts = { stranger, stranger } };
		var payment = new TradeOffer { gold = 1 };
		buyer.gold = 2;
		Assert.False(buyer.WouldAcceptDealFrom(gameData, seller, intro, payment));
		buyer.ExecuteDeal(gameData, seller, intro, payment);
		Assert.Equal(2, buyer.gold);
		intro.contacts.RemoveAt(0);
		Assert.True(buyer.WouldAcceptDealFrom(gameData, seller, intro, payment));
		buyer.ExecuteDeal(gameData, seller, intro, payment);
		Assert.False(buyer.WouldAcceptDealFrom(gameData, seller, intro, payment));
		buyer.ExecuteDeal(gameData, seller, intro, payment);
		Assert.Equal(1, buyer.gold);
	}

	[Fact]
	public void ContactsNeedPrintingPressAndIntroduceStrangers() {
		Assert.Empty(Trade.ContactsFor(gameData, seller, buyer));

		KnowTech(seller, t => t.EnablesCommunicationTrading);
		KnowTech(buyer, t => t.EnablesCommunicationTrading);
		Assert.Contains(stranger, Trade.ContactsFor(gameData, seller, buyer));

		TradeOffer introduction = new();
		introduction.contacts.Add(stranger);
		buyer.ExecuteDeal(gameData, seller, introduction, new TradeOffer());

		Assert.True(buyer.playerRelationships.ContainsKey(stranger.id));
		Assert.True(PlayerRelationship.AtPeace(buyer, stranger));
		Assert.DoesNotContain(stranger, Trade.ContactsFor(gameData, seller, buyer));
	}

	[Fact]
	public void TheNewItemsHaveAGoldValue() {
		TradeOffer offer = new() { goldPerTurn = 3, worldMap = true };
		offer.resources.Add(wine);

		int value = offer.GoldEquivalentFor(gameData, buyer, seller);

		Assert.Equal(3 * 18 + Trade.ResourceValue(gameData, wine, buyer) + Trade.MapValue(gameData, seller, buyer, false), value);
		Assert.False(offer.IsEmpty());
	}

	private Resource StrategicSupply(Player consumer, City source) {
		Resource input = new() { Key = "TEST_METAL", Name = "Metal", Category = ResourceCategory.STRATEGIC };
		gameData.Resources.Add(input);
		gameData.unitPrototypes.Add(new UnitPrototype {
			name = "Armored guard", defense = 4, producibleBy = [consumer.civilization], requiredResources = [input],
		});
		GiveSources(source, input, 2);
		return input;
	}

	[Fact]
	public void RailSupplyOnlyGetsPriorityWithTechnologyAndTheOtherInput() {
		var rail = gameData.Terraforms.Single(t => t.Improvement?.key == Tile.TileOverlays.RAILROAD);
		var fuel = new Resource { Key = "TEST_FUEL", Category = ResourceCategory.STRATEGIC };
		var ore = new Resource { Key = "TEST_ORE", Category = ResourceCategory.STRATEGIC };
		gameData.Resources.AddRange([fuel, ore]);
		rail.RequiredResources = [fuel, ore];
		GiveSources(sellerCapital, fuel, 2);
		buyer.knownTechs.Add(rail.RequiredTech);
		Assert.False(EconomicAI.UnlocksProduction(buyer, fuel, gameData));
		buyer.knownTechs.Remove(rail.RequiredTech);
		GiveSources(buyerCapital, ore, 1);
		Assert.False(EconomicAI.UnlocksProduction(buyer, fuel, gameData));
		buyer.knownTechs.Add(rail.RequiredTech);
		Assert.True(EconomicAI.UnlocksProduction(buyer, fuel, gameData));
	}

	[Fact]
	public void BuyingTheLastRailInputBeatsAnotherMilitaryResource() {
		var metal = StrategicSupply(buyer, sellerCapital);
		stranger.EnsureRelationshipExists(buyer);
		var site = buyerCapital.location.neighbors.Values.First(t => t != Tile.NONE && IsFreeLand(t));
		var rival = CityInteractions.BuildCity(site, stranger, "Rail supplier");
		var rail = gameData.Terraforms.Single(t => t.Improvement?.key == Tile.TileOverlays.RAILROAD);
		Assert.Equal(2, rail.RequiredResources.Count);
		var fuel = rail.RequiredResources[0];
		var ore = rail.RequiredResources[1];
		foreach (var resource in rail.RequiredResources) {
			buyer.knownTechs.Add(resource.Prerequisite);
			stranger.knownTechs.Add(resource.Prerequisite);
		}
		buyer.knownTechs.Add(rail.RequiredTech);
		GiveSources(buyerCapital, ore, 1);
		GiveSources(rival, fuel, 2);
		buyer.gold = 500;
		Assert.NotNull(EconomicAI.ResourceDeal(seller, buyer, metal, gameData));
		Assert.NotNull(EconomicAI.ResourceDeal(stranger, buyer, fuel, gameData));
		var road = buyerCapital.location.neighbors.Values.First(t => t.IsLand() && t.IsRoaded() && !t.HasCity());
		Assert.False(rail.MeetsRequirements(buyer, road));
		PlayerAI.AttemptResourceTrades(buyer, gameData);
		Assert.True(rail.MeetsRequirements(buyer, road));
		Assert.True(Has(buyerCapital, fuel));
		Assert.False(Has(buyerCapital, metal));
		Assert.True(EconomicAI.ReliesOnSupplier(gameData, buyer, stranger));
		Assert.True(rail.RequiredResources.All(r => gameData.GetTradeNetwork().CapitalHasAccess(buyer, r)));
	}

	[Fact]
	public void FifthLuxuryIsWorthThreeFacesInACityWithAMarket() {
		var imports = gameData.Resources.Where(r => r.Category == ResourceCategory.LUXURY && r != wine).Take(4).ToList();
		var tiles = buyerCapital.location.neighbors.Values.Where(t => t != Tile.NONE && t.IsLand()).Take(4).ToList();
		Assert.Equal(4, tiles.Count);
		var road = gameData.terrainImprovements.First(i => i.key == Tile.TileOverlays.ROAD);
		foreach (var (tile, resource) in tiles.Zip(imports)) {
			tile.owningCity = buyerCapital;
			tile.Resource = resource;
			tile.overlays.Add(road);
		}
		gameData.InvalidateCachedTradeNetwork();
		Assert.All(imports, r => Assert.True(Has(buyerCapital, r)));
		int price = Trade.ResourceValue(gameData, wine, buyer);
		Assert.True(price > 0);
		buyerCapital.AddBuilding(gameData.Buildings.First(b => b.increasesLuxuryTrade));
		Assert.Equal(price + Trade.DealDuration(gameData), Trade.ResourceValue(gameData, wine, buyer));
	}

	[Fact]
	public void StrategicPriceUsesBuyerUsesAndGlobalDeposits() {
		var metal = StrategicSupply(buyer, sellerCapital);
		int living = gameData.players.Count(p => p.isIncludedInGame && !p.defeated && !p.isBarbarians);
		int price = (1 + 2 * System.Math.Max(0, living - 3)) * Trade.DealDuration(gameData);
		Assert.Equal(price, Trade.ResourceValue(gameData, metal, buyer));
		Assert.Equal(0, Trade.ResourceValue(gameData, metal, seller));
		TradeOffer supply = new() { resources = { metal } };
		TradeOffer cash = new() { gold = price - 1 };
		buyer.gold = 500;
		Assert.False(seller.WouldAcceptDealFrom(gameData, buyer, cash, supply));
		var quote = Negotiation.CounterOffer(gameData, seller, buyer, cash, supply).Value;
		Assert.Equal(price, quote.otherGives.gold);
		Assert.True(seller.WouldAcceptDealFrom(gameData, buyer, quote.otherGives, quote.aiGives));
		gameData.unitPrototypes.Last().requiredResources.Add(new Resource { Key = "TEST_FUEL" });
		Assert.False(EconomicAI.UnlocksProduction(buyer, metal, gameData));
		gameData.unitPrototypes.Last().requiredTech = new Tech { id = ID.FromString("tech-501") };
		Assert.Equal(0, Trade.ResourceValue(gameData, metal, buyer));
	}

	[Fact]
	public void WorldSupplyAndCreditAreIndependent() {
		var metal = StrategicSupply(buyer, sellerCapital);
		int before = Trade.ResourceValue(gameData, metal, buyer);
		stranger.EnsureRelationshipExists(buyer);
		var site = buyerCapital.location.neighbors.Values.First(t => t != Tile.NONE && IsFreeLand(t));
		var rival = CityInteractions.BuildCity(site, stranger, "Other supplier");
		GiveSources(rival, metal, 2);
		Assert.Contains(metal, Trade.ResourcesFor(gameData, stranger, buyer));
		int after = Trade.ResourceValue(gameData, metal, buyer);
		Assert.Equal(System.Math.Max(Trade.DealDuration(gameData), before - 4 * Trade.DealDuration(gameData)), after);
		Reputation.OnWordBroken(stranger, "missed payments", buyer);
		Assert.False(Reputation.TrustedWithCredit(stranger, buyer));
		Assert.Equal(after, Trade.ResourceValue(gameData, metal, buyer));
		gameData.turn += Reputation.MarkFadesAfterTurns;
		Reputation.DoTurn(gameData);
		Assert.True(Reputation.TrustedWithCredit(stranger, buyer));
	}

	[Fact]
	public void BothQuoteDirectionsIncludeScarcityInAnIncomingOffer() {
		var metal = StrategicSupply(buyer, sellerCapital);
		seller.knownTechs.Clear();
		buyer.knownTechs.Clear();
		int price = Trade.ResourceValue(gameData, metal, buyer);
		buyer.gold = price;
		seller.gold = 0;
		TradeOffer supply = new() { resources = { metal } };

		var bid = Negotiation.WhatWillYouGive(gameData, buyer, seller, supply);
		Assert.Equal(price, bid.gold);
		var ask = Negotiation.WhatDoYouWant(gameData, buyer, seller, bid);
		Assert.Contains(metal, ask.resources);
		Assert.Null(ask.goldPerTurn);
		Assert.True(buyer.WouldAcceptDealFrom(gameData, seller, ask, bid));
	}

	[Fact]
	public void CreditCheckDistinguishesOngoingImportsFromUpfrontGoods() {
		GiveSources(sellerCapital, wine, 2);
		buyer.scienceRate = 0;
		buyer.taxRate = 10;
		buyer.gold = 0;
		seller.gold = 500;
		buyer.dealsBroken = 1;
		TradeOffer supply = new() { resources = { wine } };
		TradeOffer payment = new() { goldPerTurn = 2 };
		Assert.True(seller.WouldAcceptDealFrom(gameData, buyer, payment, supply));
		Assert.True(seller.WouldAcceptDealFrom(gameData, buyer, payment, new()));
		Assert.False(seller.WouldAcceptDealFrom(gameData, buyer, payment, new() { gold = 1 }));
		Assert.False(seller.WouldAcceptDealFrom(gameData, buyer, payment, new() { territoryMap = true }));
		Assert.False(seller.WouldAcceptDealFrom(gameData, buyer, new() { resources = { silk } }, supply));

		var quote = Negotiation.CounterOffer(gameData, seller, buyer, new(), supply).Value;
		Assert.Equal(2, quote.otherGives.goldPerTurn);
		Assert.True(seller.WouldAcceptDealFrom(gameData, buyer, quote.otherGives, quote.aiGives));
		Assert.Contains(wine, Negotiation.WhatWillYouGive(gameData, seller, buyer, payment).resources);
		// Adding a cash rebate must not turn a bigger stream of payments into a loan.
		buyer.gold = 100;
		payment.gold = 20;
		supply.gold = 1;
		Assert.False(seller.WouldAcceptDealFrom(gameData, buyer, payment, supply));
	}

	[Fact]
	public void DirectOffersCheckBothSidesInstallmentBudgets() {
		TradeOffer over = new() { goldPerTurn = Trade.MaxGoldPerTurn(buyer) + 1 };
		TradeOffer cash = new() { gold = over.GoldEquivalentFor(gameData, seller, buyer) };
		seller.gold = cash.gold.Value;
		Assert.False(seller.WouldAcceptDealFrom(gameData, buyer, over, cash));
		Assert.False(buyer.WouldAcceptDealFrom(gameData, seller, cash, over));
		Assert.Null(Negotiation.CounterOffer(gameData, seller, buyer, over, cash));
	}

	[Fact]
	public void AResourceSwapCompensatesTheMoreValuableSide() {
		var metal = StrategicSupply(seller, buyerCapital);
		GiveSources(sellerCapital, wine, 2);
		seller.gold = 500;
		buyer.gold = 0;
		int balance = Trade.ResourceValue(gameData, metal, seller) - Trade.ResourceValue(gameData, wine, buyer);
		Assert.True(balance > 0);
		PlayerAI.AttemptResourceTrades(buyer, gameData);
		Assert.True(Has(sellerCapital, metal));
		Assert.True(Has(buyerCapital, wine));
		Assert.Equal(balance, buyer.gold);
		Assert.Equal(500 - balance, seller.gold);
	}

	[Fact]
	public void AIWillNotTradeAwayStrategicMetalForJustALuxury() {
		var metal = StrategicSupply(seller, buyerCapital);
		GiveSources(sellerCapital, wine, 2);
		seller.gold = buyer.gold = 0;
		seller.taxRate = buyer.taxRate = 0;
		seller.scienceRate = buyer.scienceRate = 10;
		PlayerAI.AttemptResourceTrades(buyer, gameData);
		Assert.False(Has(sellerCapital, metal));
		Assert.False(Has(buyerCapital, wine));
	}

	[Fact]
	public void APlannedOffensiveRulesOutSupplyCommitments() {
		var metal = StrategicSupply(buyer, sellerCapital);
		buyer.gold = 500;
		seller.campaign = new CampaignPlan(buyer.id, buyerCapital.id, sellerCapital.id, gameData.turn, false);
		PlayerAI.AttemptResourceTrades(buyer, gameData);
		Assert.False(Has(buyerCapital, metal));
		Assert.False(seller.WouldAcceptDealFrom(gameData, buyer, new TradeOffer { gold = 500 },
			new TradeOffer { resources = { metal } }));
		seller.campaign = null;
		PlayerAI.AttemptResourceTrades(buyer, gameData);
		Assert.True(Has(buyerCapital, metal));
	}

	[Fact]
	public void BuyerCanPayInstallmentsForOngoingImportsEvenWithPoorCredit() {
		GiveSources(sellerCapital, wine, 2);
		buyer.scienceRate = 0;
		buyer.taxRate = 10;
		buyer.gold = 2;
		Assert.True(Trade.MaxGoldPerTurn(buyer) >= 2);
		buyer.dealsBroken = 1;
		PlayerAI.AttemptResourceTrades(buyer, gameData);
		Assert.True(Has(buyerCapital, wine));
		Assert.Equal(1, buyer.AggregateFlows().toOtherCivs);
		Assert.Equal(0, buyer.gold);
	}

	[Fact]
	public void AIsSwapResourcesTheyLack() {
		GiveSources(sellerCapital, wine, 2);
		GiveSources(buyerCapital, silk, 2);

		PlayerAI.AttemptResourceTrades(buyer, gameData);

		Assert.True(Has(buyerCapital, wine));
		Assert.True(Has(sellerCapital, silk));
	}

	[Fact]
	public void AnAIBuysAResourceForGold() {
		GiveSources(sellerCapital, wine, 2);
		buyer.gold = 500;
		int sellerGold = seller.gold;

		PlayerAI.AttemptResourceTrades(buyer, gameData);

		Assert.True(Has(buyerCapital, wine));
		Assert.True(seller.gold > sellerGold);
	}

	[Fact]
	public void AnEmbassyCostsDistanceTimesLevelPlusTwentyPlusSize() {
		int expected = 4 * buyerCapital.SizeLevel() + 20 + buyerCapital.residents.Count;

		Assert.Equal(expected, Treaties.EmbassyCost(seller, buyerCapital.owner));
	}

	[Fact]
	public void AnEmbassyNeedsWritingAndGold() {
		int cost = Treaties.EmbassyCost(seller, buyer).Value;
		seller.gold = cost;
		Assert.False(Treaties.CanEstablishEmbassy(seller, buyer, gameData));

		KnowTech(seller, t => t.EnablesDiplomats);
		Assert.True(Treaties.CanEstablishEmbassy(seller, buyer, gameData));

		Government government = seller.government;
		seller.government = new Government { name = "Anarchy", transitionType = true };
		Assert.False(Treaties.CanEstablishEmbassy(seller, buyer, gameData));
		seller.government = government;

		Treaties.EstablishEmbassy(seller, buyer, gameData);
		Assert.True(Treaties.HasEmbassy(seller, buyer));
		Assert.False(Treaties.HasEmbassy(buyer, seller));
		Assert.Equal(0, seller.gold);
		Assert.False(Treaties.CanEstablishEmbassy(seller, buyer, gameData));
	}

	[Fact]
	public void AnAIWithGoldToSpareSetsUpAnEmbassy() {
		KnowTech(seller, t => t.EnablesDiplomats);
		seller.gold = 3 * Treaties.EmbassyCost(seller, buyer).Value;

		PlayerAI.MaybeEstablishEmbassy(seller, gameData);

		Assert.True(Treaties.HasEmbassy(seller, buyer) || Treaties.HasEmbassy(seller, stranger));
	}

	private void SetUpEmbargo(bool atWar = true) {
		stranger.EnsureRelationshipExists(buyer);
		stranger.playerRelationships[seller.id].hasEmbassy = true;
		KnowTech(stranger, t => t.EnablesTradeEmbargoes);
		stranger.gold = 500;
		seller.playerRelationships[buyer.id].attitudeMemory = 20;
		stranger.playerRelationships[buyer.id].attitudeMemory = 20;
		if (atWar) stranger.DeclareWarOn(buyer, gameData.turn);
	}

	private Resource SetUpSpaceRace(int completed) {
		gameData.victoryConditions.AllowSpaceRaceVictory = true;
		var uranium = gameData.Resources.Single(r => r.Key == "Uranium");
		foreach (var p in new[] { seller, buyer, stranger })
			p.knownTechs.Add(uranium.Prerequisite);
		GiveSources(sellerCapital, uranium, 2);
		buyer.spaceshipParts.AddRange(SpaceRace.Parts(gameData).OrderBy(b => b.requiredResources.Contains(uranium))
			.Take(completed).Select(b => b.name));
		return uranium;
	}

	[Fact]
	public void TradeRefusesOnlyInputsForAnUnfinishedLeadingShip() {
		var uranium = SetUpSpaceRace(8);
		buyer.gold = 10000;
		var part = SpaceRace.Parts(gameData).First(b => !SpaceRace.HasPart(buyer, b));
		seller.knownTechs.Add(part.requiredTech.id);
		var supply = new TradeOffer { resources = { uranium } };
		var cash = new TradeOffer { gold = 10000 };
		Assert.Null(EconomicAI.ResourceDeal(seller, buyer, uranium, gameData));
		Assert.False(seller.WouldAcceptDealFrom(gameData, buyer, cash, supply));
		Assert.True(EconomicAI.WithholdTech(seller, buyer, part.requiredTech, gameData));
		Assert.False(EconomicAI.WithholdResource(seller, buyer, wine, gameData));
		Assert.False(EconomicAI.WithholdResource(seller, buyer, gameData.Resources.Single(r => r.Key == "Rubber"), gameData));
		SpaceRace.OnCapitalLost(gameData, buyer, stranger);
		Assert.True(seller.WouldAcceptDealFrom(gameData, buyer, cash, supply));
	}

	[Theory]
	[InlineData("early")]
	[InlineData("tied")]
	[InlineData("second")]
	[InlineData("disabled")]
	[InlineData("locked")]
	[InlineData("human seller")]
	public void NoDenialOutsideACompetitiveLaunchThreat(string reason) {
		var uranium = SetUpSpaceRace(reason == "early" ? 4 : 8);
		switch (reason) {
			case "tied": seller.spaceshipParts.AddRange(buyer.spaceshipParts); break;
			case "second": stranger.spaceshipParts.AddRange(SpaceRace.Parts(gameData).Take(9).Select(b => b.name)); break;
			case "disabled": gameData.victoryConditions.AllowSpaceRaceVictory = false; break;
			case "locked": seller.alliance = buyer.alliance = new Alliance(1, "League"); break;
			case "human seller": seller.isHuman = true; break;
		}
		Assert.False(EconomicAI.WithholdResource(seller, buyer, uranium, gameData));
	}

	[Theory]
	[InlineData("ship input", true)]
	[InlineData("domestic source", false)]
	[InlineData("locked supplier", false)]
	[InlineData("luxury", false)]
	public void PeacefulEmbargoMustDelayALaunch(string reason, bool expected) {
		var uranium = SetUpSpaceRace(8);
		var resource = reason == "luxury" ? wine : uranium;
		GiveSources(sellerCapital, resource, 2);
		buyer.ExecuteDeal(gameData, seller, new TradeOffer { resources = { resource } }, new TradeOffer { goldPerTurn = 1 });
		if (reason == "domestic source") GiveSources(buyerCapital, uranium, 1);
		if (reason == "locked supplier") seller.alliance = buyer.alliance = new Alliance(1, "League");
		SetUpEmbargo(atWar: false);
		Assert.True(Has(buyerCapital, resource));
		PlayerAI.MaybeMakeAgreementWithAIs(stranger, gameData);
		Assert.Equal(expected, Treaties.Embargoed(seller, buyer));
		Assert.Equal(!expected, Has(buyerCapital, resource));
		Assert.True(stranger.IsAtPeaceWith(buyer));
	}

	[Fact]
	public void EmbargoCompensatesSupplierAndEndsOnlyLinkedPaymentsAfterReload() {
		var metal = StrategicSupply(buyer, sellerCapital);
		buyer.ExecuteDeal(gameData, seller, new TradeOffer { resources = { metal } }, new TradeOffer { goldPerTurn = 2 });
		buyer.ExecuteDeal(gameData, seller, new TradeOffer(), new TradeOffer { goldPerTurn = 3 });
		var save = new SaveGame();
		foreach (var (a, b) in new[] { (buyer, seller), (seller, buyer) }) {
			save.Players.Add(new SavePlayer { playerRelationships = { [b.id.ToString()] = a.playerRelationships[b.id] } });
		}
		var loaded = save.Clone();
		buyer.playerRelationships[seller.id] = loaded.Players[0].playerRelationships[seller.id.ToString()];
		seller.playerRelationships[buyer.id] = loaded.Players[1].playerRelationships[buyer.id.ToString()];
		SetUpEmbargo();
		gameData.turn += 5;
		Assert.True(Has(buyerCapital, metal));
		Assert.Equal(5, buyer.AggregateFlows().toOtherCivs);
		int before = seller.gold;
		var signed = PlayerAI.MaybeMakeAgreementWithAIs(stranger, gameData);
		Assert.Same(buyer, signed.embargoAgainst);
		Assert.Equal(before + 30, seller.gold);
		Assert.Equal(470, stranger.gold);
		Assert.True(Treaties.Embargoed(seller, buyer));
		Assert.False(Has(buyerCapital, metal));
		Assert.Equal(3, buyer.AggregateFlows().toOtherCivs);
		Assert.Equal(3, seller.AggregateFlows().fromOtherCivs);
		PlayerRelationship.SignPeaceAfterWar(stranger, buyer, gameData);
		Treaties.ReviewAgreements(stranger, gameData);
		Assert.True(Treaties.Embargoed(seller, buyer));
		gameData.turn += Trade.DealDuration(gameData);
		Treaties.ReviewAgreements(stranger, gameData);
		Assert.False(Treaties.Embargoed(seller, buyer));
	}

	[Theory]
	[InlineData("no trade")]
	[InlineData("domestic source")]
	[InlineData("too expensive")]
	[InlineData("human supplier")]
	public void NoEmbargoWithoutAnAffordableEffectiveSupplyCut(string reason) {
		var metal = StrategicSupply(buyer, sellerCapital);
		if (reason != "no trade") {
			buyer.ExecuteDeal(gameData, seller, new TradeOffer { resources = { metal } },
				new TradeOffer { goldPerTurn = reason == "too expensive" ? 8 : 1 });
		}
		if (reason == "domestic source") GiveSources(buyerCapital, metal, 1);
		if (reason == "human supplier") seller.isHuman = true;
		SetUpEmbargo();
		PlayerAI.MaybeMakeAgreementWithAIs(stranger, gameData);
		Assert.False(Treaties.Embargoed(seller, buyer));
		Assert.Equal(500, stranger.gold);
	}

	[Fact]
	public void AISupplierRefusesAnEmbargoThatCutsItsOwnCriticalImport() {
		var metal = StrategicSupply(seller, buyerCapital);
		seller.ExecuteDeal(gameData, buyer, new TradeOffer { resources = { metal } }, new TradeOffer());
		SetUpEmbargo();
		TradeOffer embargo = new() { embargoAgainst = buyer };
		Assert.Null(Treaties.Price(seller, stranger, embargo, gameData));
		GiveSources(sellerCapital, metal, 1);
		Assert.NotNull(Treaties.Price(seller, stranger, embargo, gameData));
	}

	[Fact]
	public void AnEmbargoStopsResourceSales() {
		GiveSources(sellerCapital, wine, 2);
		Sell(wine);
		TradeOffer embargo = new() { embargoAgainst = buyer };

		seller.ExecuteDeal(gameData, stranger, embargo, embargo);

		Assert.False(Has(buyerCapital, wine));
		Assert.Empty(Trade.ResourcesFor(gameData, seller, buyer));
	}
}
