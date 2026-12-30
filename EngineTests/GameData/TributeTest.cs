using System.Threading.Tasks;
using C7Engine;
using C7GameData;
using Xunit;

namespace EngineTests.GameData;

public class TributeTest {
	private readonly C7GameData.GameData gameData;
	private readonly Player bully;
	private readonly Player victim;
	private readonly Tech bronze = new() { id = ID.FromString("tech-901"), Name = "Bronze Working", Cost = 10 };

	public TributeTest() {
		gameData = new C7GameData.GameData() {
			gameDifficulty = new Difficulty() { AiCostFactor = 10 },
			rules = new Rules() { DefaultDealDuration = 20 },
			map = new GameMap() { techRate = 240 },
		};
		gameData.techs.Add(bronze);
		EngineStorage.InitializeGameDataForTests(gameData);
		EngineStorage.messagesToUI.Clear();
		bully = MakePlayer("bully", 1);
		victim = MakePlayer("victim", 2);
		gameData.players.AddRange([bully, victim]);
		bully.EnsureRelationshipExists(victim);

		// The bully is much stronger, and doesn't like the victim.
		for (int i = 0; i < 3; ++i) {
			bully.units.Add(Warrior(bully));
		}
		bully.playerRelationships[victim.id].attitudeMemory = 5;
	}

	private static Player MakePlayer(string name, int number) {
		return new Player() {
			id = ID.FromString($"Player-{number}"),
			civilization = new Civilization(name),
			government = new Government() { name = "Despotism" },
		};
	}

	private static MapUnit Warrior(Player owner) {
		return new MapUnit(ID.None("unit")) {
			owner = owner,
			location = Tile.NONE,
			unitType = new UnitPrototype() { name = "Warrior", attack = 1, defense = 1 },
			experienceLevel = new ExperienceLevel("regular", "Regular", baseHitPoints: 3, retreatChance: 0, promotionChance: 0),
		};
	}

	[Fact]
	public void TheStrongDemandATechFromTheWeakTheyDislike() {
		victim.knownTechs.Add(bronze.id);

		TradeOffer demand = Tribute.DemandFor(bully, victim, gameData);

		Assert.Equal(new[] { bronze }, demand.techs);
		Assert.Null(demand.gold);
	}

	[Fact]
	public void NoUltimatumInTheSameTurnAsARenewalOffer() {
		victim.gold = 300;
		bully.playerRelationships[victim.id].lastRenewalTurn = gameData.turn;
		Assert.Null(Tribute.DemandFor(bully, victim, gameData));
		gameData.turn++;
		Assert.NotNull(Tribute.DemandFor(bully, victim, gameData));
	}

	[Fact]
	public void WithoutATechToTakeTheyAskForGold() {
		victim.gold = 300;

		Assert.Equal(100, Tribute.DemandFor(bully, victim, gameData).gold);

		victim.gold = 30;
		Assert.Null(Tribute.DemandFor(bully, victim, gameData));
	}

	[Fact]
	public void NoDemandsFromEqualsFriendsPartnersOrTooOften() {
		victim.gold = 300;

		victim.units.Add(Warrior(victim));
		victim.units.Add(Warrior(victim));
		Assert.Null(Tribute.DemandFor(bully, victim, gameData));
		victim.units.Clear();

		bully.playerRelationships[victim.id].attitudeMemory = 0;
		Assert.Null(Tribute.DemandFor(bully, victim, gameData));
		bully.civilization.aggression = 2;
		Assert.NotNull(Tribute.DemandFor(bully, victim, gameData));

		bully.playerRelationships[victim.id].lastTributeDemandTurn = 0;
		gameData.turn = Tribute.TurnsBetweenDemands - 1;
		Assert.Null(Tribute.DemandFor(bully, victim, gameData));
		gameData.turn = Tribute.TurnsBetweenDemands;
		Assert.NotNull(Tribute.DemandFor(bully, victim, gameData));

		TradeOffer passage = new() { rightOfPassage = true };
		bully.ExecuteDeal(gameData, victim, passage, passage);
		Assert.Null(Tribute.DemandFor(bully, victim, gameData));
	}

	[Fact]
	public void PayingHandsTheTributeOver() {
		victim.knownTechs.Add(bronze.id);
		victim.gold = 100;

		Tribute.Pay(gameData, bully, victim, new TradeOffer() { gold = 150, techs = { bronze } });

		Assert.Contains(bronze.id, bully.knownTechs);
		Assert.Equal(100, bully.gold);
		Assert.Equal(0, victim.gold);
	}

	[Fact]
	public void ARefusalEndsInWarOrACalledBluff() {
		bully.government.warWeariness = 2;
		Tribute.Refused(gameData, bully, victim);
		Assert.True(PlayerRelationship.AtPeace(bully, victim));
		Assert.Equal(6, bully.playerRelationships[victim.id].attitudeMemory);

		bully.government.warWeariness = 0;
		Tribute.Refused(gameData, bully, victim);
		Assert.True(PlayerRelationship.AtWar(bully, victim));
		Assert.Equal(7, bully.playerRelationships[victim.id].attitudeMemory);
	}

	private class RankRoll(int roll, int expectedRank) : System.Random {
		public override int Next(int maxValue) {
			Assert.Equal(expectedRank, maxValue);
			return roll;
		}
	}

	[Theory]
	[InlineData(0, 0, 0, 0, true)]
	[InlineData(0, 1, 0, 0, false)]
	[InlineData(1, 1, 0, 0, true)]
	[InlineData(1, 1, 2, 1, false)]
	[InlineData(1, 1, 2, 2, true)]
	[InlineData(1, 2, 0, 5, false)]
	public void EscalationUsesRankGovernmentAndNetDamage(int roll, int weariness, int lost, int inflicted, bool war) {
		bully.government.warWeariness = weariness;
		bully.playerRelationships[victim.id].warDamage = lost;
		victim.playerRelationships[bully.id].warDamage = inflicted;
		var rng = C7GameData.GameData.rng;
		try {
			C7GameData.GameData.rng = new RankRoll(roll, 2);
			Assert.Equal(war, Tribute.Escalates(gameData, bully, victim));
		} finally {
			C7GameData.GameData.rng = rng;
		}
	}

	[Fact]
	public void ARefusalChangesTheBandBeforeTheDecision() {
		bully.playerRelationships[victim.id].attitudeMemory = 0;
		Tribute.Refused(gameData, bully, victim);
		Assert.True(PlayerRelationship.AtWar(bully, victim));
	}

	[Fact]
	public void AnAIGivesInOnlyToTheMuchStronger() {
		bully.gold = 100;
		bully.government.warWeariness = 2;
		TradeOffer demand = new() { gold = 50 };

		Assert.False(Tribute.DemandFromAI(gameData, victim, bully, demand));
		Assert.Equal(100, bully.gold);
		Assert.Equal(Tribute.DemandResentment, bully.playerRelationships[victim.id].attitudeMemory - 5);

		victim.gold = 100;
		Assert.True(Tribute.DemandFromAI(gameData, bully, victim, new TradeOffer() { gold = 50 }));
		Assert.Equal(50, victim.gold);
		Assert.Equal(150, bully.gold);
	}

	[Fact]
	public void DemandsUseOneCooldownWhetherAcceptedOrRefusedAndNeverCountAsGifts() {
		victim.gold = 300;
		TradeOffer demand = new() { gold = 100 };
		var target = victim.playerRelationships[bully.id];
		Assert.True(Tribute.DemandFromAI(gameData, bully, victim, demand));
		Assert.Equal(0, bully.playerRelationships[victim.id].giftGold);
		Assert.Equal(5, bully.playerRelationships[victim.id].attitudeMemory);
		Assert.False(Tribute.DemandFromAI(gameData, bully, victim, demand));
		Assert.Equal(200, victim.gold);
		Assert.Equal(Tribute.DemandResentment, target.attitudeMemory);
		gameData.turn += Tribute.TurnsBetweenDemands;
		Assert.False(Tribute.DemandFromAI(gameData, bully, victim, new() { gold = 200 }));
		Assert.Equal(200, victim.gold);
		Assert.False(Tribute.DemandFromAI(gameData, bully, victim, demand));
		Assert.Equal(2 * Tribute.DemandResentment, target.attitudeMemory);
	}

	[Fact]
	public void DemandsCannotOverrideTrucesOrLockedPeace() {
		victim.gold = 300;
		bully.playerRelationships[victim.id].attitudeMemory = 30;
		bully.DeclareWarOn(victim, gameData.turn);
		PlayerRelationship.SignPeaceAfterWar(bully, victim, gameData);
		void CheckPeace() {
			Assert.Null(Tribute.DemandFor(bully, victim, gameData));
			Assert.False(Tribute.DemandFromAI(gameData, victim, bully, new() { gold = 20 }));
			Tribute.Refused(gameData, bully, victim);
			Assert.True(PlayerRelationship.AtPeace(bully, victim));
		}
		CheckPeace();
		gameData.turn += Trade.DealDuration(gameData);
		Assert.NotNull(Tribute.DemandFor(bully, victim, gameData));
		victim.alliance = bully.alliance = new Alliance(1, "League");
		CheckPeace();
	}

	[Fact]
	public void TributeCannotTransferCreditOrMissingGoods() {
		victim.gold = 100;
		Assert.False(Tribute.DemandFromAI(gameData, bully, victim, new() { goldPerTurn = 5 }));
		Assert.False(Tribute.DemandFromAI(gameData, bully, victim, new() { techs = { bronze } }));
		Assert.False(Tribute.DemandFromAI(gameData, bully, victim, new() { gold = 101 }));
		Assert.Equal(-1, bully.playerRelationships[victim.id].lastTributeDemandTurn);
		Assert.Equal(0, victim.playerRelationships[bully.id].attitudeMemory);
		Assert.DoesNotContain(bronze.id, bully.knownTechs);
		victim.gold = 0;
		Tribute.Pay(gameData, bully, victim, new() { gold = 30 });
		Assert.Equal(0, bully.gold);
		Assert.Equal(0, victim.gold);
	}

	[Fact]
	public void AFuriousAIAnswersADemandWithWar() {
		bully.gold = 100;
		bully.playerRelationships[victim.id].attitudeMemory = 20;

		Assert.False(Tribute.DemandFromAI(gameData, victim, bully, new TradeOffer() { gold = 10 }));

		Assert.True(PlayerRelationship.AtWar(bully, victim));
	}

	[Fact]
	public async Task AnAIPicksOnAWeakerAI() {
		victim.gold = 300;

		await PlayerAI.MaybeDemandTribute(bully, gameData);

		Assert.Equal(gameData.turn, bully.playerRelationships[victim.id].lastTributeDemandTurn);
		// The victim is much weaker and doesn't hate the bully: it pays.
		Assert.Equal(200, victim.gold);
		Assert.Equal(100, bully.gold);
	}
}
