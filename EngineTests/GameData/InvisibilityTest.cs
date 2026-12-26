using System;
using System.Collections.Generic;
using System.Linq;
using C7Engine;
using C7GameData;
using EngineTests.Utils;
using Xunit;

namespace EngineTests.GameData;

// Civ3 submarines are invisible to other players, except to units with the
// Detect Invisible ability (submarines, destroyers, AEGIS cruisers) next to
// them, or up to two squares away with radar (the AEGIS cruiser).
public class InvisibilityTest : IClassFixture<SaveGameFixture> {
	private readonly C7GameData.GameData gameData;
	private readonly Player ai;
	private readonly Player barbarians;

	public InvisibilityTest(SaveGameFixture fixture) {
		EngineStorage.animationsEnabled = false;
		gameData = fixture.saveGame.Clone().ToGameData(fixture.behaviors);
		EngineStorage.InitializeGameDataForTests(gameData);
		// An AI player avoids the human-only "unexplored tile" movement rules.
		ai = gameData.players.First(p => !p.isHuman && !p.isBarbarians);
		barbarians = gameData.players.First(p => p.isBarbarians);
	}

	private UnitPrototype Unit(string name) => gameData.unitPrototypes.Find(u => u.name == name);

	private MapUnit Spawn(Player owner, string unitName, Tile tile) {
		gameData.SpawnUnit(owner, Unit(unitName), tile);
		MapUnit unit = owner.units.Last();
		unit.hitPointsRemaining = unit.maxHitPoints;
		unit.OnBeginTurn();
		return unit;
	}

	private static bool IsFreeWater(Tile t) => t != Tile.NONE && t.IsWater() && t.unitsOnTile.Count == 0;

	// Open water: the submarine's square, a square next to it and one two
	// squares away.
	private (Tile sub, Tile adjacent, Tile twoAway) FindOpenWater() {
		foreach (Tile sub in gameData.map.tiles.Where(IsFreeWater)) {
			List<Tile> near = sub.GetTilesWithinTileSquare(1);
			Tile adjacent = sub.neighbors.Values.FirstOrDefault(IsFreeWater);
			Tile twoAway = sub.GetTilesWithinTileSquare(2).FirstOrDefault(t => IsFreeWater(t) && !near.Contains(t));
			if (adjacent != null && twoAway != null) {
				return (sub, adjacent, twoAway);
			}
		}
		throw new Exception("no open water on the map");
	}

	[Fact]
	public void AbilitiesAreImportedForTheRightUnits() {
		Assert.True(Unit("Submarine").invisible);
		Assert.True(Unit("Submarine").detectInvisible);
		Assert.True(Unit("Destroyer").detectInvisible);
		Assert.True(Unit("AEGIS Cruiser").detectInvisible);
		Assert.False(Unit("Destroyer").invisible);
		Assert.False(Unit("Frigate").detectInvisible);
	}

	[Fact]
	public async System.Threading.Tasks.Task ArmyAndAllItsMembersSailTogetherAndOccupySeparateBerths() {
		var (port, sea, _) = FindOpenWater();
		var small = Spawn(ai, "Caravel", port);
		var ship = Spawn(ai, "Galleon", port);
		var army = Spawn(ai, "Army", port);
		var troops = Enumerable.Range(0, 3).Select(_ => Spawn(ai, "Warrior", port)).ToArray();
		foreach (var troop in troops) troop.BoardTransport(army);
		Assert.Equal(4, army.TransportSlots());
		Assert.DoesNotContain(small, army.GetTransportsToBoard(port));
		Assert.Contains(ship, army.GetTransportsToBoard(port));
		new MsgLoadToTransport(army.id, ship.id).process();
		Assert.True(ship.IsFull());
		Assert.True(await ship.Move(port.DirectionTo(sea)));
		Assert.True(army.IsLoadedIn(ship));
		Assert.Same(sea, army.location);
		Assert.Equal(troops, army.ArmyMembers());
		Assert.All(troops, member => {
			Assert.Same(sea, member.location);
			Assert.DoesNotContain(member, port.unitsOnTile);
			Assert.True(member.IsInArmy());
		});
		Assert.Equal(0, ship.FreeCapacity());
	}

	[Fact]
	public void SubmarinesAreHiddenFromOtherPlayers() {
		(Tile subTile, Tile adjacent, _) = FindOpenWater();
		MapUnit sub = Spawn(barbarians, "Submarine", subTile);
		Spawn(ai, "Frigate", adjacent);

		Assert.True(sub.IsVisibleTo(barbarians));
		Assert.False(sub.IsVisibleTo(ai));
		Assert.Empty(subTile.UnitsVisibleTo(ai));
	}

	[Fact]
	public void DetectorsRevealSubmarinesNextToThem() {
		(Tile subTile, Tile adjacent, Tile twoAway) = FindOpenWater();
		MapUnit sub = Spawn(barbarians, "Submarine", subTile);
		Spawn(ai, "Destroyer", twoAway);
		Assert.False(sub.IsVisibleTo(ai));

		Spawn(ai, "Destroyer", adjacent);
		Assert.True(sub.IsVisibleTo(ai));
	}

	[Fact]
	public void RadarDetectorsRevealSubmarinesTwoSquaresAway() {
		(Tile subTile, _, Tile twoAway) = FindOpenWater();
		MapUnit sub = Spawn(barbarians, "Submarine", subTile);
		Spawn(ai, "AEGIS Cruiser", twoAway);

		Assert.True(sub.IsVisibleTo(ai));
	}

	[Fact]
	public void HiddenSubmarinesBlockTheSquareInsteadOfBeingAttacked() {
		(Tile subTile, Tile adjacent, _) = FindOpenWater();
		Spawn(barbarians, "Submarine", subTile);
		MapUnit frigate = Spawn(ai, "Frigate", adjacent);

		Assert.False(frigate.CanEnter(subTile));
	}

	[Fact]
	public void VisibleSubmarinesCanBeAttacked() {
		(Tile subTile, Tile adjacent, _) = FindOpenWater();
		Spawn(barbarians, "Submarine", subTile);
		MapUnit destroyer = Spawn(ai, "Destroyer", adjacent);

		Assert.True(destroyer.CanEnter(subTile, out MapUnit.Intent intent));
		Assert.Equal(MapUnit.Intent.Fight, intent);
	}

	[Fact]
	public void HiddenSubmarinesCannotBeBombarded() {
		(Tile subTile, Tile adjacent, _) = FindOpenWater();
		Spawn(barbarians, "Submarine", subTile);
		MapUnit frigate = Spawn(ai, "Frigate", adjacent);

		Assert.Equal(MapUnit.NONE, subTile.FindTopDefenderForBombard(frigate));
	}

	// "Submarines are invisible to the enemy until they attack a surface
	// ship, after which they disappear again" (Civilopedia).
	[Fact]
	public void AnAttackingSubmarineShowsItselfForTheFightOnly() {
		(Tile subTile, Tile adjacent, _) = FindOpenWater();
		MapUnit sub = Spawn(barbarians, "Submarine", subTile);
		MapUnit frigate = Spawn(ai, "Frigate", adjacent);
		Assert.False(sub.IsVisibleTo(ai));

		sub.RevealTo(ai);
		Assert.True(sub.IsVisibleTo(ai));
		Assert.Contains(sub, subTile.UnitsVisibleTo(ai));
		sub.HideFrom(ai);
		Assert.False(sub.IsVisibleTo(ai));

		sub.Fight(frigate).Wait();

		if (gameData.mapUnits.Contains(sub)) {
			Assert.False(sub.IsVisibleTo(ai));
		}
	}

	[Fact]
	public void TheFightShowsTheSubmarineToTheSideAttackedOnly() {
		(Tile subTile, Tile adjacent, _) = FindOpenWater();
		MapUnit sub = Spawn(barbarians, "Submarine", subTile);
		Spawn(ai, "Frigate", adjacent);
		Player other = gameData.players.First(p => p != ai && !p.isBarbarians);

		sub.RevealTo(ai);

		Assert.False(sub.IsVisibleTo(other));
	}
}
