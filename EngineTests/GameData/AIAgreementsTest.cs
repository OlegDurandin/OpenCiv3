using System.Collections.Generic;
using System.Linq;
using C7Engine;
using C7GameData;
using EngineTests.Utils;
using Xunit;

namespace EngineTests.GameData;

// Agreements the AIs make among themselves, in a real generated game.
public class AIAgreementsTest : IClassFixture<SaveGameFixture> {
	private readonly C7GameData.GameData gameData;
	private readonly Player us;
	private readonly Player partner;
	private readonly Player enemy;

	public AIAgreementsTest(SaveGameFixture fixture) {
		gameData = fixture.saveGame.Clone().ToGameData(fixture.behaviors);
		EngineStorage.InitializeGameDataForTests(gameData);
		EngineStorage.messagesToUI.Clear();

		List<Player> ais = gameData.players.Where(p => !p.isHuman && !p.isBarbarians).ToList();
		(us, partner, enemy) = (ais[0], ais[1], ais[2]);
		foreach (Player a in new[] { us, partner, enemy }) {
			foreach (Player b in new[] { us, partner, enemy }.Where(b => b != a)) {
				a.EnsureRelationshipExists(b);
			}
		}

		Tile partnerSite = gameData.map.tiles.First(t => IsFreeLand(t) && t.neighbors.Values.All(n => n != Tile.NONE && n.IsLand()));
		CityInteractions.BuildCity(partnerSite, partner, "Partner Town");
		Tile enemySite = gameData.map.tiles.First(t => IsFreeLand(t) && t.DistanceTo(partnerSite) == 3 && t.continent == partnerSite.continent);
		CityInteractions.BuildCity(enemySite, enemy, "Enemy Town");
		Tile ourSite = gameData.map.tiles.First(t => IsFreeLand(t) && t.DistanceTo(partnerSite) >= 10 && t.DistanceTo(enemySite) >= 10);
		CityInteractions.BuildCity(ourSite, us, "Our Town");

		us.playerRelationships[partner.id].hasEmbassy = true;
		foreach (Tech t in gameData.techs.Where(t => t.EnablesRightOfPassage || t.EnablesMutualProtection || t.EnablesTradeEmbargoes)) {
			us.knownTechs.Add(t.id);
		}
		Befriend(us, partner);
		Befriend(partner, us);
	}

	private bool IsFreeLand(Tile t) => t.IsLand() && t.IsAllowCities() && t.cityAtTile == null && t.unitsOnTile.Count == 0
		&& t.OwningPlayer() == null;

	private static void Befriend(Player a, Player b) => a.playerRelationships[b.id].attitudeMemory = -100;

	[Fact]
	public void FriendsSignAPactForNothing() {
		TradeOffer signed = PlayerAI.MaybeMakeAgreementWithAIs(us, gameData);

		Assert.True(signed.mutualProtection);
		Assert.True(Treaties.Has(us, partner, DealSubType.MutualProtectionPact));
	}

	[Theory]
	[InlineData("witnesses", true)]
	[InlineData("only one witness", false)]
	[InlineData("no military lead", false)]
	[InlineData("unreliable", false)]
	[InlineData("truce", false)]
	[InlineData("human partner", false)]
	public void PoliteNeighborsPrepareForADominantAggressor(string reason, bool expected) {
		if (reason != "no military lead") {
			var tank = gameData.unitPrototypes.Single(t => t.name == "Tank");
			gameData.SpawnUnit(enemy, tank, enemy.cities.Single().location);
		}
		if (reason == "truce") {
			enemy.DeclareWarOn(partner, gameData.turn);
			PlayerRelationship.SignPeaceAfterWar(partner, enemy, gameData);
		}
		if (reason == "human partner") partner.isHuman = true;
		if (reason == "unreliable") partner.dealsBroken = 1;
		foreach (var (a, b) in new[] { (us, partner), (partner, us) }) {
			var relation = a.playerRelationships[b.id];
			// Remove the friendship fixture before measuring the baseline.
			// A clamped score cannot be used to undo the full memory.
			relation.attitudeMemory = 0;
			relation.attitudeMemory = -3 - Attitude.Points(a, b, gameData);
			Assert.Equal(Attitude.Band.Polite, Attitude.Of(a, b, gameData));
			if (reason != "only one witness" || a == us)
				a.playerRelationships[enemy.id].warDeclarationsWitnessed = 1;
		}
		PlayerAI.MaybeMakeAgreementWithAIs(us, gameData);
		Assert.Equal(expected, Treaties.Has(us, partner, DealSubType.MutualProtectionPact));
		Assert.True(us.IsAtPeaceWith(enemy));
		Assert.True(partner.IsAtPeaceWith(enemy));
		if (expected) {
			enemy.DeclareWarOn(us, gameData.turn);
			Assert.False(PlayerRelationship.AtWar(partner, enemy));
			Treaties.OnAttack(enemy, us, us.cities.Single().location, gameData);
			Assert.True(PlayerRelationship.AtWar(partner, enemy));
		}
	}

	[Fact]
	public void AtWarAnAIGetsPassageTowardsItsEnemy() {
		Assert.False(PlayerAI.LeadsToAnEnemy(us, partner, gameData));
		us.DeclareWarOn(enemy, gameData.turn);
		Assert.True(PlayerAI.LeadsToAnEnemy(us, partner, gameData));

		TradeOffer signed = PlayerAI.MaybeMakeAgreementWithAIs(us, gameData);

		Assert.True(signed.rightOfPassage);
		Assert.True(Treaties.Has(us, partner, DealSubType.RightOfPassage));
		Assert.False(Trespass.WouldTrespass(us, partner));
	}

	[Fact]
	public void NoOneSignsWithACivItResents() {
		partner.playerRelationships[us.id].attitudeMemory = 100;

		Assert.Null(PlayerAI.MaybeMakeAgreementWithAIs(us, gameData));
		Assert.Empty(Treaties.AgreementsBetween(us, partner));
	}
}
