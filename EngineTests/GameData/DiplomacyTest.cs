using System.Linq;
using C7Engine;
using C7Engine.Lua;
using C7GameData;
using C7GameData.Save;
using EngineTests.Utils;
using Xunit;

namespace EngineTests.GameData;

public class DiplomacyTest {
	private readonly C7GameData.GameData gameData;
	private readonly Player us;
	private readonly Player them;
	private readonly Player bystander;

	public DiplomacyTest() {
		gameData = new C7GameData.GameData() {
			gameDifficulty = new Difficulty(),
			rules = new Rules() { DefaultDealDuration = 20 },
		};
		EngineStorage.InitializeGameDataForTests(gameData);
		us = MakePlayer("us", 1);
		them = MakePlayer("them", 2);
		bystander = MakePlayer("bystander", 3);
		gameData.players.AddRange([us, them, bystander]);
		us.EnsureRelationshipExists(them);
		us.EnsureRelationshipExists(bystander);
		them.EnsureRelationshipExists(bystander);
	}

	private static Player MakePlayer(string name, int number) {
		return new Player() {
			id = ID.FromString($"Player-{number}"),
			civilization = new Civilization(name),
			government = new Government() { name = "Despotism" },
		};
	}

	private void DeclareWar(Player aggressor, Player defender) {
		aggressor.playerRelationships[defender.id].startedCurrentWar = true;
		PlayerRelationship.DeclareWar(aggressor, defender, sneakAttack: false, currentTurn: gameData.turn, refuseContactUntilTurn: 0);
	}

	private PlayerRelationship Relationship(Player from, Player to) => from.playerRelationships[to.id];

	private int Points(Player ai, Player other) => Attitude.Points(ai, other, gameData);

	[Fact]
	public void TheRulesetGivesLeadersTheirCharacter() {
		SaveGame save = GameMode.Load(PathUtils.GameModesDir, new GameMode.Config("civ3")).GetSave();

		Civilization zulu = save.Civilizations.Single(c => c.name == "Zululand");
		Assert.Equal(2, zulu.aggression);
		Assert.Equal("Despotism", zulu.favoriteGovernment);
		Assert.Equal("Republic", zulu.shunnedGovernment);

		Civilization india = save.Civilizations.Single(c => c.name == "India");
		Assert.Equal(-2, india.aggression);
		Assert.Equal("Democracy", india.favoriteGovernment);
		Assert.Equal("Despotism", india.shunnedGovernment);
	}

	[Theory]
	[InlineData(-11, Attitude.Band.Gracious)]
	[InlineData(-10, Attitude.Band.Polite)]
	[InlineData(-1, Attitude.Band.Polite)]
	[InlineData(0, Attitude.Band.Cautious)]
	[InlineData(1, Attitude.Band.Annoyed)]
	[InlineData(10, Attitude.Band.Annoyed)]
	[InlineData(11, Attitude.Band.Furious)]
	public void BandsFollowThePoints(int points, Attitude.Band band) {
		Assert.Equal(band, Attitude.BandFor(points));
	}

	[Fact]
	public void NewAcquaintancesAreCautious() {
		Assert.Equal(Attitude.Band.Cautious, Attitude.Of(us, them, gameData));
	}

	[Fact]
	public void AggressiveLeadersAreColderOnHarderLevels() {
		foreach (string name in new[] { "Chieftain", "Warlord", "Regent", "Monarch", "Emperor", "Demigod" }) {
			gameData.difficulties.Add(new Difficulty() { Name = name });
		}
		us.civilization.aggression = 2;

		gameData.gameDifficulty = gameData.difficulties[0];
		Assert.Equal(1, Points(us, them));
		gameData.gameDifficulty = gameData.difficulties[3];
		Assert.Equal(2, Points(us, them));

		us.civilization.aggression = -2;
		gameData.gameDifficulty = gameData.difficulties[5];
		Assert.Equal(-1, Points(us, them));
	}

	[Theory]
	[InlineData(2, 7, -2, -2)]
	[InlineData(2, 0, -1, 0)]
	[InlineData(-2, 0, 0, -2)]
	[InlineData(0, 1, 0, -1)]
	[InlineData(0, 2, 0, 0)]
	[InlineData(0, 4, 0, 1)]
	[InlineData(0, 6, 0, 2)]
	[InlineData(-2, 7, 1, 1)]
	[InlineData(-2, 0, 2, 2)]
	public void AggressionUsesTheDifficultyIndexAndTheFivePositionSetting(int baseLevel, int index, int setting, int expected) {
		for (int i = 0; i < 8; ++i) gameData.difficulties.Add(new Difficulty { Name = "Same name" });
		gameData.gameDifficulty = gameData.difficulties[index];
		us.civilization.aggression = baseLevel;
		gameData.aggressionOffset = setting;
		Assert.Equal(expected, Attitude.AggressionModifier(us, gameData));
		Assert.Equal(baseLevel, us.civilization.aggression);
	}

	[Fact]
	public void TheLeadersFavoriteGovernmentWinsItsFriendship() {
		us.government.name = "Republic";
		them.government.name = "Republic";
		Assert.Equal(0, Points(us, them));

		us.civilization.favoriteGovernment = "Republic";
		Assert.Equal(-5, Points(us, them));
	}

	[Fact]
	public void TheLeadersShunnedGovernmentIsResented() {
		them.government.name = "Communism";
		Assert.Equal(1, Points(us, them));
		us.civilization.shunnedGovernment = "Communism";

		Assert.Equal(5, Points(us, them));
	}

	[Fact]
	public void TheSameCultureGroupHelps() {
		us.civilization.SetCultureGroup(1, "European");
		them.civilization.SetCultureGroup(1, "European");

		Assert.Equal(-1, Points(us, them));
	}

	[Fact]
	public void EachDeclarationCostsFourInAdditionToTheCurrentWar() {
		them.DeclareWarOn(us, gameData.turn);
		Assert.Equal(4 + 5, Points(us, them));
		Assert.Equal(1, Points(bystander, them));

		PlayerRelationship.SignPeaceAfterWar(us, them, gameData);
		gameData.turn = 50;
		them.DeclareWarOn(us, gameData.turn);

		Assert.Equal(4 + 4 + 5, Points(us, them));
		Assert.Equal(2, Points(bystander, them));
	}

	[Fact]
	public void BreakingAPeaceTreatyCostsMore() {
		gameData.turn = 1;
		them.DeclareWarOn(us, gameData.turn);
		PlayerRelationship.SignPeaceAfterWar(us, them, gameData);
		gameData.turn = 5;

		them.DeclareWarOn(us, gameData.turn);

		Assert.Equal(4 + 4 + 5 + 4, Points(us, them));
		// Two war declarations, and one broken treaty.
		Assert.Equal(2 + 1, Points(bystander, them));
	}

	[Fact]
	public void GiftsWarmTheLeaderUpForAWhile() {
		them.gold = 100;
		us.ExecuteDeal(gameData, them, new TradeOffer() { gold = 100 }, new TradeOffer());

		Assert.Equal(-10, Points(us, them));
		Assert.Equal(Attitude.Band.Polite, Attitude.Of(us, them, gameData));
		them.gold = 100;
		us.ExecuteDeal(gameData, them, new TradeOffer { gold = 100 }, new TradeOffer());
		Assert.Equal(-10, Points(us, them));

		for (int turn = 0; turn < 10; ++turn) {
			Attitude.DoTurn(us);
		}
		Assert.Equal(-10, Points(us, them));
		for (int turn = 0; turn < 10; ++turn)
			Attitude.DoTurn(us);
		Assert.Equal(0, Points(us, them));
	}

	[Fact]
	public void ResourceDeliveriesWarmBothSidesOnlyOnceUntilTheyEnd() {
		var supplies = new TradeOffer {
			resources = [
				new Resource { Key = "Iron", Category = ResourceCategory.STRATEGIC },
				new Resource { Key = "Silks", Category = ResourceCategory.LUXURY }
			]
		};
		// This fixture has no cities or trade routes. Seed an existing
		// contract to isolate its effect on attitude from offer validation.
		Trade.Give(gameData, them, us, supplies, supplyId: 1);
		Attitude.OnDeal(gameData, us, them, supplies, new());
		Assert.Equal(-5, Points(us, them));
		Assert.Equal(-5, Points(them, us));
		Assert.Equal(0, Relationship(us, them).giftGold);
		gameData.turn += Trade.DealDuration(gameData);
		Trade.ExpireDeals(gameData);
		Assert.Equal(0, Points(us, them));
		Assert.Equal(0, Points(them, us));
	}

	[Fact]
	public void DeliberateRazingIsRememberedAfterPeace() {
		DeclareWar(them, us);
		Attitude.OnCityRazed(us, them, gameData.players);
		Assert.Equal(1, Relationship(us, them).citiesLostThisWar);
		PlayerRelationship.SignPeaceAfterWar(us, them, gameData);
		for (int i = 0; i < 20; i++)
			Attitude.DoTurn(us);
		Assert.Equal(12, Points(us, them));
		Assert.Equal(1, Points(bystander, them));
	}

	[Fact]
	public void TradingWarmsBothSidesUpForAWhile() {
		us.gold = 50;
		them.gold = 50;
		us.ExecuteDeal(gameData, them, new TradeOffer() { gold = 10 }, new TradeOffer() { gold = 10 });

		Assert.Equal(-1, Points(us, them));
		Assert.Equal(-1, Points(them, us));

		gameData.turn = Attitude.RecentTradeTurns + 1;
		Assert.Equal(0, Points(us, them));
	}

	[Fact]
	public void LossesInAWarAreHeldAgainstTheEnemyUntilPeaceHasLasted() {
		DeclareWar(them, us);
		Attitude.OnUnitKilled(us, them);
		Attitude.OnUnitKilled(us, them);
		Attitude.OnCityCaptured(us, them);

		Assert.Equal(2, Relationship(us, them).unitsLostThisWar);
		Assert.Equal(1, Relationship(us, them).citiesLostThisWar);
		Assert.Equal(5 + 2 + 2, Points(us, them));
		Attitude.DoTurn(us);
		Assert.Equal(9, Points(us, them));

		PlayerRelationship.SignPeaceAfterWar(us, them, gameData);
		Assert.Equal(1 + 2, Points(us, them));
		Attitude.DoTurn(us);
		Assert.Equal(2, Points(us, them));
		Attitude.DoTurn(us);
		Assert.Equal(1, Points(us, them));
	}

	[Theory]
	[InlineData(60, 60, 6)]
	[InlineData(140, 140, 14)]
	[InlineData(100, 62, 8)]
	public void OuterBandsScaleWithTheMap(int width, int height, int limit) {
		gameData.map = new() { numTilesWide = width, numTilesTall = height };
		var report = Relationship(us, them);
		report.attitudeMemory = limit;
		Assert.Equal(Attitude.Band.Annoyed, Attitude.Of(us, them, gameData));
		report.attitudeMemory++;
		Assert.Equal(Attitude.Band.Furious, Attitude.Of(us, them, gameData));
		report.attitudeMemory = -limit;
		Assert.Equal(Attitude.Band.Polite, Attitude.Of(us, them, gameData));
		report.attitudeMemory--;
		Assert.Equal(Attitude.Band.Gracious, Attitude.Of(us, them, gameData));
		report.attitudeMemory = 1000;
		Assert.Equal((width + height) / 2, Points(us, them));
	}

	[Fact]
	public void AStrongerRivalGetsHalfTheGoodwillAndAnEnemyGetsNone() {
		gameData.history = new() {
			[us.id.ToString()] = [new() { Power = 10 }],
			[them.id.ToString()] = [new() { Power = 11 }]
		};
		Relationship(us, them).attitudeMemory = -17;
		Assert.Equal(-8, Points(us, them));
		DeclareWar(them, us);
		Assert.Equal(0, Points(us, them));
	}

	[Fact]
	public void KillsOutsideAWarDontCount() {
		Attitude.OnUnitKilled(us, them);

		Assert.Equal(0, Relationship(us, them).unitsLostThisWar);
	}

	[Fact]
	public void PeaceDoesNotLiftThirdPartyEmbargo() {
		DeclareWar(them, us);
		gameData.turn = 30;
		Treaties.Sign(gameData, us, bystander, new TradeOffer { embargoAgainst = them });
		var peace = new TradeOffer { partOfPeaceTreaty = true };
		var supply = new TradeOffer { partOfPeaceTreaty = true, resources = { new Resource { Key = "Iron" } } };
		Assert.NotNull(Negotiation.RequiredMargin(gameData, us, them, peace, peace));
		Assert.Null(Negotiation.RequiredMargin(gameData, us, them, peace, supply));
		Assert.Null(Negotiation.RequiredMargin(gameData, us, them, supply, peace));
	}

	[Fact]
	public void RepeatedCancellationCostsOnlyOneMark() {
		Treaties.Sign(gameData, us, them, new TradeOffer { rightOfPassage = true });
		var deal = Treaties.AgreementsBetween(us, them).Single();
		Treaties.Cancel(gameData, us, them, deal);
		Treaties.Cancel(gameData, us, them, deal);
		Assert.Equal(1, Reputation.KnownBreaches(us, them));
	}

	[Fact]
	public void AnEvenWarEndsInAPlainPeace() {
		DeclareWar(them, us);
		gameData.turn = 30;

		Assert.Equal(0, PeaceTalks.Price(us, them, gameData));
		Assert.Equal(0, PeaceTalks.Price(them, us, gameData));
	}

	[Fact]
	public void TheAggressorWontStopTooSoonUnlessItIsLosing() {
		them.civilization.aggression = 2;
		DeclareWar(them, us);
		gameData.turn = PeaceTalks.MinimumWarTurns(them) - 1;

		Assert.Equal(17, PeaceTalks.MinimumWarTurns(them));
		Assert.Null(PeaceTalks.Price(them, us, gameData));

		Relationship(them, us).unitsLostThisWar = 10;
		Assert.NotNull(PeaceTalks.Price(them, us, gameData));
	}

	[Fact]
	public void TheWinnerAsksForGoldAndTheLoserPays() {
		DeclareWar(them, us);
		gameData.turn = 30;
		Relationship(us, them).unitsLostThisWar = 10;

		// Standing 2 for the winner: (2 - 0.5) * 100.
		Assert.Equal(150, PeaceTalks.Price(them, us, gameData));
		Assert.Equal(-150, PeaceTalks.Price(us, them, gameData));
	}

	[Fact]
	public void PeaceCostsMoreInLaterEras() {
		DeclareWar(them, us);
		gameData.turn = 30;
		Relationship(us, them).unitsLostThisWar = 10;
		them.eraCivilopediaName = "ERAS_Modern_Era";

		Assert.Equal(600, PeaceTalks.Price(them, us, gameData));
	}

	[Fact]
	public void AFuriousLeaderWantsMore() {
		DeclareWar(us, them);
		gameData.turn = 30;
		Relationship(them, us).attitudeMemory = 20;

		Assert.Equal(Attitude.Band.Furious, Attitude.Of(them, us, gameData));
		Assert.Equal(50, PeaceTalks.Price(them, us, gameData));
	}

	[Fact]
	public void PeaceCounterWaitsForTalksAndQuotesBothSidesWithinTheirTreasuries() {
		DeclareWar(them, us);
		TradeOffer peace = new() { partOfPeaceTreaty = true };
		Assert.Null(Negotiation.CounterOffer(gameData, them, us, peace, peace));
		gameData.turn = 30;
		Relationship(us, them).unitsLostThisWar = 10;
		us.gold = 90;
		Assert.Null(Negotiation.CounterOffer(gameData, them, us, peace, peace));
		var concession = Negotiation.CounterOffer(gameData, us, them, peace, peace).Value;
		Assert.Equal(90, concession.aiGives.gold);
		us.gold = 200;
		var price = Negotiation.CounterOffer(gameData, them, us, peace, peace).Value;
		Assert.Equal(150, price.otherGives.gold);
		Assert.True(them.WouldAcceptDealFrom(gameData, us, price.otherGives, price.aiGives));
		Assert.True(PlayerRelationship.AtWar(us, them));
		Assert.Null(peace.gold);
	}

	[Fact]
	public void ObsoletePeaceCannotTransferGoldOrRestartTheTruce() {
		us.gold = 150;
		DeclareWar(them, us);
		var paid = new TradeOffer { partOfPeaceTreaty = true, gold = 150 };
		var peace = new TradeOffer { partOfPeaceTreaty = true };
		them.ExecuteDeal(gameData, us, paid, new TradeOffer());
		Assert.True(PlayerRelationship.AtWar(us, them));
		PlayerRelationship.SignPeaceAfterWar(us, them, gameData);
		gameData.turn++;
		them.ExecuteDeal(gameData, us, paid, peace);
		Assert.Equal(150, us.gold);
		Assert.Equal(0, them.gold);
		Assert.Equal(19, Relationship(us, them).multiTurnDeals.Single().TurnsRemaining(gameData.turn));
	}

	[Fact]
	public void TheAIWantsPayingForPeaceWhenItIsWinning() {
		DeclareWar(them, us);
		gameData.turn = 30;
		Relationship(us, them).unitsLostThisWar = 10;
		TradeOffer peace() => new TradeOffer() { partOfPeaceTreaty = true };

		Assert.False(them.WouldAcceptDealFrom(gameData, us, peace(), peace()));

		TradeOffer paid = peace();
		us.gold = 150;
		paid.gold = 150;
		Assert.True(them.WouldAcceptDealFrom(gameData, us, paid, peace()));
	}

	[Fact]
	public void RefusalWindowStartsOnTheActualTurnOfTheDeclaration() {
		them.DeclareWarOn(us, 100);
		Assert.False(them.WillAcceptCommunicationFrom(us, 107));
		Assert.True(them.WillAcceptCommunicationFrom(us, 108));
		Assert.False(us.WillAcceptCommunicationFrom(them, 107));
		Assert.True(us.WillAcceptCommunicationFrom(them, 108));
	}

	[Fact]
	public void DeclarationsInEitherDirectionExtendTheTimerInPairsWithoutRolling() {
		var before = gameData.RandomState;
		foreach (var (a, b, turns) in new[] { (us, them, 8), (them, us, 8), (them, us, 16), (us, them, 16) }) {
			a.DeclareWarOn(b, gameData.turn);
			Assert.Equal(gameData.turn + turns, Relationship(a, b).refuseContactUntilTurn);
			Assert.Equal(gameData.turn + turns, Relationship(b, a).refuseContactUntilTurn);
			Assert.Equal(before, gameData.RandomState);
			gameData.turn += 20;
			PlayerRelationship.SignPeaceAfterWar(a, b, gameData);
			Assert.True(a.WillAcceptCommunicationFrom(b, gameData.turn));
			Assert.Equal(gameData.turn + 8, Relationship(a, b).refuseContactUntilTurn);
			gameData.turn += 20;
		}
	}

	[Fact]
	public void LosingLeadersCanReceiveAnEnvoyBeforeTheyCanSendOne() {
		us.isHuman = true;
		us.DeclareWarOn(them, gameData.turn);
		Assert.True(us.WillAcceptCommunicationFrom(them, gameData.turn));
		Relationship(them, us).warDamage = 9;
		Relationship(us, them).warDamage = 5;
		Assert.False(them.WillAcceptCommunicationFrom(us, 3));
		Assert.True(them.WillAcceptCommunicationFrom(us, 4));
		gameData.turn = 4;
		Assert.False(PeaceTalks.MayPropose(them, us, gameData));
		Attitude.OnUnitKilled(us, them);
		Assert.False(them.WillAcceptCommunicationFrom(us, 4));
		Assert.True(them.WillAcceptCommunicationFrom(us, 5));
		var peace = new TradeOffer { partOfPeaceTreaty = true };
		Assert.Null(Negotiation.RequiredMargin(gameData, them, us, peace, peace));
		gameData.turn = 8;
		Assert.True(PeaceTalks.MayPropose(them, us, gameData));
		PlayerRelationship.SignPeaceAfterWar(us, them, gameData);
		Assert.Equal(4, Relationship(them, us).warDamage);
		Assert.Equal(3, Relationship(us, them).warDamage);
	}

	[Fact]
	public void WearinessAndAdditionalFrontsReducePeaceDemands() {
		DeclareWar(them, us);
		gameData.turn = 30;
		Relationship(us, them).unitsLostThisWar = 10;
		Relationship(them, us).warWearinessPoints = WarWeariness.TOLERATED_POINTS + 25;
		Assert.Equal(150, PeaceTalks.Price(them, us, gameData));
		them.government.warWeariness = 2;
		int weary = PeaceTalks.Price(them, us, gameData).Value;
		Assert.InRange(weary, 1, 149);
		DeclareWar(bystander, them);
		Assert.True(PeaceTalks.Price(them, us, gameData) < weary);
	}

	[Fact]
	public void PennilessOpponentCannotGetUnpaidPeaceButStalematesEventuallyEnd() {
		DeclareWar(them, us);
		gameData.turn = 30;
		Relationship(us, them).unitsLostThisWar = 10;
		us.gold = 0;
		them.gold = 20;
		PlayerAI.MaybeMakePeaceWithOtherAIs(us, gameData);
		Assert.True(PlayerRelationship.AtWar(us, them));
		gameData.turn = 4 * Trade.DealDuration(gameData);
		PlayerAI.MaybeMakePeaceWithOtherAIs(us, gameData);
		Assert.True(PlayerRelationship.AtPeace(us, them));
		Assert.Equal(20, them.gold);
		Assert.Equal(0, us.gold);
	}

	[Fact]
	public void LockedWarCannotBeNegotiatedAway() {
		DeclareWar(them, us);
		gameData.turn = 100;
		us.alliance = new Alliance(1, "Left");
		them.alliance = new Alliance(2, "Right");
		gameData.allianceWars.Add(us.alliance, them.alliance);
		Assert.Null(PeaceTalks.Price(them, us, gameData));
		Assert.False(PeaceTalks.Accepts(them, us, gameData, 1000, 0));
	}

	[Fact]
	public void AIsAgreeOnPeaceAndTheLoserPays() {
		DeclareWar(them, us);
		gameData.turn = 30;
		Relationship(us, them).unitsLostThisWar = 10;
		us.gold = 1000;
		them.gold = 0;

		PlayerAI.MaybeMakePeaceWithOtherAIs(us, gameData);

		Assert.True(PlayerRelationship.AtPeace(us, them));
		Assert.Equal(850, us.gold);
		Assert.Equal(150, them.gold);
	}

	[Fact]
	public void AIsKeepFightingWhileTheAggressorIsEager() {
		DeclareWar(them, us);
		gameData.turn = 2;

		PlayerAI.MaybeMakePeaceWithOtherAIs(us, gameData);

		Assert.True(PlayerRelationship.AtWar(us, them));
	}

	[Fact]
	public void AnAIThatIsLosingOffersAHumanGold() {
		us.isHuman = true;
		DeclareWar(them, us);
		gameData.turn = 30;
		Relationship(them, us).unitsLostThisWar = 10;
		them.gold = 100;

		var offer = PlayerAI.PeaceOfferFor(them, us, gameData);

		Assert.NotNull(offer);
		Assert.True(offer.Value.aiWants.partOfPeaceTreaty);
		Assert.Null(offer.Value.aiWants.gold);
		Assert.Equal(100, offer.Value.aiGives.gold);
	}

	[Fact]
	public void AnAIThatIsWinningAsksAHumanForWhatTheyCanPay() {
		us.isHuman = true;
		DeclareWar(them, us);
		gameData.turn = 30;
		Relationship(us, them).unitsLostThisWar = 10;

		us.gold = 100;
		Assert.Null(PlayerAI.PeaceOfferFor(them, us, gameData));

		us.gold = 200;
		var offer = PlayerAI.PeaceOfferFor(them, us, gameData);
		Assert.NotNull(offer);
		Assert.Equal(150, offer.Value.aiWants.gold);
	}

	[Fact]
	public void AnAIDoesntRepeatAPeaceOfferEveryTurn() {
		us.isHuman = true;
		DeclareWar(them, us);
		gameData.turn = 30;
		Relationship(them, us).lastPeaceProposalTurn = 25;

		Assert.Null(PlayerAI.PeaceOfferFor(them, us, gameData));

		gameData.turn = 25 + PlayerAI.TURNS_BETWEEN_PEACE_OFFERS;
		Assert.NotNull(PlayerAI.PeaceOfferFor(them, us, gameData));
	}
}
