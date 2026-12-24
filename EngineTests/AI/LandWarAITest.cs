using System.Linq;
using System.Threading.Tasks;
using C7Engine;
using C7Engine.AI;
using C7Engine.AI.UnitAI;
using C7GameData.AIData;
using C7GameData;
using EngineTests.Utils;
using Xunit;

namespace EngineTests.AI;

public class LandWarAITest : IClassFixture<SaveGameFixture>, System.IDisposable {
	private readonly C7GameData.GameData game;
	private readonly Player ai;
	private readonly Player enemy;
	private readonly Tile target;
	private readonly Tile front;

	public LandWarAITest(SaveGameFixture fixture) {
		game = fixture.saveGame.Clone().ToGameData(fixture.behaviors);
		EngineStorage.InitializeGameDataForTests(game);
		EngineStorage.animationsEnabled = false;
		ai = game.players.First(p => !p.isHuman && !p.isBarbarians);
		enemy = game.players.Single(p => p.isHuman);
		target = game.map.tiles.First(t => t.IsLand() && t.IsAllowCities()
			&& t.GetTilesWithinRankDistance(3).All(n => Tile.IsTileValid(n) && n.IsLand()
				&& !n.HasCity() && !n.unitsOnTile.Any() && n.OwningPlayer() == null));
		front = target.neighbors.Values.First(t => t.IsAllowCities());
		ai.EnsureRelationshipExists(enemy);
	}

	public void Dispose() => EngineStorage.messagesToUI.Clear();

	private void War() {
		ai.playerRelationships[enemy.id].multiTurnDeals.Clear();
		enemy.playerRelationships[ai.id].multiTurnDeals.Clear();
	}

	private MapUnit Spawn(Player owner, string name, Tile tile) {
		game.SpawnUnit(owner, game.unitPrototypes.First(p => p.name == name), tile);
		MapUnit unit = owner.units.Last();
		unit.hitPointsRemaining = unit.maxHitPoints;
		unit.OnBeginTurn();
		owner.tileKnowledge.AddTileToKnown(tile, recomputeActiveTiles: true);
		return unit;
	}

	[Fact]
	public async Task DefendsThreatenedCityWithoutStrippingAnotherGarrison() {
		War();
		CityInteractions.BuildCity(target, ai, "Border");
		Tile rear = front.neighbors.Values.First(t => t.DistanceTo(target) == 2 && t.IsAllowCities());
		CityInteractions.BuildCity(rear, ai, "Rear");
		MapUnit lastGuard = Spawn(ai, "Spearman", rear);
		MapUnit guard = Spawn(ai, "Spearman", target);
		MapUnit reserve = Spawn(ai, "Spearman", front);
		reserve.Fortify();
		Spawn(enemy, "Warrior", target.neighbors.Values.First(t => t != front));

		var assigned = await LandWarAI.Execute(ai);
		Assert.Contains(lastGuard, assigned);
		Assert.Same(rear, lastGuard.location);
		Assert.Same(target, guard.location);
		Assert.Same(target, reserve.location);
	}

	[Fact]
	public async Task WaitsForReinforcementsThenAttacksAsAGroup() {
		War();
		CityInteractions.BuildCity(target, enemy, "Fort");
		Spawn(enemy, "Spearman", target).Fortify();
		var first = Spawn(ai, "Warrior", front);
		Assert.Contains(first, await LandWarAI.Execute(ai));
		Assert.False(first.hasAttackedThisTurn);
		Assert.Same(front, first.location);

		first.OnBeginTurn();
		var reinforcements = Enumerable.Range(0, 4).Select(_ => Spawn(ai, "Swordsman", front)).ToList();
		var assigned = await LandWarAI.Execute(ai);
		Assert.All(reinforcements, u => Assert.Contains(u, assigned));
		Assert.Contains(reinforcements, u => u.hasAttackedThisTurn);
	}

	[Fact]
	public async Task StopsAfterTheFirstUnitTakesAnEmptyCity() {
		War();
		CityInteractions.BuildCity(target, enemy, "Empty");
		var first = Spawn(ai, "Swordsman", front);
		var second = Spawn(ai, "Warrior", front);
		await LandWarAI.Execute(ai);
		Assert.Same(target, first.location);
		Assert.NotSame(enemy, target.cityAtTile?.owner);
		Assert.Same(front, second.location);
	}

	[Fact]
	public async Task BombardsDuringASiegeEvenWhileTheAssaultIsTooWeak() {
		War();
		CityInteractions.BuildCity(target, enemy, "Fort");
		Spawn(enemy, "Spearman", target);
		Spawn(enemy, "Spearman", target);
		var soldier = Spawn(ai, "Warrior", front);
		var gun = Spawn(ai, "Catapult", front);
		gun.unitType.name = "Катапульта";
		gun.Fortify();
		Assert.Contains(gun, await LandWarAI.Execute(ai));
		Assert.True(gun.hasAttackedThisTurn);
		Assert.False(soldier.hasAttackedThisTurn);
	}

	[Fact]
	public async Task FiresOnlyAtVisibleHostileTargetsThatCanStillTakeDamage() {
		var victim = Spawn(enemy, "Warrior", target);
		var gun = Spawn(ai, "Catapult", front);
		Assert.Empty(await LandWarAI.Execute(ai));
		War();
		ai.tileKnowledge.activeTiles.Remove(target);
		await LandWarAI.Execute(ai);
		Assert.False(gun.hasAttackedThisTurn);
		ai.tileKnowledge.RecomputeActiveTiles();
		victim.hitPointsRemaining = 1;
		await LandWarAI.Execute(ai);
		Assert.False(gun.hasAttackedThisTurn);
		victim.hitPointsRemaining = victim.maxHitPoints;
		await LandWarAI.Execute(ai);
		Assert.True(gun.hasAttackedThisTurn);
	}

	[Fact]
	public async Task PeaceCancelsFireEvenDuringAnotherWar() {
		War();
		var other = game.players.First(p => !p.isHuman && !p.isBarbarians && p != ai && !p.defeated);
		ai.DeclareWarOn(other, game.turn);
		Spawn(enemy, "Spearman", target);
		var gun = Spawn(ai, "Catapult", front);
		PlayerRelationship.SignPeaceAfterWar(ai, enemy, game);
		Assert.True(PlayerRelationship.AtWar(ai, other));
		await LandWarAI.Execute(ai);
		Assert.False(gun.hasAttackedThisTurn);
	}

	[Fact]
	public async Task GunMovesWithInfantryThenFiresOnTheFollowingTurn() {
		War();
		CityInteractions.BuildCity(target, enemy, "Fort");
		Spawn(enemy, "Spearman", target);
		var gun = Spawn(ai, "Catapult", target.GetTilesWithinRankDistance(2).First(t => t.DistanceTo(target) == 2));
		gun.unitType.wheeled = false;
		ai.tileKnowledge.AddTileToKnown(target, true);
		var infantry = Spawn(ai, "Warrior", gun.location);
		await LandWarAI.Execute(ai);
		Assert.Equal(1, infantry.location.DistanceTo(target));
		Assert.Same(infantry.location, gun.location);
		Assert.False(gun.hasAttackedThisTurn);
		gun.OnBeginTurn();
		infantry.OnBeginTurn();
		await LandWarAI.Execute(ai);
		Assert.True(gun.hasAttackedThisTurn);
	}

	[Fact]
	public async Task DoesNotReassignSettlerEscortsOrSendAnUnprotectedGun() {
		War();
		CityInteractions.BuildCity(target, enemy, "Fort");
		var rear = target.GetTilesWithinRankDistance(2).First(t => t.DistanceTo(target) == 2);
		var gun = Spawn(ai, "Catapult", rear);
		var escort = Spawn(ai, "Swordsman", rear);
		escort.currentAI = new EscortAI(new EscortAIData { unitToEscort = Spawn(ai, "Settler", rear) });
		ai.tileKnowledge.AddTileToKnown(target, true);
		var assigned = await LandWarAI.Execute(ai);
		Assert.DoesNotContain(escort, assigned);
		Assert.IsType<EscortAI>(escort.currentAI);
		Assert.Same(rear, gun.location);
	}

	[Fact]
	public async Task IndividualCombatOrderDoesNotOverrideAnUnfavorableSiege() {
		War();
		CityInteractions.BuildCity(target, enemy, "Fort");
		Spawn(enemy, "Spearman", target).Fortify();
		var unit = Spawn(ai, "Warrior", front);
		var order = new CombatAIData { destination = target, path = new TilePath(target, new(new[] { target })) };
		C7GameData.UnitAI combat = new CombatAI(order);
		Assert.Equal(C7GameData.UnitAI.Result.Done, await combat.PlayTurn(ai, unit));
		Assert.False(unit.hasAttackedThisTurn);
	}

	[Fact]
	public void ArtilleryBudgetRequiresWarAndCountsExistingGuns() {
		var city = CityInteractions.BuildCity(target, ai, "Home");
		var gun = game.unitPrototypes.First(p => p.name == "Catapult");
		for (int i = 0; i < 4; ++i) {
			Spawn(ai, "Swordsman", target);
		}
		Assert.Equal(int.MinValue, ChooseProducible.Score(city, ai, gun));
		War();
		Assert.True(ChooseProducible.Score(city, ai, gun) > int.MinValue);
		var second = CityInteractions.BuildCity(target.GetTilesWithinRankDistance(3)
			.First(t => t.IsAllowCities() && t.DistanceTo(target) >= 3), ai, "Other");
		second.itemBeingProduced = gun;
		Assert.Equal(int.MinValue, ChooseProducible.Score(city, ai, gun));
		second.itemBeingProduced = null;
		Spawn(ai, "Catapult", target);
		Assert.Equal(int.MinValue, ChooseProducible.Score(city, ai, gun));
	}
}
