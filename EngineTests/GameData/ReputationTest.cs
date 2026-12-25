using System.Collections.Generic;
using System.Linq;
using C7Engine;
using C7GameData;
using C7GameData.Save;
using EngineTests.Utils;
using Xunit;

namespace EngineTests.GameData;

// Breaking one's word, and the credit it costs (see Reputation).
public class ReputationTest : IClassFixture<SaveGameFixture> {
	private readonly SaveGameFixture fixture;
	private readonly C7GameData.GameData gameData;
	private readonly Player ai;
	private readonly Player other;

	public ReputationTest(SaveGameFixture fixture) {
		this.fixture = fixture;
		gameData = fixture.saveGame.Clone().ToGameData(fixture.behaviors);
		EngineStorage.InitializeGameDataForTests(gameData);
		EngineStorage.messagesToUI.Clear();
		List<Player> ais = gameData.players.Where(p => !p.isHuman && !p.isBarbarians).ToList();
		(ai, other) = (ais[0], ais[1]);
		ai.EnsureRelationshipExists(other);
		other.EnsureRelationshipExists(ai);
	}

	[Fact]
	public void AWarThatBreaksAnAgreementBreaksOnesWord() {
		Treaties.Sign(gameData, ai, other, new TradeOffer { rightOfPassage = true });

		other.DeclareWarOn(ai, gameData.turn);

		Assert.Equal(1, other.dealsBroken);
		Assert.False(Reputation.TrustedWithCredit(other));
		Assert.Equal(0, ai.dealsBroken);
	}

	[Fact]
	public void TheNextMarkFadesFiftyTurnsAfterTheLast() {
		Assert.Equal(0, Reputation.TurnsUntilAMarkFades(other, gameData.turn));
		Treaties.Sign(gameData, ai, other, new TradeOffer { rightOfPassage = true });
		other.DeclareWarOn(ai, gameData.turn);

		Assert.Equal(Reputation.MarkFadesAfterTurns, Reputation.TurnsUntilAMarkFades(other, gameData.turn));
		Assert.Equal(10, Reputation.TurnsUntilAMarkFades(other, gameData.turn + Reputation.MarkFadesAfterTurns - 10));
	}

	[Fact]
	public void AWarWithNothingSignedKeepsOnesWord() {
		other.DeclareWarOn(ai, gameData.turn);

		Assert.Equal(0, other.dealsBroken);
	}

	[Fact]
	public void NoCreditForAnOathBreaker() {
		other.gold = 1000;
		CityInteractions.BuildCity(gameData.map.tiles.First(t => t.IsLand() && t.IsAllowCities() && t.unitsOnTile.Count == 0), other, "Capital");
		other.taxRate = 10;
		other.scienceRate = 0;
		Assert.True(Trade.MaxGoldPerTurn(other) >= 1);
		TradeOffer credit = new() { goldPerTurn = 1 };
		TradeOffer cash = new() { gold = 300 };
		TradeOffer forIt = new() { gold = 10 };
		ai.gold = 1000;
		Assert.True(ai.WouldAcceptDealFrom(gameData, other, credit, forIt));

		other.dealsBroken = 1;

		Assert.False(ai.WouldAcceptDealFrom(gameData, other, credit, forIt));
		Assert.True(ai.WouldAcceptDealFrom(gameData, other, cash, forIt));
	}

	[Fact]
	public void TheAIAsksAnOathBreakerForNoPaymentsOverTime() {
		other.gold = 0;
		other.dealsBroken = 1;
		TradeOffer aiGives = new() { gold = 100 };

		TradeOffer wants = Negotiation.WhatDoYouWant(gameData, ai, other, aiGives);

		Assert.True(wants == null || !Reputation.IsCredit(wants));
	}

	[Fact]
	public void BlackMarksFadeWhenOneKeepsOnesWord() {
		Reputation.OnWordBroken(other, "test");
		Reputation.OnWordBroken(other, "test");
		int broken = gameData.turn;

		gameData.turn = broken + Reputation.MarkFadesAfterTurns - 1;
		Reputation.DoTurn(gameData);
		Assert.Equal(2, other.dealsBroken);

		gameData.turn = broken + Reputation.MarkFadesAfterTurns;
		Reputation.DoTurn(gameData);
		Assert.Equal(1, other.dealsBroken);

		gameData.turn += Reputation.MarkFadesAfterTurns;
		Reputation.DoTurn(gameData);
		Assert.True(Reputation.TrustedWithCredit(other));
	}

	[Fact]
	public void CreditDependsOnContactAndWarWithVictimEvenAfterReload() {
		var victim = gameData.players.First(p => p.isHuman);
		other.EnsureRelationshipExists(victim);
		Treaties.Sign(gameData, other, victim, new TradeOffer { rightOfPassage = true });
		other.DeclareWarOn(victim, gameData.turn);
		TradeOffer installments = new() { goldPerTurn = 1 };
		TradeOffer cash = new() { gold = 10 };
		Assert.True(Reputation.RefusesCredit(victim, other, installments, cash));
		Assert.False(Reputation.RefusesCredit(ai, other, installments, cash));
		ai.EnsureRelationshipExists(victim);
		Assert.True(Reputation.RefusesCredit(ai, other, installments, cash));
		Assert.False(PeaceTalks.CanPromisePayments(other, ai, gameData));

		var loaded = SaveGame.FromGameData(gameData).Clone().ToGameData(fixture.behaviors);
		EngineStorage.InitializeGameDataForTests(loaded);
		var observer = loaded.players.Single(p => p.id == ai.id);
		var debtor = loaded.players.Single(p => p.id == other.id);
		var injured = loaded.players.Single(p => p.id == victim.id);
		Assert.True(Reputation.RefusesCredit(observer, debtor, installments, cash));
		observer.DeclareWarOn(injured, loaded.turn);
		Assert.False(Reputation.RefusesCredit(observer, debtor, installments, cash));
		PlayerRelationship.SignPeaceAfterWar(observer, injured, loaded);
		Assert.True(Reputation.RefusesCredit(observer, debtor, installments, cash));
	}

	[Fact]
	public void OldMarksFadeBeforeNamedVictims() {
		other.dealsBroken = 1;
		Reputation.OnWordBroken(other, "broken promise", ai);
		gameData.turn += Reputation.MarkFadesAfterTurns;
		Reputation.DoTurn(gameData);
		Assert.Equal(1, Reputation.KnownBreaches(other, ai));
		Assert.Equal(0, Reputation.KnownBreaches(other, gameData.players.First(p => p.isHuman)));
		gameData.turn += Reputation.MarkFadesAfterTurns;
		Reputation.DoTurn(gameData);
		Assert.Empty(other.brokenDealPartners);
	}

	[Theory]
	[InlineData(true, false, false, 1)]
	[InlineData(false, false, false, 0)]
	[InlineData(true, true, false, 0)]
	[InlineData(true, false, true, 0)]
	public void PactWarOnlyCostsCreditForLiveObligations(bool outbound, bool expired, bool forImports, int marks) {
		Trade.Give(gameData, outbound ? other : ai, outbound ? ai : other, new TradeOffer { goldPerTurn = 2 }, forImports);
		if (expired) gameData.turn += Trade.DealDuration(gameData);
		other.DeclareWarOn(ai, gameData.turn, honoringTreaty: true);
		Assert.Equal(marks, other.dealsBroken);
		Assert.Equal(0, ai.dealsBroken);
	}

	[Theory]
	[InlineData(true, 1)]
	[InlineData(false, 0)]
	public void EmbargoOnlyBlamesTheSignatoryCuttingPromisedExports(bool outbound, int marks) {
		var partner = gameData.players.First(p => p.isHuman);
		partner.EnsureRelationshipExists(other);
		partner.EnsureRelationshipExists(ai);
		PlayerRelationship.RegisterMultiTurnDeal(other, ai, new MultiTurnDeal(DealType.Resource, DealSubType.ResourcePerTurn,
			outbound ? DealDetails.Outbound : DealDetails.Inbound, 0, "Iron", 20, gameData.turn));
		Treaties.Sign(gameData, other, partner, new TradeOffer { embargoAgainst = ai });
		Assert.Equal(marks, other.dealsBroken);
		Assert.Equal(0, ai.dealsBroken);
		Assert.Equal(0, partner.dealsBroken);
	}

	[Fact]
	public void ReputationIsSaved() {
		other.dealsBroken = 2;
		other.abusedRightOfPassage = true;

		C7GameData.GameData loaded = SaveGame.FromGameData(gameData).Clone().ToGameData(fixture.behaviors);

		Assert.Equal(2, loaded.players.Find(p => p.id == other.id).dealsBroken);
		Assert.True(loaded.players.Find(p => p.id == other.id).abusedRightOfPassage);
	}
}
