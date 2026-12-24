using System.Linq;
using System.Threading.Tasks;
using C7Engine;
using C7Engine.AI;
using C7Engine.AI.StrategicAI;
using C7GameData;
using C7GameData.AIData;
using C7GameData.Save;
using EngineTests.Utils;
using Xunit;

namespace EngineTests.AI;

public class CampaignAITest : IClassFixture<SaveGameFixture>, System.IDisposable {
	private readonly SaveGameFixture fixture;
	private readonly C7GameData.GameData game;
	private readonly Player us, enemy, other;
	private readonly City home, rear, objective;

	public CampaignAITest(SaveGameFixture fixture) {
		this.fixture = fixture;
		game = fixture.saveGame.Clone().ToGameData(fixture.behaviors);
		EngineStorage.InitializeGameDataForTests(game);
		EngineStorage.animationsEnabled = false;
		us = game.players.First(p => !p.isHuman && !p.isBarbarians);
		enemy = game.players.Single(p => p.isHuman);
		other = game.players.First(p => p != us && !p.isHuman && !p.isBarbarians);
		game.turn = 150;
		us.gold = 500;
		us.civilization.aggression = 0;
		Tile center = game.map.tiles.First(t => t.IsLand() && t.IsAllowCities()
			&& t.GetTilesWithinTileSquare(3).All(n => Tile.IsTileValid(n) && n.IsLand()
				&& !n.HasCity() && !n.unitsOnTile.Any() && !n.HasBarbarianCamp() && !n.HasGoodyHut()));
		home = CityInteractions.BuildCity(center, us, "Frontier");
		rear = CityInteractions.BuildCity(Offset(-3), us, "Rear");
		objective = CityInteractions.BuildCity(Offset(3), enemy, "Objective");
		us.EnsureRelationshipExists(enemy);
		us.tileKnowledge.AddTilesToKnown(center.GetTilesWithinTileSquare(3), true);
		Spawn(us, "Spearman", home.location);
		Spawn(us, "Spearman", rear.location);
		EngineStorage.messagesToUI.Clear();
	}

	public void Dispose() => EngineStorage.messagesToUI.Clear();

	private Tile Offset(int distance) =>
		game.map.tileAt(home.location.XCoordinate + distance * 2, home.location.YCoordinate);

	private MapUnit Spawn(Player player, string name, Tile location) {
		var unit = game.SpawnUnit(player, game.unitPrototypes.First(p => p.name == name), location);
		unit.OnBeginTurn();
		player.tileKnowledge.AddTileToKnown(location, true);
		return unit;
	}

	private void Prepare() {
		for (int i = 0; i < 3; i++) {
			Spawn(us, "Swordsman", home.location);
		}
		CampaignAI.Review(us, game);
		Assert.NotNull(us.campaign);
		Assert.Equal(objective.id, us.campaign.Objective);
		Assert.Equal(home.id, us.campaign.Muster);
		Assert.True(us.IsAtPeaceWith(enemy));
	}

	[Fact]
	public void CulturalFinishCancelsPreparationsWithoutDeclaringWar() {
		Prepare();
		game.victoryConditions.AllowCulturalVictory = true;
		if (!game.victories.Any(v => v is CulturalVictory))
			game.victories.Add(new CulturalVictory());
		home.perPlayerCulture[us] = game.rules.OneCityCultureWin - 1;
		var plan = VictoryPlan.Evaluate(us, game);
		Assert.Equal(VictoryAim.Culture, plan.Aim);
		Assert.Same(home, plan.Focus);
		Assert.True(plan.ProtectLead);
		var temple = game.Buildings.Single(b => b.name == "Temple");
		Assert.True(plan.BuildingBonus(home, temple) > plan.BuildingBonus(rear, temple));
		game.turn += 6;
		CampaignAI.Review(us, game);
		Assert.Null(us.campaign);
		Assert.True(us.IsAtPeaceWith(enemy));
		home.UpdateCultureAndCheckForExpansion();
		TurnHandling.CheckVictory(game);
		Assert.Same(us, game.winner);
		Assert.Contains(EngineStorage.messagesToUI, m => m is MsgVictory v && v.victory is CulturalVictory);
	}

	[Fact]
	public void MilitaryGoalRequiresAnEnabledVictoryAndAContact() {
		us.eraCivilopediaName = EraUtils.MODERN_ERA_CVLPD;
		game.victoryConditions = new VictoryConditions { AllowConquestVictory = true };
		Assert.Equal(VictoryAim.Military, VictoryPlan.Evaluate(us, game).Aim);
		Prepare();
		Assert.False(us.campaign.Launched);
		us.campaign = null;
		game.victoryConditions.AllowConquestVictory = false;
		Assert.Equal(VictoryAim.Balanced, VictoryPlan.Evaluate(us, game).Aim);
		game.victoryConditions.AllowConquestVictory = true;
		us.playerRelationships.Clear();
		Assert.Equal(VictoryAim.Balanced, VictoryPlan.Evaluate(us, game).Aim);
	}

	[Fact]
	public void RankingIsPureAndOnlyAReadyCampaignDeclaresWarOnce() {
		Prepare();
		var priority = new WarPriority();
		game.turn += 4;
		priority.CalculateWeightAndMetadata(us);
		Assert.True(priority.GetCalculatedWeight() > 0);
		CampaignAI.Review(us, game);
		Assert.True(us.IsAtPeaceWith(enemy));
		game.turn++;
		CampaignAI.Review(us, game);
		CampaignAI.Review(us, game);
		Assert.True(us.campaign.Launched);
		Assert.True(PlayerRelationship.AtWar(us, enemy));
		Assert.Single(EngineStorage.messagesToUI.OfType<MsgWarDeclarationNotification>());
		PlayerRelationship.SignPeaceAfterWar(us, enemy, game);
		CampaignAI.Review(us, game);
		Assert.Null(us.campaign);
	}

	[Fact]
	public void StalledObjectiveExpiresWithoutEndingTheWar() {
		Prepare();
		game.turn += 5;
		CampaignAI.Review(us, game);
		game.turn += 19;
		CampaignAI.Review(us, game);
		Assert.True(us.campaign.Launched);
		game.turn++;
		CampaignAI.Review(us, game);
		Assert.Null(us.campaign);
		Assert.True(PlayerRelationship.AtWar(us, enemy));
	}

	[Fact]
	public async Task MovesSpareTroopsToTheFrontAndPreservesBothGarrisons() {
		var reserve = Spawn(us, "Swordsman", rear.location);
		var score = ChooseProducible.Score(home, us, reserve.unitType);
		CampaignAI.Review(us, game);
		Assert.NotNull(us.campaign);
		Assert.True(ChooseProducible.Score(home, us, reserve.unitType) > score);
		for (int i = 0; i < 5; i++) {
			await CampaignAI.Muster(us, new());
			reserve.OnBeginTurn();
			game.turn++;
		}
		Assert.Same(home.location, reserve.location);
		Assert.Contains(rear.location.unitsOnTile, u => u.owner == us && u.isFortified);
		Assert.Contains(home.location.unitsOnTile, u => u.owner == us && u.isFortified);
		CampaignAI.Review(us, game);
		Assert.True(us.IsAtPeaceWith(enemy));
		game.turn += 11;
		CampaignAI.Review(us, game);
		Assert.Null(us.campaign);
	}

	[Fact]
	public void IgnoresUnscoutedCitiesAndPrefersAWeakerNeighbor() {
		City rival = CityInteractions.BuildCity(game.map.tileAt(home.location.XCoordinate, home.location.YCoordinate + 6), other, "Rival");
		us.EnsureRelationshipExists(other);
		for (int i = 0; i < 6; i++) {
			Spawn(other, "Infantry", rival.location);
		}
		us.tileKnowledge.knownTiles.Remove(objective.location);
		CampaignAI.Review(us, game);
		Assert.Null(us.campaign);
		us.tileKnowledge.AddTileToKnown(objective.location, true);
		Prepare();
		Assert.Equal(enemy.id, us.campaign.Enemy);
	}

	[Theory]
	[InlineData("peace")]
	[InlineData("alliance")]
	[InlineData("passage")]
	[InlineData("pact")]
	[InlineData("other war")]
	[InlineData("lost target")]
	[InlineData("lost base")]
	[InlineData("treasury")]
	[InlineData("stronger army")]
	public void RechecksConditionsBeforeAttacking(string change) {
		Prepare();
		game.turn += 6;
		us.EnsureRelationshipExists(other);
		switch (change) {
			case "peace":
				PlayerRelationship.RegisterMultiTurnDeal(us, enemy, new MultiTurnDeal(DealType.DiplomaticAgreement,
					DealSubType.Peace, DealDetails.Exchange, turnStartDeal: game.turn));
				break;
			case "alliance":
				us.alliance = enemy.alliance = new Alliance(1, "League");
				break;
			case "passage":
				PlayerRelationship.RegisterMultiTurnDeal(us, enemy, new MultiTurnDeal(DealType.DiplomaticAgreement,
					DealSubType.RightOfPassage, DealDetails.Exchange, turnStartDeal: game.turn));
				break;
			case "pact":
				enemy.EnsureRelationshipExists(other);
				PlayerRelationship.RegisterMultiTurnDeal(enemy, other, MultiTurnDeal.DEFAULT_MUTUAL_PROTECTION_PACT);
				for (int i = 0; i < 5; i++) {
					Spawn(other, "Infantry", Offset(2));
				}
				break;
			case "other war":
				other.DeclareWarOn(us, game.turn);
				break;
			case "lost target":
				CityInteractions.CaptureCity(other, objective);
				Assert.Same(other, objective.owner);
				break;
			case "lost base":
				CityInteractions.CaptureCity(other, home);
				break;
			case "treasury":
				us.gold = 0;
				PlayerRelationship.RegisterMultiTurnDeal(us, other, new MultiTurnDeal(DealType.DiplomaticAgreement,
					DealSubType.GoldPerTurn, DealDetails.Outbound, goldPerTurn: 100, turnStartDeal: game.turn));
				Assert.True(us.CalculateGoldPerTurn() < 0);
				break;
			case "stronger army":
				for (int i = 0; i < 5; i++) {
					Spawn(enemy, "Infantry", objective.location);
				}
				break;
		}
		CampaignAI.Review(us, game);
		Assert.True(us.IsAtPeaceWith(enemy));
		Assert.Null(us.campaign);
	}

	[Fact]
	public void UnreachableTargetsAndUnmetNationsAreNotCandidates() {
		us.tileKnowledge.knownTiles.ExceptWith(objective.location.neighbors.Values);
		CampaignAI.Review(us, game);
		Assert.Null(us.campaign);
		us.tileKnowledge.AddTilesToKnown(objective.location.neighbors.Values, true);
		us.playerRelationships.Remove(enemy.id);
		enemy.playerRelationships.Remove(us.id);
		CampaignAI.Review(us, game);
		Assert.Null(us.campaign);
		Assert.False(us.playerRelationships.ContainsKey(enemy.id));
	}

	[Fact]
	public void HealthyReinforcementsAreRequiredEvenWhenOurMilitaryIsStronger() {
		Prepare();
		foreach (var soldier in home.location.unitsOnTile.Where(u => u.unitType.name == "Swordsman")) {
			soldier.hitPointsRemaining = 1;
		}
		game.turn += 6;
		CampaignAI.Review(us, game);
		Assert.True(us.IsAtPeaceWith(enemy));
		Assert.False(us.campaign.Launched);
	}

	[Fact]
	public void SaveRoundTripPreservesTargetAndPreparationTime() {
		Prepare();
		var restored = SaveGame.FromGameData(game).Clone().ToGameData(fixture.behaviors);
		EngineStorage.InitializeGameDataForTests(restored);
		var ai = restored.GetPlayer(us.id);
		Assert.Equal(us.campaign, ai.campaign);
		restored.turn += 5;
		CampaignAI.Review(ai, restored);
		Assert.True(PlayerRelationship.AtWar(ai, restored.GetPlayer(enemy.id)));
	}
}
