using System.Linq;
using System.Threading.Tasks;
using C7Engine;
using C7Engine.AI;
using C7Engine.AI.UnitAI;
using C7GameData;
using C7GameData.Save;
using EngineTests.Utils;
using Xunit;

namespace EngineTests.AI.UnitAI;

// The AI plays for the victory locations of victory point scoring (see
// VictoryLocationAI).
public class VictoryLocationAITest : IClassFixture<SaveGameFixture>, System.IDisposable {
	private readonly SaveGameFixture fixture;
	private C7GameData.GameData gameData;
	private Player human;
	private Player ai;
	private Tile location;
	private Tile twoAway;

	public VictoryLocationAITest(SaveGameFixture fixture) {
		this.fixture = fixture;
		EngineStorage.animationsEnabled = false;
		Start(on: true);
	}

	public void Dispose() {
		EngineStorage.messagesToUI.Clear();
	}

	private void Start(bool on) {
		SaveGame save = fixture.saveGame.Clone();
		save.VictoryConditions = new VictoryConditions { VictoryLocations = on };
		gameData = save.ToGameData(fixture.behaviors);
		EngineStorage.InitializeGameDataForTests(gameData);
		EngineStorage.messagesToUI.Clear();
		human = gameData.players.First(p => p.isHuman);
		ai = gameData.players.First(p => !p.isHuman && !p.isBarbarians);

		// Open country nobody owns, away from the cities.
		location = gameData.map.tiles.First(t => t.IsLand() && t.GetTilesWithinRankDistance(3)
			.All(n => Tile.IsTileValid(n) && n.IsLand() && !n.HasCity() && n.unitsOnTile.Count == 0 && n.OwningPlayer() == null)
			&& gameData.cities.All(c => c.location.DistanceTo(t) >= 6));
		location.overlays.Add(gameData.terrainImprovements.Find(i => i.key == Tile.TileOverlays.VICTORY_LOCATION));
		twoAway = location.GetTilesWithinRankDistance(2).First(t => t.DistanceTo(location) == 2);
		foreach (Tile t in location.GetTilesWithinRankDistance(3)) {
			ai.tileKnowledge.AddTileToKnown(t, recomputeActiveTiles: false);
		}
	}

	private MapUnit Spawn(Player owner, string name, Tile tile) {
		gameData.SpawnUnit(owner, gameData.unitPrototypes.Find(p => p.name == name), tile);
		MapUnit unit = owner.units.Last();
		unit.OnBeginTurn();
		return unit;
	}

	private static Tile Target(C7GameData.UnitAI plan) {
		return plan is VictoryLocationAI v ? v.destination : null;
	}

	[Fact]
	public async Task AUnitOnALocationStaysToHoldIt() {
		MapUnit spearman = Spawn(ai, "Spearman", location);

		C7GameData.UnitAI plan = PlayerAI.GetAIForUnit(spearman, ai);
		Assert.Equal(location, Target(plan));

		await plan.PlayTurn(ai, spearman);
		Assert.Equal(location, spearman.location);
		Assert.True(spearman.isFortified);
	}

	[Fact]
	public async Task AFreeUnitGoesToTakeANearbyLocation() {
		MapUnit spearman = Spawn(ai, "Spearman", twoAway);

		C7GameData.UnitAI plan = PlayerAI.GetAIForUnit(spearman, ai);
		Assert.Equal(location, Target(plan));

		for (int turn = 0; turn < 5 && !spearman.isFortified; ++turn) {
			await plan.PlayTurn(ai, spearman);
			spearman.OnBeginTurn();
		}
		Assert.Equal(location, spearman.location);
		Assert.True(spearman.isFortified);
	}

	[Fact]
	public void OneUnitIsEnoughForALocation() {
		MapUnit first = Spawn(ai, "Spearman", twoAway);
		first.currentAI = PlayerAI.GetAIForUnit(first, ai);
		Assert.Equal(location, Target(first.currentAI));

		MapUnit second = Spawn(ai, "Spearman", twoAway);
		Assert.NotEqual(location, Target(PlayerAI.GetAIForUnit(second, ai)));
	}

	[Fact]
	public void AnEnemyHoldingItIsAttackedOnlyByABetterUnit() {
		Spawn(human, "Spearman", location);
		ai.EnsureRelationshipExists(human);
		ai.DeclareWarOn(human, gameData.turn);

		Assert.NotEqual(location, Target(PlayerAI.GetAIForUnit(Spawn(ai, "Warrior", twoAway), ai)));
		Assert.Equal(location, Target(PlayerAI.GetAIForUnit(Spawn(ai, "Swordsman", twoAway), ai)));
	}

	[Fact]
	public void ARivalAtPeaceIsNotAttackedForIt() {
		Spawn(human, "Spearman", location);
		ai.EnsureRelationshipExists(human);

		Assert.NotEqual(location, Target(PlayerAI.GetAIForUnit(Spawn(ai, "Swordsman", twoAway), ai)));
	}

	[Fact]
	public void TwoFortifiedUnitsDoNotBothLeaveThePosition() {
		var weak = Spawn(ai, "Warrior", location);
		var strong = Spawn(ai, "Spearman", location);
		weak.Fortify();
		strong.Fortify();
		Assert.True(VictoryLocationAI.ShouldHold(strong, ai));
		Assert.False(VictoryLocationAI.ShouldHold(weak, ai));
	}

	[Fact]
	public void ADeliveryOnlyMarkerDoesNotAttractIdleTroops() {
		gameData.rules.VictoryLocationPoints = 0;
		Assert.Null(VictoryLocationAI.MaybeTake(Spawn(ai, "Swordsman", twoAway), ai));
		Assert.False(VictoryLocationAI.ShouldHold(Spawn(ai, "Warrior", location), ai));
	}

	[Theory]
	[InlineData(true)]
	[InlineData(false)]
	public async Task OnlyAVisibleThreatDrawsASecondGuard(bool seen) {
		ai.EnsureRelationshipExists(human);
		ai.DeclareWarOn(human, gameData.turn);
		var guard = Spawn(ai, "Spearman", location);
		var reserve = Spawn(ai, "Spearman", location.neighbors[TileDirection.WEST]);
		var raider = Spawn(human, "Warrior", twoAway);
		ai.tileKnowledge.activeTiles.Add(location);
		if (seen) ai.tileKnowledge.activeTiles.Add(raider.location);
		else ai.tileKnowledge.activeTiles.Remove(raider.location);
		await LandWarAI.Execute(ai);
		Assert.Same(location, guard.location);
		Assert.Equal(seen, reserve.location == location);
	}

	private sealed class AlwaysHit : System.Random {
		public override double NextDouble() => 0;
	}

	[Fact]
	public async Task NearbyColumnTakesAVisibleEnemyPostAndScoresForHoldingIt() {
		ai.EnsureRelationshipExists(human);
		ai.DeclareWarOn(human, gameData.turn);
		Spawn(human, "Warrior", location);
		Spawn(human, "Warrior", location);
		var first = Spawn(ai, "Swordsman", twoAway);
		var second = Spawn(ai, "Swordsman", twoAway);
		ai.tileKnowledge.activeTiles.Add(location);
		var orders = await LandWarAI.Execute(ai);
		Assert.Contains(first, orders);
		Assert.Contains(second, orders);
		Assert.Equal(1, first.location.DistanceTo(location));
		Assert.Equal(1, second.location.DistanceTo(location));
		first.OnBeginTurn();
		second.OnBeginTurn();
		var previous = C7GameData.GameData.rng;
		try {
			C7GameData.GameData.rng = new AlwaysHit();
			await LandWarAI.Execute(ai);
		} finally {
			C7GameData.GameData.rng = previous;
		}
		Assert.Same(ai, VictoryPoints.Holder(location));
		int afterCombat = ai.victoryPoints;
		VictoryPoints.DoTurn(gameData);
		Assert.Equal(afterCombat + gameData.rules.VictoryLocationPoints, ai.victoryPoints);
	}

	[Fact]
	public void WithoutVictoryPointScoringLocationsMeanNothing() {
		Start(on: false);
		MapUnit spearman = Spawn(ai, "Spearman", location);

		Assert.Null(Target(PlayerAI.GetAIForUnit(spearman, ai)));
		Assert.Null(Target(PlayerAI.GetAIForUnit(Spawn(ai, "Spearman", twoAway), ai)));
	}
}
