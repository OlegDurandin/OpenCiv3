using System;
using System.Threading.Tasks;
using C7Engine;
using C7Engine.AI;
using C7GameData;
using C7GameData.Save;
using Xunit;

namespace EngineTests.AI;

public class TradeProposalTest {
	private readonly C7GameData.GameData game = new() {
		map = new GameMap { techRate = 100 },
		gameDifficulty = new Difficulty { AiCostFactor = 10 },
	};
	private readonly Player human = MakePlayer(1);
	private readonly Player first = MakePlayer(2);
	private readonly Player second = MakePlayer(3);
	private readonly Tech writing = new() { id = ID.FromString("tech-1"), Name = "Writing", Cost = 10 };

	private static Player MakePlayer(int number) => new() {
		id = ID.FromString($"Player-{number}"),
		civilization = new Civilization($"Nation {number}"),
		gold = 200,
	};

	public TradeProposalTest() {
		EngineStorage.InitializeGameDataForTests(game);
		EngineStorage.messagesToUI.Clear();
		EngineStorage.pendingMessages.Clear();
		game.players.AddRange([human, first, second]);
		game.techs.Add(writing);
		human.isHuman = true;
		human.gold = 0;
		human.knownTechs.Add(writing.id);
		first.EnsureRelationshipExists(human);
		second.EnsureRelationshipExists(human);
	}

	// Run the actual trading pass and close the diplomacy screen, with or
	// without executing the offer, just as the UI would.
	private async Task<MsgShowTradeOffer> Attempt(Player ai, bool accept = false) {
		Task trading = PlayerAI.AttemptTrading(ai);
		MsgShowTradeOffer offer = null;
		if (EngineStorage.TryDequeueNextMessageToUI(out var message)) {
			offer = Assert.IsType<MsgShowTradeOffer>(message);
			if (accept) {
				ai.ExecuteDeal(game, human, offer.aiWant, offer.aiGive);
			}
			new MsgDiplomacyCompleted().send();
			EngineStorage.ProcessNextMessageToEngine();
		}
		await trading.WaitAsync(TimeSpan.FromSeconds(2));
		return offer;
	}

	[Fact]
	public void ScenarioFlavorsUseTheMeanUnlessOnePairIsAMaximumMatch() {
		first.civilization.flavorPreferences = [[20, 40], [80, 60], [10, 100]];
		writing.DataSource = new SaveTech { Flavors = 3 };
		Assert.Equal(50, first.civilization.FlavorAffinity(3));
		Assert.Equal(58, Trade.TechnologyValue(game, writing, first));
		writing.DataSource = new SaveTech { Flavors = 7 };
		Assert.Equal(100, first.civilization.FlavorAffinity(7));
		Assert.Equal(288, Trade.TechnologyValue(game, writing, first));
	}

	[Fact]
	public async Task WarPriorityWinsWhenOnlyOneAdvanceFitsTheBudget() {
		Tech defenses = new() { id = ID.FromString("tech-2"), Cost = 8, EnablesConscription = true };
		game.techs.Add(defenses);
		human.knownTechs.Add(defenses.id);
		first.EnsureRelationshipExists(second);
		PlayerRelationship.DeclareWar(first, second, false, 0, 0);
		first.gold = Trade.TechnologyValue(game, writing, first);
		var offer = await Attempt(first);
		Assert.Same(defenses, Assert.Single(offer.aiWant.techs));
		Assert.Equal(Trade.TechnologyValue(game, defenses, first), offer.aiGive.gold);
		Assert.True(first.WouldAcceptDealFrom(game, human, offer.aiWant, offer.aiGive));
	}

	[Fact]
	public async Task ExactBudgetCanBuyAnAdvanceButNearlyFinishedResearchIsNotBought() {
		first.gold = Trade.TechnologyValue(game, writing, first);
		first.SetCurrentlyResearchedTech(writing.id);
		first.beakers = game.FullTechCostFor(writing, first) - 1;
		Assert.Null(await Attempt(first));
		first.beakers = 0;
		Assert.NotNull(await Attempt(first, accept: true));
		Assert.Equal(0, first.gold);
		Assert.Contains(writing.id, first.knownTechs);
	}

	[Fact]
	public void AnUnaffordableCashBalanceDoesNotStackRedundantAdvances() {
		Tech wheel = new() { id = ID.FromString("tech-2"), Cost = 5 };
		game.techs.Add(wheel);
		human.knownTechs.Add(wheel.id);
		int price = Trade.TechnologyValue(game, writing, first) - 1;
		Assert.InRange(Trade.TechnologyValue(game, wheel, first), 1, price - 1);
		var goods = new TradeOffer { gold = price };
		var ask = Negotiation.WhatDoYouWant(game, first, human, goods);
		Assert.Same(writing, Assert.Single(ask.techs));
		Assert.Null(ask.gold);
		Assert.Null(ask.goldPerTurn);
		Assert.True(first.WouldAcceptDealFrom(game, human, ask, goods));
	}

	[Fact]
	public void SellerPricesTheBuyersRemainingResearchAndKnownAlternatives() {
		human.knownTechs.Clear();
		first.knownTechs.Add(writing.id);
		human.gold = 500;
		var goods = new TradeOffer { techs = { writing } };
		int Price() => Negotiation.CounterOffer(game, first, human, new(), goods).Value.otherGives.gold.Value;
		Assert.Equal(80, game.TechCostFor(writing, human));
		Assert.Equal(138, Price());
		human.SetCurrentlyResearchedTech(writing.id);
		human.beakers = 40;
		Assert.Equal(69, Price());
		Assert.Equal(69, EconomicAI.TechnologyExchange(first, human, game).Value.want.gold);
		Assert.False(first.WouldAcceptDealFrom(game, human, new() { gold = 68 }, goods));
		Assert.True(first.WouldAcceptDealFrom(game, human, new() { gold = 69 }, goods));
		second.knownTechs.Add(writing.id);
		Assert.Equal(18, Price());
		human.beakers = 59;
		Assert.Equal(10, Price());
	}

	[Fact]
	public void PartialResearchIsDeductedOnceEvenPastTheHalfwayMark() {
		int full = game.TechCostFor(writing, first);
		first.SetCurrentlyResearchedTech(writing.id);
		first.beakers = full * 3 / 4;
		first.gold = Trade.TechnologyValue(game, writing, first);
		var quote = EconomicAI.TechnologyExchange(first, human, game).Value;
		Assert.Equal(first.gold, quote.give.gold);
		Assert.Same(writing, Assert.Single(quote.want.techs));
		Assert.True(first.WouldAcceptDealFrom(game, human, quote.want, quote.give));
	}

	[Fact]
	public void NegotiationsRejectSkippedPrerequisitesLaterErasAndDuplicateAdvances() {
		var offer = new TradeOffer { techs = { writing } };
		var prerequisite = new Tech { id = ID.FromString("tech-2") };
		writing.Prerequisites.Add(prerequisite);
		Assert.False(first.WouldAcceptDealFrom(game, human, offer, new()));
		Assert.Null(Negotiation.CounterOffer(game, first, human, offer, new()));
		first.knownTechs.Add(prerequisite.id);
		writing.EraCivilopediaName = EraUtils.EraIndexToEra(2);
		Assert.False(first.WouldAcceptDealFrom(game, human, offer, new()));
		writing.EraCivilopediaName = null;
		Assert.True(first.WouldAcceptDealFrom(game, human, offer, new()));
		offer.techs.Add(writing);
		Assert.False(first.WouldAcceptDealFrom(game, human, offer, new()));
	}

	[Fact]
	public async Task ATradeCannotSkipMissingPrerequisites() {
		writing.Prerequisites.Add(new Tech { id = ID.FromString("tech-2") });
		Assert.Null(await Attempt(first));
		first.knownTechs.Add(writing.Prerequisites[0].id);
		Assert.NotNull(await Attempt(first));
	}

	[Fact]
	public void APlannedEnemyCannotBuyMilitaryAdvancesEvenThroughACounteroffer() {
		human.knownTechs.Clear();
		first.knownTechs.Add(writing.id);
		human.gold = 500;
		first.campaign = new CampaignPlan(human.id, null, null, 0, false);
		Assert.NotNull(EconomicAI.TechnologyExchange(first, human, game));
		writing.EnablesConscription = true;
		Assert.Null(EconomicAI.TechnologyExchange(first, human, game));
		TradeOffer goods = new() { techs = { writing } };
		TradeOffer cash = new() { gold = 500 };
		Assert.False(first.WouldAcceptDealFrom(game, human, cash, goods));
		Assert.Null(Negotiation.CounterOffer(game, first, human, cash, goods));
		first.campaign = null;
		Assert.True(first.WouldAcceptDealFrom(game, human, cash, goods));
	}

	[Fact]
	public void ATechnologySwapNeedsOnlyTheDifferenceInCash() {
		first.EnsureRelationshipExists(second);
		first.knownTechs.Add(writing.id);
		Tech wheel = new() { id = ID.FromString("tech-2"), Cost = 5 };
		game.techs.Add(wheel);
		second.knownTechs.Add(wheel.id);
		// Writing is already available from two known leaders. The
		// monopoly on the Wheel makes it the more valuable advance.
		second.gold = 0;
		first.gold = Trade.TechnologyValue(game, wheel, first) - Trade.TechnologyValue(game, writing, second);
		Assert.True(first.gold > 0);
		var (want, give) = EconomicAI.TechnologyExchange(first, second, game).Value;
		Assert.Equal(first.gold, give.gold);
		Assert.Null(want.gold);
		Assert.Same(writing, Assert.Single(give.techs));
		Assert.Same(wheel, Assert.Single(want.techs));
	}

	[Fact]
	public async Task DeclinedOfferIsRememberedAcrossSaveAndReloadUntilTurnTen() {
		var offer = await Attempt(first);
		Assert.Equal(writing, Assert.Single(offer.aiWant.techs));
		Assert.True(offer.aiGive.gold > 0);

		SaveGame save = new();
		save.Players.Add(new SavePlayer { playerRelationships = { [human.id.ToString()] = first.playerRelationships[human.id] } });
		first.playerRelationships[human.id] = save.Clone().Players[0].playerRelationships[human.id.ToString()];

		game.turn = 1;
		Assert.Null(await Attempt(first));
		Assert.Null(await Attempt(second));
		game.turn = 9;
		Assert.Null(await Attempt(first));
		game.turn = 10;
		Assert.NotNull(await Attempt(first));
	}

	[Fact]
	public async Task EarlierTradeThisTurnDoesNotHideARefusal() {
		first.playerRelationships[human.id].lastTradeTurn = game.turn;
		Assert.NotNull(await Attempt(first));
		Assert.Null(await Attempt(second));
		game.turn++;
		Assert.Null(await Attempt(second));
	}

	[Fact]
	public async Task DifferentTermsFromAnotherLeaderAreStillShown() {
		Assert.NotNull(await Attempt(first));
		game.turn++;
		Tech wheel = new() { id = ID.FromString("tech-2"), Name = "Wheel", Cost = 5 };
		game.techs.Add(wheel);
		human.knownTechs.Add(wheel.id);
		Assert.Contains(wheel, (await Attempt(second)).aiWant.techs);
	}

	[Fact]
	public async Task AcceptedSaleDoesNotPreventAnotherBuyerFromMakingAnOffer() {
		Assert.NotNull(await Attempt(first, accept: true));
		Assert.Contains(writing.id, first.knownTechs);
		Assert.NotNull(await Attempt(second));
	}

	[Fact]
	public async Task TechnologyTradesRespectAnEarlierTreatyProposal() {
		first.playerRelationships[human.id].lastProposalTurn = 0;
		game.turn = 1;
		Assert.Null(await Attempt(first));
		Assert.NotNull(await Attempt(second));
	}
}
