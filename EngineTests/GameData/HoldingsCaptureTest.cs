using System.Linq;
using System.Threading.Tasks;
using C7Engine;
using C7GameData;
using EngineTests.Utils;
using Xunit;

namespace EngineTests.GameData;

// Entering another civilization's colony, airfield, outpost or radar tower,
// and capturing civilians, as in Civ3Conquests.exe 0x5b59e0 and 0x5bcf30.
public class HoldingsCaptureTest : IClassFixture<SaveGameFixture>, System.IDisposable {
	private readonly C7GameData.GameData gameData;
	private readonly Player holder;
	private readonly Player raider;
	private readonly Tile from;
	private readonly Tile site;

	public HoldingsCaptureTest(SaveGameFixture fixture) {
		EngineStorage.animationsEnabled = false;
		gameData = fixture.saveGame.Clone().ToGameData(fixture.behaviors);
		EngineStorage.InitializeGameDataForTests(gameData);
		EngineStorage.messagesToUI.Clear();
		holder = gameData.players.First(p => p.isHuman);
		raider = gameData.players.First(p => !p.isHuman && !p.isBarbarians);
		holder.EnsureRelationshipExists(raider);
		static bool Free(Tile t) => Tile.IsTileValid(t) && t.IsLand() && !t.HasCity() && t.unitsOnTile.Count == 0
			&& t.OwningPlayer() == null && !t.HasBarbarianCamp() && !t.HasGoodyHut()
			&& t.overlays.ImprovementAtLayer(TerrainImprovement.Layer.Holdings) == null && t.IsAllowCities();
		from = gameData.map.tiles.First(t => Free(t) && t.neighbors.Values.Any(Free));
		site = from.neighbors.Values.First(Free);
	}

	public void Dispose() => EngineStorage.messagesToUI.Clear();

	private MapUnit Spawn(Player owner, string name, Tile tile) {
		gameData.SpawnUnit(owner, gameData.unitPrototypes.Find(u => u.name == name), tile);
		MapUnit unit = owner.units.Last();
		unit.OnBeginTurn();
		return unit;
	}

	private void Hold(string key) {
		site.overlays.Add(gameData.terrainImprovements.First(i => i.key == key));
		if (key == Tile.TileOverlays.COLONY) site.colonyOwner = holder.id;
		if (key == Tile.TileOverlays.AIRFIELD) site.airfieldOwner = holder.id;
		if (key == Tile.TileOverlays.OUTPOST) site.outpostOwner = holder.id;
		if (key == Tile.TileOverlays.RADAR_TOWER) site.radarTowerOwner = holder.id;
	}

	private void War() => PlayerRelationship.DeclareWar(raider, holder, false, gameData.turn, gameData.turn);

	private Task Enter(MapUnit unit) => unit.Move(from.DirectionTo(site));

	[Theory]
	[InlineData(Tile.TileOverlays.COLONY)]
	[InlineData(Tile.TileOverlays.OUTPOST)]
	[InlineData(Tile.TileOverlays.RADAR_TOWER)]
	public async Task AHoldingIsDestroyedByTheEnemyThatEnters(string key) {
		Hold(key);
		War();
		MapUnit horseman = Spawn(raider, "Horseman", from);
		Assert.True(horseman.CanEnter(site, out var intent));
		Assert.Equal(MapUnit.Intent.Fight, intent);

		int damage = holder.playerRelationships[raider.id].warDamage;
		await Enter(horseman);
		Assert.Equal(site, horseman.location);
		Assert.Null(site.HoldingsOwner());
		Assert.Null(site.overlays.ImprovementAtLayer(TerrainImprovement.Layer.Holdings));
		Assert.Equal(damage + 2, holder.playerRelationships[raider.id].warDamage);
		Assert.Equal(key == Tile.TileOverlays.COLONY,
			EngineStorage.messagesToUI.OfType<MsgShowTemporaryPopup>().Any(m => m.controllerId == holder.id && m.location == site));
	}

	[Theory]
	[InlineData(true)]
	[InlineData(false)]
	public async Task AnAirfieldPassesToWhoeverKnowsHowToFly(bool knows) {
		Hold(Tile.TileOverlays.AIRFIELD);
		MapUnit plane = Spawn(holder, "Fighter", site);
		War();
		ID flight = gameData.Terraforms.Find(t => t.BuildsAirfield()).RequiredTech;
		if (knows) raider.knownTechs.Add(flight);
		else raider.knownTechs.Remove(flight);

		await Enter(Spawn(raider, "Horseman", from));
		Assert.Equal(knows, site.IsAirfieldOf(raider));
		Assert.Equal(knows, site.HasAirfield);
		Assert.DoesNotContain(plane, gameData.mapUnits);
	}

	[Fact]
	public async Task AtPeaceAHoldingIsEnteredOnlyByDeclaringWar() {
		Hold(Tile.TileOverlays.COLONY);
		MapUnit horseman = Spawn(raider, "Horseman", from);
		Assert.False(horseman.CanEnter(site, out var intent));
		Assert.Equal(MapUnit.Intent.WarDeclaration, intent);
		await Enter(horseman);
		Assert.Equal(from, horseman.location);
		Assert.True(site.IsColonyOf(holder));
	}

	[Theory]
	[InlineData(true)]
	[InlineData(false)]
	public void AUnitWithoutAnAttackValueStaysOut(bool war) {
		Hold(Tile.TileOverlays.COLONY);
		if (war) War();
		Assert.False(Spawn(raider, "Worker", from).CanEnterForcefully(site, out var intent));
		Assert.Equal(MapUnit.Intent.NoticeCity, intent);
		Assert.True(Spawn(holder, "Worker", from).CanEnter(site));
	}

	// The square is someone else's even if our enemy stands on it.
	[Fact]
	public void AnEnemyOnAPeacefulColonyIsNotAttackedWithoutAWarOverIt() {
		Hold(Tile.TileOverlays.COLONY);
		Spawn(gameData.players.First(p => p.isBarbarians), "Warrior", site);
		Assert.False(Spawn(raider, "Horseman", from).CanEnter(site, out var intent));
		Assert.Equal(MapUnit.Intent.WarDeclaration, intent);
	}

	[Theory]
	[InlineData("colony", false)]
	[InlineData("colony", true)]
	[InlineData("camp", false)]
	[InlineData("worker", false)]
	[InlineData("worker", true)]
	public async Task AfterAnAttackOnlyBlitzTakesAnUndefendedSquare(string target, bool blitz) {
		MapUnit worker = null;
		if (target == "colony") Hold(Tile.TileOverlays.COLONY);
		else if (target == "worker") worker = Spawn(holder, "Worker", site);
		else {
			site.overlays.Add(gameData.terrainImprovements.First(i => i.layer == TerrainImprovement.Layer.BarbarianCamp));
			gameData.map.barbarianCamps.Add(site);
		}
		War();
		MapUnit horseman = Spawn(raider, "Horseman", from);
		horseman.unitType.blitz = blitz;
		horseman.hasAttackedThisTurn = true;
		float moves = horseman.movementPoints.remaining;

		Assert.True(await horseman.Move(from.DirectionTo(site)));
		if (!blitz) {
			Assert.Equal(from, horseman.location);
			Assert.Equal(moves, horseman.movementPoints.remaining);
			if (worker != null) Assert.Equal(holder, worker.owner);
			horseman.OnBeginTurn();
			await Enter(horseman);
		}
		Assert.Equal(site, horseman.location);
		Assert.False(site.HasColony || site.HasBarbarianCamp());
		if (worker != null) Assert.Equal(raider, worker.owner);
	}

	// Taking civilians isn't a battle, so it doesn't use up the attack.
	[Fact]
	public async Task CapturingAWorkerLeavesTheAttack() {
		Spawn(holder, "Worker", site);
		War();
		MapUnit horseman = Spawn(raider, "Horseman", from);
		await Enter(horseman);
		Assert.Equal(site, horseman.location);
		Assert.True(horseman.CanAttackThisTurn());
	}

	[Fact]
	public async Task OnlyAmphibiousUnitsTakeAHoldingFromAShip() {
		Tile sea = gameData.map.tiles.First(t => t.IsWater() && t.unitsOnTile.Count == 0 && t.neighbors.Values.Any(n =>
			Tile.IsTileValid(n) && n.IsLand() && !n.HasCity() && n.unitsOnTile.Count == 0 && !n.HasBarbarianCamp()));
		Tile shore = sea.neighbors.Values.First(n => Tile.IsTileValid(n) && n.IsLand() && !n.HasCity()
			&& n.unitsOnTile.Count == 0 && !n.HasBarbarianCamp());
		shore.overlays.Add(gameData.terrainImprovements.First(i => i.key == Tile.TileOverlays.COLONY));
		shore.colonyOwner = holder.id;
		War();
		MapUnit ship = Spawn(raider, "Galleon", sea);
		foreach (string name in new[] { "Swordsman", "Marine" }) {
			MapUnit troop = Spawn(raider, name, sea);
			troop.loadedOnUnitId = ship.id;
			Assert.Equal(name == "Marine", troop.CanEnter(shore));
			await troop.Move(sea.DirectionTo(shore));
			Assert.Equal(name == "Marine" ? shore : sea, troop.location);
		}
		Assert.False(shore.HasColony);
	}
}
