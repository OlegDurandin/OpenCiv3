using C7Engine;
using C7GameData;
using Xunit;

namespace EngineTests.GameData;

public class ForeignRelationsTest {
	private readonly C7GameData.GameData gameData;
	private readonly Player us;
	private readonly Player them;
	private readonly Player other;
	private readonly Player stranger;

	public ForeignRelationsTest() {
		gameData = new C7GameData.GameData() {
			gameDifficulty = new Difficulty(),
			rules = new Rules() { DefaultDealDuration = 20 },
		};
		EngineStorage.InitializeGameDataForTests(gameData);
		EngineStorage.messagesToUI.Clear();
		us = MakePlayer("us", 1);
		them = MakePlayer("them", 2);
		other = MakePlayer("other", 3);
		stranger = MakePlayer("stranger", 4);
		gameData.players.AddRange([us, them, other, stranger]);
		us.EnsureRelationshipExists(them);
		us.EnsureRelationshipExists(other);
		them.EnsureRelationshipExists(other);
	}

	private static Player MakePlayer(string name, int number) {
		return new Player() {
			id = ID.FromString($"Player-{number}"),
			civilization = new Civilization(name),
			government = new Government() { name = name },
		};
	}

	[Fact]
	public void OnlyTheCivsWeHaveMetAreListed() {
		Assert.Equal(new[] { them, other }, ForeignRelations.KnownCivs(us, gameData));
	}

	[Fact]
	public void WarsAndAlliancesLinkCivs() {
		Assert.Equal(ForeignRelations.Link.None, ForeignRelations.Between(them, other));

		them.DeclareWarOn(other, gameData.turn);
		Assert.Equal(ForeignRelations.Link.War, ForeignRelations.Between(them, other));
		Assert.Equal(new[] { other }, ForeignRelations.EnemiesOf(them, us, gameData));

		TradeOffer pact = new() { mutualProtection = true };
		us.ExecuteDeal(gameData, them, pact, pact);
		Assert.Equal(ForeignRelations.Link.Alliance, ForeignRelations.Between(us, them));
	}

	[Fact]
	public void DetailsNeedAnEmbassy() {
		Assert.False(ForeignRelations.CanSeeDetails(us, them));

		us.playerRelationships[them.id].hasEmbassy = true;
		Assert.True(ForeignRelations.CanSeeDetails(us, them));
		Assert.False(ForeignRelations.CanSeeDetails(them, us));
	}

	[Fact]
	public void DealsAreSeenFromOurSide() {
		TradeOffer gold = new() { goldPerTurn = 5 };
		us.ExecuteDeal(gameData, them, gold, new TradeOffer());

		var deal = Assert.Single(ForeignRelations.DealsBetween(us, them));
		Assert.False(deal.viewerGives);
		Assert.Equal(5, deal.deal.goldPerTurn);
		Assert.True(Assert.Single(ForeignRelations.DealsBetween(them, us)).viewerGives);
	}
}
