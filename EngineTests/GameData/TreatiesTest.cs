using System.Linq;
using C7Engine;
using C7GameData;
using Xunit;

namespace EngineTests.GameData;

public class TreatiesTest {
	private readonly C7GameData.GameData gameData;
	private readonly Player us;
	private readonly Player them;
	private readonly Player enemy;
	private readonly Player bystander;
	private readonly Tech writing = new() { id = ID.FromString("tech-901"), Name = "Writing", EnablesDiplomats = true, EnablesMilitaryAlliances = true };
	private readonly Tech mapMaking = new() { id = ID.FromString("tech-902"), Name = "Map Making", EnablesRightOfPassage = true };
	private readonly Tech nationalism = new() { id = ID.FromString("tech-903"), Name = "Nationalism", EnablesMutualProtection = true, EnablesTradeEmbargoes = true };

	public TreatiesTest() {
		gameData = new C7GameData.GameData() {
			gameDifficulty = new Difficulty(),
			rules = new Rules() { DefaultDealDuration = 20 },
		};
		gameData.techs.AddRange([writing, mapMaking, nationalism]);
		EngineStorage.InitializeGameDataForTests(gameData);
		EngineStorage.messagesToUI.Clear();
		us = MakePlayer("us", 1);
		them = MakePlayer("them", 2);
		enemy = MakePlayer("enemy", 3);
		bystander = MakePlayer("bystander", 4);
		gameData.players.AddRange([us, them, enemy, bystander]);
		foreach (Player a in gameData.players) {
			foreach (Player b in gameData.players) {
				a.EnsureRelationshipExists(b);
			}
		}
	}

	private static Player MakePlayer(string name, int number) {
		return new Player() {
			id = ID.FromString($"Player-{number}"),
			civilization = new Civilization(name),
			government = new Government() { name = "Despotism" },
		};
	}

	private void Know(Player p, params Tech[] techs) {
		foreach (Tech t in techs) {
			p.knownTechs.Add(t.id);
		}
	}

	private void Embassy(Player owner, Player host) {
		owner.playerRelationships[host.id].hasEmbassy = true;
	}

	private static void Arm(Player player, int attack) {
		player.units.Add(new MapUnit(ID.FromString($"unit-{player.units.Count + 1}")) {
			owner = player, unitType = new UnitPrototype { attack = attack, defense = 1 },
			experienceLevel = new ExperienceLevel("regular", "Regular", 3, 0, 0),
			location = Tile.NONE,
		});
	}

	private void Invite(params Player[] partners) {
		Know(us, writing);
		us.DeclareWarOn(enemy, gameData.turn);
		foreach (var partner in partners) {
			Embassy(us, partner);
			partner.playerRelationships[enemy.id].attitudeMemory = 20;
			partner.playerRelationships[us.id].giftGold = 50;
		}
	}

	[Fact]
	public void SmallerPowersCanFormAThreeWayAllianceAgainstAMilitaryLeader() {
		Invite(them, bystander);
		Arm(us, 2);
		Arm(them, 2);
		Arm(bystander, 2);
		Arm(enemy, 6);
		Assert.True(them.CalculateMilitaryStrength() * 2 < enemy.CalculateMilitaryStrength());
		PlayerAI.MaybeRecruitAllies(us, gameData);
		Assert.Single(new[] { them, bystander }.Where(p => Treaties.AlliedAgainst(us, p, enemy)));
		PlayerAI.MaybeRecruitAllies(us, gameData);
		Assert.All(new[] { them, bystander }, p => {
			Assert.True(Treaties.AlliedAgainst(us, p, enemy));
			Assert.True(PlayerRelationship.AtWar(p, enemy));
		});
	}

	[Fact]
	public void BalancedWarDoesNotRecruitASecondAlly() {
		Invite(them, bystander);
		PlayerAI.MaybeRecruitAllies(us, gameData);
		PlayerAI.MaybeRecruitAllies(us, gameData);
		Assert.Single(new[] { them, bystander }.Where(p => Treaties.AlliedAgainst(us, p, enemy)));
	}

	[Fact]
	public void ACoalitionStillNeedsEnoughCombinedStrengthAndAnExistingWar() {
		Invite(them);
		Arm(enemy, 6);
		TradeOffer join = new() { allianceAgainst = enemy };
		Assert.Null(Treaties.Price(them, us, join, gameData));
		Arm(us, 2);
		Arm(them, 2);
		Assert.Equal(0, Treaties.Price(them, us, join, gameData));
		PlayerRelationship.SignPeaceAfterWar(us, enemy, gameData);
		Assert.Null(Treaties.Price(them, us, join, gameData));
	}

	[Fact]
	public void RecruitmentPrefersAnEffectivePartnerOverTheFirstWillingOne() {
		Invite(them, bystander);
		Arm(bystander, 5);
		PlayerAI.MaybeRecruitAllies(us, gameData);
		Assert.True(Treaties.AlliedAgainst(us, bystander, enemy));
		Assert.True(PlayerRelationship.AtPeace(them, enemy));
	}

	[Fact]
	public void AllianceCannotBypassRecentPeaceEvenForAFuriousPartner() {
		Invite(them);
		enemy.DeclareWarOn(them, gameData.turn);
		gameData.turn = 10;
		PlayerRelationship.SignPeaceAfterWar(them, enemy, gameData);
		TradeOffer join = new() { allianceAgainst = enemy };
		Assert.Null(Treaties.Price(them, us, join, gameData));
		PlayerAI.MaybeRecruitAllies(us, gameData);
		Assert.True(PlayerRelationship.AtPeace(them, enemy));
		gameData.turn += gameData.rules.DefaultDealDuration;
		Assert.Equal(0, Treaties.Price(them, us, join, gameData));
	}

	[Fact]
	public void RecruitmentRespectsMilitaryBudgetAndNeverEnlistsAHumanAutomatically() {
		Invite(them, bystander);
		bystander.isHuman = true;
		them.playerRelationships[enemy.id].attitudeMemory = 5;
		us.gold = 199;
		PlayerAI.MaybeRecruitAllies(us, gameData);
		Assert.True(PlayerRelationship.AtPeace(them, enemy));
		Assert.True(PlayerRelationship.AtPeace(bystander, enemy));
		us.gold = 200;
		PlayerAI.MaybeRecruitAllies(us, gameData);
		Assert.True(Treaties.AlliedAgainst(us, them, enemy));
		Assert.Equal(100, us.gold);
	}

	private int Points(Player ai, Player other) => Attitude.Points(ai, other, gameData);

	private void Sign(TradeOffer agreements) {
		us.ExecuteDeal(gameData, them, agreements, agreements);
	}

	[Fact]
	public void AgreementsNeedAnEmbassyOnEitherSide() {
		Know(us, writing, mapMaking, nationalism);
		Assert.False(Treaties.Available(gameData, us, them).Any);

		Embassy(them, us);
		Treaties.Options options = Treaties.Available(gameData, us, them);

		Assert.True(options.rightOfPassage);
		Assert.True(options.mutualProtection);
		Assert.Equal(new[] { enemy, bystander }, options.allianceTargets);
		Assert.Equal(new[] { enemy, bystander }, options.embargoTargets);
	}

	[Fact]
	public void EachAgreementNeedsItsTechOnOneSide() {
		Embassy(us, them);
		Assert.False(Treaties.Available(gameData, us, them).Any);

		Know(them, nationalism);
		Treaties.Options options = Treaties.Available(gameData, us, them);

		Assert.False(options.rightOfPassage);
		Assert.True(options.mutualProtection);
		Assert.Empty(options.allianceTargets);
		Assert.NotEmpty(options.embargoTargets);
	}

	[Fact]
	public void NothingButPeaceIsSignedAtWar() {
		Know(us, writing, mapMaking, nationalism);
		Embassy(us, them);
		us.DeclareWarOn(them, gameData.turn);

		Assert.False(Treaties.Available(gameData, us, them).Any);
	}

	[Fact]
	public void LockedAlliesStopPaymentsAndShipmentsTogetherButKeepTreaties() {
		us.isHuman = true;
		us.alliance = them.alliance = new Alliance(1, "League");
		PlayerRelationship.RegisterMultiTurnDeal(us, them, MultiTurnDeal.DEFAULT_MUTUAL_PROTECTION_PACT);
		PlayerRelationship.RegisterMultiTurnDeal(us, them, new MultiTurnDeal(DealType.DiplomaticAgreement,
			DealSubType.RightOfPassage, DealDetails.Exchange));
		PlayerRelationship.RegisterMultiTurnDeal(us, them, new MultiTurnDeal(DealType.Gold,
			DealSubType.GoldPerTurn, DealDetails.Outbound, goldPerTurn: 7));
		PlayerRelationship.RegisterMultiTurnDeal(them, us, new MultiTurnDeal(DealType.Luxury,
			DealSubType.LuxuryPerTurn, DealDetails.Outbound, resourcePerTurn: "Wine"));

		gameData.turn = 19;
		Trade.ExpireDeals(gameData);
		Assert.Equal(5, us.playerRelationships[them.id].multiTurnDeals.Count);
		Assert.Equal(5, them.playerRelationships[us.id].multiTurnDeals.Count);
		gameData.turn++;
		Trade.ExpireDeals(gameData);
		Trade.ExpireDeals(gameData);
		foreach (var relation in new[] { us.playerRelationships[them.id], them.playerRelationships[us.id] }) {
			Assert.Equal(3, relation.multiTurnDeals.Count);
			Assert.Contains(relation.multiTurnDeals, d => d.dealSubType == DealSubType.Peace);
			Assert.Contains(relation.multiTurnDeals, d => d.dealSubType == DealSubType.MutualProtectionPact);
			Assert.Contains(relation.multiTurnDeals, d => d.dealSubType == DealSubType.RightOfPassage);
		}
		Assert.Equal(2, them.playerRelationships[us.id].dealsToRenew.Count);
		EngineStorage.messagesToUI.Clear();
	}

	[Fact]
	public void ARightOfPassageRunsUntilCancelledAndWarmsTheAIUp() {
		Sign(new TradeOffer() { rightOfPassage = true });

		Assert.True(PlayerRelationship.HaveActiveRightOfPassage(us, them));
		Assert.Equal(-5, Points(them, us));

		gameData.turn = 40;
		Trade.ExpireDeals(gameData);
		Assert.True(PlayerRelationship.HaveActiveRightOfPassage(us, them));

		Treaties.Cancel(gameData, us, them, Treaties.AgreementsBetween(us, them).Single());
		Assert.False(PlayerRelationship.HaveActiveRightOfPassage(us, them));
		Assert.False(PlayerRelationship.HaveActiveRightOfPassage(them, us));
		Assert.True(PlayerRelationship.AtPeace(us, them));
		Assert.Equal(0, them.playerRelationships[us.id].attitudeMemory);
	}

	[Fact]
	public void CancellingBeforeTheTermIsUpBreaksTheAgreement() {
		Sign(new TradeOffer() { mutualProtection = true });
		gameData.turn = 5;

		MultiTurnDeal pact = Treaties.AgreementsBetween(us, them).Single();
		Assert.True(Treaties.CancellingBreaksIt(pact, gameData.turn));
		Treaties.Cancel(gameData, us, them, pact);

		Assert.Empty(Treaties.AgreementsBetween(them, us));
		Assert.Equal(4, them.playerRelationships[us.id].attitudeMemory);
		Assert.Equal(1, bystander.playerRelationships[us.id].attitudeMemory);
	}

	[Fact]
	public void TheAICancelsWhatItWouldNoLongerSignOnceItsTermIsUp() {
		Sign(new TradeOffer() { rightOfPassage = true });
		them.playerRelationships[us.id].attitudeMemory = 20;

		gameData.turn = 10;
		Assert.Empty(Treaties.ReviewAgreements(them, gameData));
		Assert.True(PlayerRelationship.HaveActiveRightOfPassage(us, them));

		gameData.turn = 20;
		var cancelled = Treaties.ReviewAgreements(them, gameData);
		Assert.Equal(us, Assert.Single(cancelled).partner);
		Assert.False(PlayerRelationship.HaveActiveRightOfPassage(us, them));
		Assert.Equal(20, them.playerRelationships[us.id].attitudeMemory);
	}

	[Fact]
	public void TheAIKeepsWhatItWouldStillSign() {
		Sign(new TradeOffer() { rightOfPassage = true });
		gameData.turn = 30;

		Assert.Empty(Treaties.ReviewAgreements(them, gameData));
		Assert.True(PlayerRelationship.HaveActiveRightOfPassage(us, them));
	}

	[Fact]
	public void AFriendlyAIProposesARightOfPassageItWouldSign() {
		Know(us, mapMaking);
		Embassy(us, them);
		them.playerRelationships[us.id].attitudeMemory = 2;
		Assert.Equal(Attitude.Band.Cautious, Attitude.Of(them, us, gameData));
		Assert.Null(C7Engine.PlayerAI.ProposalFor(them, us, gameData));

		them.playerRelationships[us.id].attitudeMemory = -6;
		var proposal = C7Engine.PlayerAI.ProposalFor(them, us, gameData).Value;

		Assert.True(proposal.aiWants.rightOfPassage);
		Assert.True(proposal.aiGives.rightOfPassage);
		Assert.NotSame(proposal.aiWants, proposal.aiGives);
		Assert.True(them.WouldAcceptDealFrom(gameData, us, proposal.aiWants, proposal.aiGives));
	}

	[Fact]
	public void AnAIAtWarProposesAnAllianceAgainstItsEnemy() {
		Know(us, writing, mapMaking);
		Embassy(us, them);
		them.DeclareWarOn(enemy, gameData.turn);

		var proposal = C7Engine.PlayerAI.ProposalFor(them, us, gameData).Value;

		Assert.Equal(enemy, proposal.aiWants.allianceAgainst);
		Assert.Equal(enemy, proposal.aiGives.allianceAgainst);
		Assert.True(them.WouldAcceptDealFrom(gameData, us, proposal.aiWants, proposal.aiGives));
	}

	[Fact]
	public void AnAIProposesAtMostOnceInTenTurns() {
		Know(us, mapMaking);
		Embassy(us, them);
		them.playerRelationships[us.id].attitudeMemory = -6;
		them.playerRelationships[us.id].lastProposalTurn = 0;

		gameData.turn = 9;
		Assert.Null(C7Engine.PlayerAI.ProposalFor(them, us, gameData));
		gameData.turn = 10;
		Assert.NotNull(C7Engine.PlayerAI.ProposalFor(them, us, gameData));
	}

	[Fact]
	public void PactWaitsForAnAttackInsideThePartnersBorders() {
		Sign(new TradeOffer() { mutualProtection = true });

		enemy.DeclareWarOn(them, gameData.turn);
		Assert.False(PlayerRelationship.AtWar(us, enemy));
		Treaties.OnAttack(enemy, them, Tile.NONE, gameData);
		Assert.False(PlayerRelationship.AtWar(us, enemy));
		Treaties.OnAttack(enemy, them, Home(them), gameData);
		Assert.True(PlayerRelationship.AtWar(us, enemy));
		Assert.False(PlayerRelationship.AtWar(us, them));
		Assert.False(PlayerRelationship.AtWar(bystander, enemy));
	}

	[Fact]
	public void RespondingToAPactDoesNotTurnVisitorsIntoSneakAttackers() {
		Sign(new TradeOffer { mutualProtection = true });
		Treaties.Sign(gameData, us, enemy, new TradeOffer { rightOfPassage = true });
		Arm(us, 1);
		us.units.Single().location = Home(enemy);
		enemy.DeclareWarOn(them, gameData.turn);
		Treaties.OnAttack(enemy, them, Home(them), gameData);

		var victim = enemy.playerRelationships[us.id];
		Assert.True(victim.AtWar());
		Assert.False(victim.wasSneakAttacked);
		Assert.False(us.abusedRightOfPassage);
		Assert.Equal(1, us.dealsBroken);
		Assert.Equal(8, victim.attitudeMemory); // Declaration and broken passage only.
		Assert.Equal(0, bystander.playerRelationships[us.id].warDeclarationsWitnessed);
	}

	[Fact]
	public void LockedPartnersCannotCancelTheirPactOrDeclareWar() {
		us.alliance = them.alliance = new Alliance(1, "League");
		PlayerRelationship.RegisterMultiTurnDeal(us, them, MultiTurnDeal.DEFAULT_MUTUAL_PROTECTION_PACT);
		var pact = Treaties.AgreementsBetween(us, them).Single();
		Treaties.Cancel(gameData, us, them, pact);
		Assert.True(Treaties.Has(us, them, DealSubType.MutualProtectionPact));
		us.DeclareWarOn(them, gameData.turn);
		Assert.False(PlayerRelationship.AtWar(us, them));
		Assert.Equal(0, us.dealsBroken);
	}

	[Fact]
	public void HonoringAPactIsNoBetrayal() {
		Sign(new TradeOffer() { mutualProtection = true });

		enemy.DeclareWarOn(them, gameData.turn);

		Treaties.OnAttack(enemy, them, Home(them), gameData);
		Assert.True(PlayerRelationship.AtWar(us, enemy));
		// The bystander only saw the enemy start a war.
		Assert.Equal(0, Points(bystander, us));
		Assert.Equal(1, Points(bystander, enemy));
	}

	private static Tile Home(Player p) => new(ID.FromString("tile-1")) { owningCity = new City { owner = p } };

	[Fact]
	public void FirstHomeAttackDecidesOverlappingPactsWithoutChainingDeclarations() {
		var pact = new TradeOffer { mutualProtection = true };
		Sign(pact);
		Treaties.Sign(gameData, us, enemy, pact);
		Treaties.Sign(gameData, bystander, enemy, pact);
		them.DeclareWarOn(enemy, gameData.turn);
		// The declarer is attacked at home before making an attack itself.
		Treaties.OnAttack(enemy, them, Home(them), gameData);
		Treaties.OnAttack(enemy, them, Home(them), gameData);
		Assert.True(PlayerRelationship.AtWar(us, enemy));
		Assert.False(PlayerRelationship.AtWar(us, them));
		Assert.Equal(1, enemy.playerRelationships[us.id].warDeclarationCount);
		Assert.Equal(1, us.dealsBroken);
		Assert.False(PlayerRelationship.AtWar(bystander, us));
	}

	[Fact]
	public void AnOutdatedAllianceCannotBuyAnImpossibleWar() {
		us.gold = 100;
		them.playerRelationships[enemy.id].attitudeMemory = 20;
		var join = new TradeOffer { allianceAgainst = enemy };
		var pay = new TradeOffer { allianceAgainst = enemy, gold = 100 };
		Assert.True(them.WouldAcceptDealFrom(gameData, us, pay, join));
		us.alliance = enemy.alliance = new Alliance(1, "League");
		Assert.False(them.WouldAcceptDealFrom(gameData, us, pay, join));
		them.ExecuteDeal(gameData, us, pay, join);
		Assert.Equal(100, us.gold);
		Assert.False(Treaties.AlliedAgainst(us, them, enemy));
		Assert.False(PlayerRelationship.AtWar(them, enemy));
	}

	[Fact]
	public void ARepeatedAllianceCannotTakeAnotherPayment() {
		us.gold = 100;
		var join = new TradeOffer { allianceAgainst = enemy };
		var pay = new TradeOffer { allianceAgainst = enemy, gold = 50 };
		them.ExecuteDeal(gameData, us, pay, join);
		them.ExecuteDeal(gameData, us, pay, join);
		Assert.Single(Treaties.AgreementsBetween(us, them));
		Assert.Equal(50, us.gold);
	}

	[Fact]
	public void AnAllianceTakesBothToWar() {
		Sign(new TradeOffer() { allianceAgainst = enemy });

		Assert.True(PlayerRelationship.AtWar(us, enemy));
		Assert.True(PlayerRelationship.AtWar(them, enemy));
		Assert.True(Treaties.AlliedAgainst(us, them, enemy));
		Assert.True(Treaties.HasAllianceAgainst(them, enemy));
	}

	[Fact]
	public void NewAllianceInAnOldWarStillBindsBothPartners() {
		us.DeclareWarOn(enemy, gameData.turn);
		gameData.turn = 3 * Trade.DealDuration(gameData);
		Sign(new TradeOffer { allianceAgainst = enemy });
		Assert.Null(PeaceTalks.Price(us, enemy, gameData));
		Assert.Null(PeaceTalks.Price(them, enemy, gameData));
	}

	[Fact]
	public void PeaceAfterAProlongedWarEndsAnExpiredCommitmentWithoutBetrayal() {
		Sign(new TradeOffer { allianceAgainst = enemy });
		gameData.turn = 2 * Trade.DealDuration(gameData);
		int memory = them.playerRelationships[us.id].attitudeMemory;
		Assert.NotNull(PeaceTalks.Price(us, enemy, gameData));
		PlayerRelationship.SignPeaceAfterWar(us, enemy, gameData);
		Assert.False(Treaties.AlliedAgainst(them, us, enemy));
		Assert.Equal(0, us.dealsBroken);
		Assert.Equal(memory, them.playerRelationships[us.id].attitudeMemory);
		Assert.True(PlayerRelationship.AtWar(them, enemy));
	}

	[Fact]
	public void IsolatedPartnerCanBuySeparatePeaceAtTheCostOfItsReputation() {
		Sign(new TradeOffer { allianceAgainst = enemy });
		us.playerRelationships[enemy.id].citiesLostThisWar = 1;
		us.gold = 100;
		gameData.turn = 9;
		Assert.Null(PeaceTalks.Price(us, enemy, gameData));
		gameData.turn = 15;
		Assert.Equal(-30, PeaceTalks.Price(us, enemy, gameData));
		Assert.False(PeaceTalks.CanPromisePayments(us, enemy, gameData));
		PlayerAI.MaybeMakePeaceWithOtherAIs(us, gameData);
		Assert.True(PlayerRelationship.AtPeace(us, enemy));
		Assert.True(PlayerRelationship.AtWar(them, enemy));
		// The winner is fighting on two fronts and only asked for ten.
		Assert.Equal(90, us.gold);
		Assert.Equal(10, enemy.gold);
		Assert.False(Treaties.AlliedAgainst(us, them, enemy));
		Assert.Equal(1, us.dealsBroken);
	}

	[Fact]
	public void OneFightingPartnerKeepsTheCoalitionTogether() {
		Sign(new TradeOffer { allianceAgainst = enemy });
		Treaties.Sign(gameData, us, bystander, new TradeOffer { allianceAgainst = enemy });
		us.playerRelationships[enemy.id].citiesLostThisWar = 1;
		enemy.playerRelationships[bystander.id].unitsLostThisWar = 1;
		gameData.turn = 15;
		Assert.Null(PeaceTalks.Price(us, enemy, gameData));
	}

	[Fact]
	public void ARecentPromiseCountsEvenIfTheWarIsOldAndGoingBadly() {
		us.DeclareWarOn(enemy, gameData.turn);
		gameData.turn = 60;
		Sign(new TradeOffer { allianceAgainst = enemy });
		us.playerRelationships[enemy.id].citiesLostThisWar = 1;
		gameData.turn += 9;
		Assert.Null(PeaceTalks.Price(us, enemy, gameData));
		gameData.turn++;
		Assert.Equal(-30, PeaceTalks.Price(us, enemy, gameData));
	}

	[Fact]
	public void AnUnreliablePartnerMustRestoreItsReputationBeforeRecruitment() {
		Invite(them);
		Reputation.OnWordBroken(them, "test");
		PlayerAI.MaybeRecruitAllies(us, gameData);
		Assert.True(PlayerRelationship.AtPeace(them, enemy));
		gameData.turn += Reputation.MarkFadesAfterTurns;
		Reputation.DoTurn(gameData);
		PlayerAI.MaybeRecruitAllies(us, gameData);
		Assert.True(Treaties.AlliedAgainst(us, them, enemy));
	}

	[Fact]
	public void ASeparatePeaceBreaksTheAlliance() {
		Sign(new TradeOffer() { allianceAgainst = enemy });
		int before = Points(them, us);
		int bystanderBefore = Points(bystander, us);

		PlayerRelationship.SignPeaceAfterWar(us, enemy, gameData);

		Assert.False(Treaties.AlliedAgainst(us, them, enemy));
		Assert.False(Treaties.HasAllianceAgainst(them, enemy));
		// The alliance and common enemy bonuses are also gone.
		Assert.Equal(before + 12 + 2 + 3, Points(them, us));
		Assert.Equal(bystanderBefore + 2, Points(bystander, us));
	}

	[Theory]
	[InlineData(true, 6, 2)]
	[InlineData(false, 4, 1)]
	public void OnlyAStagedInvasionCostsFuturePassage(bool inside, int victim, int witness) {
		Sign(new TradeOffer { rightOfPassage = true });
		if (inside) {
			Arm(us, 1);
			us.units.Single().location = new Tile(ID.FromString("tile-1")) { owningCity = new City { owner = them } };
		}
		us.DeclareWarOn(them, gameData.turn);
		Assert.Equal(5 + 4 + victim, Points(them, us));
		Assert.Equal(1 + witness, Points(bystander, us));
		gameData.turn += Reputation.MarkFadesAfterTurns;
		Reputation.DoTurn(gameData);
		Assert.True(Reputation.TrustedWithCredit(us));
		bystander.playerRelationships[us.id].attitudeMemory = -100;
		Assert.Equal(inside, Treaties.Price(bystander, us, new TradeOffer { rightOfPassage = true }, gameData) == null);
	}

	[Theory]
	[InlineData(0, 0, false)]
	[InlineData(0, 1, true)]
	[InlineData(2, 0, true)]
	public void PassageReputationDependsOnStagedTroopsEvenWithoutATreaty(int attack, int defense, bool abuse) {
		Arm(us, attack);
		MapUnit unit = us.units.Single();
		unit.unitType.defense = defense;
		unit.location = new Tile(ID.FromString("tile-1")) { owningCity = new City { owner = them } };
		us.DeclareWarOn(them, gameData.turn);

		Assert.Equal(abuse, us.abusedRightOfPassage);
		Assert.True(Reputation.TrustedWithCredit(us));
		bystander.playerRelationships[us.id].attitudeMemory = -100;
		Assert.Equal(abuse, Treaties.Price(bystander, us, new TradeOffer { rightOfPassage = true }, gameData) == null);
	}

	[Fact]
	public void AttackingAPartnerBreaksEveryAgreement() {
		Sign(new TradeOffer() { rightOfPassage = true, mutualProtection = true });

		us.DeclareWarOn(them, gameData.turn);

		Assert.Empty(them.playerRelationships[us.id].multiTurnDeals);
		// 4 for the war, 4 for each of the two agreements.
		Assert.Equal(5 + 4 + 8, Points(them, us));
		// 1 for the war, 1 for each agreement.
		Assert.Equal(1 + 2, Points(bystander, us));
	}

	[Theory]
	[InlineData(19, 1)]
	[InlineData(20, 0)]
	public void TurningOnAnEmbargoPartnerCountsOnlyWhileBinding(int turn, int marks) {
		Sign(new TradeOffer { embargoAgainst = enemy });
		gameData.turn = turn;
		us.DeclareWarOn(them, turn);
		Assert.Equal(marks, us.dealsBroken);
		Assert.Equal(5 + 4 + 4 * marks, Points(them, us));
		Assert.Equal(1 + marks, Points(bystander, us));
		Assert.False(Treaties.Embargoed(us, enemy));
		Assert.False(Treaties.Embargoed(them, enemy));
	}

	[Fact]
	public void DuplicateDeclarationPreservesWarHistory() {
		us.DeclareWarOn(them, 2);
		var victim = them.playerRelationships[us.id];
		victim.unitsLostThisWar = 3;
		victim.warWearinessPoints = 44;
		us.DeclareWarOn(them, 7);
		Assert.Equal(2, victim.warStartTurn);
		Assert.Equal(1, victim.warDeclarationCount);
		Assert.Equal(3, victim.unitsLostThisWar);
		Assert.Equal(44, victim.warWearinessPoints);
	}

	[Fact]
	public void AllianceCannotHideAStagedInvasion() {
		Arm(us, 2);
		us.units.Single().location = Home(enemy);
		Sign(new TradeOffer { allianceAgainst = enemy });
		Assert.True(us.abusedRightOfPassage);
		Assert.False(them.abusedRightOfPassage);
		Assert.Null(Treaties.Price(bystander, us, new TradeOffer { rightOfPassage = true }, gameData));
	}

	[Theory]
	[InlineData(true)]
	[InlineData(false)]
	public void CashCannotBuyMilitaryTrustUntilTheBreachFades(bool pact) {
		us.gold = 500;
		them.playerRelationships[us.id].giftGold = 50;
		them.playerRelationships[enemy.id].attitudeMemory = 20;
		var offer = new TradeOffer { mutualProtection = pact, allianceAgainst = pact ? null : enemy, gold = 500 };
		Reputation.OnWordBroken(us, "test", bystander);
		Assert.False(them.WouldAcceptDealFrom(gameData, us, offer, new TradeOffer()));
		gameData.turn += Reputation.MarkFadesAfterTurns;
		Reputation.DoTurn(gameData);
		Assert.True(them.WouldAcceptDealFrom(gameData, us, offer, new TradeOffer()));
	}

	[Fact]
	public void AnEmbargoStopsTradeAndAngersItsTarget() {
		Sign(new TradeOffer() { embargoAgainst = enemy });

		Assert.True(Treaties.Embargoed(us, enemy));
		Assert.True(Treaties.Embargoed(enemy, them));
		Assert.False(Treaties.Embargoed(us, bystander));
		Assert.Equal(20, Points(enemy, us) + Points(enemy, them));
	}

	[Fact]
	public void AnEmbassyWarmsTheHostUp() {
		Embassy(us, them);

		Assert.Equal(-2, Points(them, us));
		Assert.Equal(0, Points(us, them));
	}

	[Fact]
	public void TheAIGrantsPassageOnlyToThoseItDoesntDislike() {
		TradeOffer passage = new() { rightOfPassage = true };

		Assert.Equal(50, Treaties.Price(them, us, passage, gameData));

		them.playerRelationships[us.id].giftGold = 50;
		Assert.Equal(0, Treaties.Price(them, us, passage, gameData));

		them.playerRelationships[us.id].attitudeMemory = 10;
		Assert.Null(Treaties.Price(them, us, passage, gameData));
	}

	[Fact]
	public void TheAISignsAPactOnlyWithFriends() {
		TradeOffer pact = new() { mutualProtection = true };
		Assert.Null(Treaties.Price(them, us, pact, gameData));

		them.playerRelationships[us.id].giftGold = 50;
		Assert.Equal(100, Treaties.Price(them, us, pact, gameData));
	}

	[Fact]
	public void TheAIJoinsAWarOnlyAgainstSomeoneItLikesLess() {
		TradeOffer alliance = new() { allianceAgainst = enemy };
		Assert.Null(Treaties.Price(them, us, alliance, gameData));

		them.playerRelationships[enemy.id].attitudeMemory = 5;
		Assert.Equal(100, Treaties.Price(them, us, alliance, gameData));

		them.playerRelationships[enemy.id].attitudeMemory = 20;
		Assert.Equal(0, Treaties.Price(them, us, alliance, gameData));
	}

	[Fact]
	public void TheAIAcceptsAnAgreementForItsPrice() {
		TradeOffer passage = new() { rightOfPassage = true };
		Assert.False(them.WouldAcceptDealFrom(gameData, us, passage, passage));

		TradeOffer paid = new() { rightOfPassage = true, gold = 50 };
		us.gold = 50;
		Assert.True(them.WouldAcceptDealFrom(gameData, us, paid, passage));

		them.ExecuteDeal(gameData, us, paid, passage);
		Assert.True(PlayerRelationship.HaveActiveRightOfPassage(us, them));
		Assert.Equal(0, us.gold);
	}

	[Fact]
	public void AnAlliedAIHoldsOutForItsAlly() {
		Sign(new TradeOffer() { allianceAgainst = enemy });
		gameData.turn = 30;

		Assert.Null(PeaceTalks.Price(us, enemy, gameData));
		Assert.Null(PeaceTalks.Price(them, enemy, gameData));
		Assert.NotNull(PeaceTalks.Price(enemy, us, gameData));
	}

	[Fact]
	public void AnAIAtWarRecruitsAnAlly() {
		Know(us, writing);
		Embassy(us, them);
		us.DeclareWarOn(enemy, gameData.turn);
		them.playerRelationships[enemy.id].attitudeMemory = 20;
		them.playerRelationships[us.id].giftGold = 50;

		PlayerAI.MaybeRecruitAllies(us, gameData);

		Assert.True(Treaties.AlliedAgainst(us, them, enemy));
		Assert.True(PlayerRelationship.AtWar(them, enemy));
	}
}
