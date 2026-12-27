using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using C7Engine;
using C7Engine.AI;
using C7Engine.AI.UnitAI;
using C7GameData;
using C7GameData.AIData;
using EngineTests.Utils;
using Xunit;

namespace EngineTests.AI;

// Fortresses, barricades, radar towers and airfields the AI builds and mans.
public class FortificationAITest : IClassFixture<SaveGameFixture> {
	private readonly C7GameData.GameData game;
	private readonly Player ai;
	private readonly Player enemy;
	private readonly City home;
	private readonly City hostile;
	private readonly MapUnit worker;

	public FortificationAITest(SaveGameFixture fixture) {
		EngineStorage.animationsEnabled = false;
		EngineStorage.messagesToUI.Clear();
		game = fixture.saveGame.Clone().ToGameData(fixture.behaviors);
		EngineStorage.InitializeGameDataForTests(game);
		ai = game.players.First(p => !p.isHuman && !p.isBarbarians);
		enemy = game.players.Single(p => p.isHuman);
		ai.EnsureRelationshipExists(enemy);

		bool Open(Tile t) => t.IsLand() && t.IsAllowCities() && t.GetTilesWithinRankDistance(2).All(n => Tile.IsTileValid(n)
			&& n.IsLand() && !n.HasCity() && !n.unitsOnTile.Any() && n.OwningPlayer() == null);
		var sites = game.map.tiles.Where(Open).ToList();
		var (a, b) = sites.SelectMany(x => sites.Where(y => y.continent == x.continent && x.DistanceTo(y) is 5 or 6)
			.Select(y => (x, y))).First();
		home = CityInteractions.BuildCity(a, ai, "Home");
		hostile = CityInteractions.BuildCity(b, enemy, "Hostile");
		game.UpdateTileOwners();
		ai.tileKnowledge.AddTilesToKnown(game.map.tiles.ToArray(), true);
		foreach (MapUnit old in ai.units.Where(u => u.unitType.isWorker).ToList()) old.RemoveFromPlay();
		worker = Spawn(ai, "Worker", home.location);
	}

	private MapUnit Spawn(Player owner, string name, Tile tile) {
		game.SpawnUnit(owner, game.unitPrototypes.Find(u => u.name == name), tile);
		MapUnit unit = owner.units.Last();
		unit.hitPointsRemaining = unit.maxHitPoints;
		unit.OnBeginTurn();
		return unit;
	}

	private Terraform Job(string name) => game.Terraforms.Find(t => t.Name == name);
	private void Learn(string job) => ai.knownTechs.Add(Job(job).RequiredTech);
	private void War() => ai.DeclareWarOn(enemy, game.turn);
	private WorkerAIData Plan(MapUnit unit = null) => FortificationAI.Plan(unit ?? worker, ai, [], game);

	private void Garrison(int count) {
		for (int i = 0; i < count; i++) Spawn(ai, "Pikeman", home.location);
	}

	private Tile Build(string job, Tile tile) {
		tile.overlays.Add(Job(job).Improvement);
		return tile;
	}

	[Fact]
	public void AFrontTownWithSpareGuardsGetsABarricadeTowardsTheEnemy() {
		Learn("Fortress");
		Garrison(3);
		Assert.Null(Plan());

		War();
		WorkerAIData plan = Plan();

		Assert.True(plan.workerMove.BuildsFortification());
		Assert.Equal(1, plan.destination.DistanceTo(home.location));
		Assert.True(plan.destination.DistanceTo(hostile.location) < home.location.DistanceTo(hostile.location));
		// The next worker finds something else to do.
		worker.currentAI = new WorkerAI(plan);
		Assert.Null(Plan(Spawn(ai, "Worker", home.location)));
	}

	[Fact]
	public void AFortressIsImprovedAndNoSecondOneIsStarted() {
		Learn("Fortress");
		Garrison(3);
		War();
		Tile site = Build("Fortress", Plan().destination);
		WorkerAIData plan = Plan();
		Assert.Equal(("Barricade", site), (plan.workerMove.Name, plan.destination));
		site.overlays.Add(Job("Barricade").Improvement);
		Assert.Null(Plan());
	}

	[Fact]
	public void WithoutSpareGuardsNothingIsBuiltForTheEnemyToUse() {
		Learn("Fortress");
		Garrison(2);
		War();
		Assert.Null(Plan());
	}

	[Fact]
	public async Task TheTownMansItsFortressAndTheGuardStays() {
		Learn("Fortress");
		Garrison(3);
		War();
		Tile post = Build("Fortress", Plan().destination);

		FortificationAI.Man(ai, [], game);
		MapUnit guard = Assert.Single(ai.units, u => u.currentAI is DefenderAI d && d.data.destination == post);
		FortificationAI.Man(ai, [], game);
		Assert.Single(ai.units, u => u.currentAI is DefenderAI);
		for (int i = 0; i < 4 && !guard.isFortified; i++) {
			await guard.currentAI.PlayTurn(ai, guard);
			if (!guard.isFortified) guard.OnBeginTurn();
		}

		Assert.Same(post, guard.location);
		Assert.True(guard.isFortified);
		// Neither a new set of priorities nor an offensive calls it away.
		guard.Wake();
		guard.currentAI = null;
		Assert.True(FortificationAI.ShouldHold(guard, ai));
		Assert.False(LandWarAI.CanMobilize(guard));
		Assert.Same(post, Assert.IsType<DefenderAI>(PlayerAI.GetAIForUnit(guard, ai)).data.destination);
		guard.hitPointsRemaining = 1;
		Assert.False(FortificationAI.ShouldHold(guard, ai));
	}

	[Fact]
	public void ARadarTowerCoversTheFrontTownOnce() {
		Learn("Radar Tower");
		War();
		// The builder is used up, so the only worker is never spent on it.
		Assert.Null(Plan());
		Spawn(ai, "Worker", home.location);
		Spawn(ai, "Worker", home.location);

		WorkerAIData plan = Plan();
		Assert.True(plan.workerMove.BuildsRadarTower());
		Installations.OnBuilt(plan.workerMove, ai, Build("Radar Tower", plan.destination), []);

		Assert.True(Installations.UnderRadar(ai, home.location));
		Assert.Null(Plan());
	}

	[Fact]
	public void AnAirfieldIsBuiltOnlyWhereTheBombersCannotReach() {
		Learn("Airfield");
		War();
		Spawn(ai, "Worker", home.location);
		Spawn(ai, "Worker", home.location);
		MapUnit bomber = Spawn(ai, "Bomber", home.location);
		Spawn(ai, "Bomber", home.location);
		Assert.Null(Plan());

		bomber.unitType.operationalRange = home.location.DistanceTo(hostile.location) - 1;
		WorkerAIData plan = Plan();

		Assert.True(plan.workerMove.BuildsAirfield());
		Assert.True(plan.destination.DistanceTo(hostile.location) <= bomber.unitType.operationalRange);
		Airfields.OnBuilt(ai, Build("Airfield", plan.destination), []);
		Assert.Null(Plan());
	}

	[Fact]
	public void NobodyDigsUnderTheEnemysGuns() {
		Learn("Fortress");
		Garrison(3);
		War();
		Tile site = Plan().destination;
		Spawn(enemy, "Warrior", site.neighbors.Values.First(t => t.IsLand() && !t.HasCity()
			&& t.DistanceTo(hostile.location) < site.DistanceTo(hostile.location)));
		ai.tileKnowledge.activeTiles.UnionWith(game.map.tiles);
		Assert.True(Plan() == null || Plan().destination != site);
	}
}
