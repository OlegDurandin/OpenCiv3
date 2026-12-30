using System;
using System.Collections.Generic;
using System.Linq;
using C7Engine;
using Serilog;

namespace C7GameData;

// Military units in another civ's territory, per the Civ3 manual (chapter
// 12, Peace): at peace, units may not enter the other's territory without a
// right of passage; those that do may be asked to leave, and failing to do
// so at once can be taken as breaking the treaty. Either side can ask: a
// human by contacting the other ruler, an AI on its turn. The AI's troops
// keep out of such land (see PathingAlgorithmChooser).
//
// Our model: a human asked either withdraws or declares war; an AI asked
// weighs the same escalation risk as after a refused demand.
// Withdrawn units are moved at once to the nearest squares outside the
// territory they can stand on. When a war ends in peace, both sides' troops
// in the other's land are withdrawn the same way (our choice: the manual
// doesn't say what becomes of them).
public static class Trespass {
	private static ILogger log = Log.ForContext(typeof(Trespass));

	// How often an AI may ask the same civ to withdraw.
	public const int TurnsBetweenRequests = 5;

	// Whether the guest's military units would break the peace by standing
	// in the host's territory.
	public static bool WouldTrespass(Player guest, Player host) {
		return guest != host && PlayerRelationship.TryGetRelationship(host, guest, out PlayerRelationship r) && !r.AtWar()
			&& !PlayerRelationship.HaveActiveRightOfPassage(host, guest);
	}

	// The guest's military units standing in the host's territory against
	// the peace treaty.
	public static List<MapUnit> Trespassers(Player host, Player guest) {
		if (!WouldTrespass(guest, host)) {
			return new();
		}
		return guest.units.Where(u => u.location.OwningPlayer() == host && u.IsCombatUnit() && !u.IsInArmy()).ToList();
	}

	// Only visible units can prompt a demand. A transport is one stack,
	// regardless of what it carries. Peace settlements still clear all troops.
	public static List<MapUnit> VisibleTrespassers(Player host, Player guest) {
		return Trespassers(host, guest).Select(TopCarrier).Distinct()
			.Where(u => host.tileKnowledge.isActiveTile(u.location) && u.IsVisibleTo(host)).ToList();
	}

	public static bool AskAIToLeave(GameData gameData, Player host, Player ai) {
		var units = VisibleTrespassers(host, ai);
		if (units.Count == 0) return true;
		ai.playerRelationships[host.id].attitudeMemory++;
		return Resolve(gameData, host, ai, units, !Tribute.Escalates(gameData, ai, host));
	}

	// Recheck the border and the treaties when the reply arrives. Only a
	// current, visible incursion can escalate into war.
	public static bool Answer(GameData gameData, Player host, Player guest, bool withdraw) {
		var units = VisibleTrespassers(host, guest);
		if (units.Count == 0) {
			return true;
		}
		return Resolve(gameData, host, guest, units, withdraw);
	}

	private static bool Resolve(GameData gameData, Player host, Player guest, List<MapUnit> units, bool withdraw) {
		if (withdraw || !Treaties.CanThreatenWar(gameData, guest, host)) {
			MoveOut(gameData, host, units);
			return true;
		}
		log.Information($"{guest} refuses to withdraw from {host}'s territory and declares war");
		guest.DeclareWarOn(host, gameData.turn);
		new MsgWarDeclarationNotification(guest, host).send();
		return false;
	}

	// Moves the guest's trespassing units, with whatever they carry, out of
	// the host's territory.
	public static void Withdraw(GameData gameData, Player host, Player guest) {
		MoveOut(gameData, host, Trespassers(host, guest));
	}

	// Moves the units, with whatever they carry, to the nearest squares
	// outside the host's territory they may stand on.
	public static void MoveOut(GameData gameData, Player host, List<MapUnit> units) {
		List<MapUnit> leaders = units
			.Select(TopCarrier)
			.Distinct()
			.ToList();
		foreach (MapUnit unit in leaders) {
			Tile destination = gameData.map.tiles
				.Where(t => CanStandOn(unit, t, host))
				.OrderBy(t => t.DistanceTo(unit.location))
				.FirstOrDefault();
			if (destination == null) {
				log.Warning($"Nowhere to withdraw {unit} to from {host}'s territory");
				continue;
			}
			Relocate(unit, destination);
		}
	}

	private static MapUnit TopCarrier(MapUnit unit) {
		MapUnit current = unit;
		while (current.loadedOnUnitId != null) {
			MapUnit carrier = current.location.unitsOnTile.FirstOrDefault(u => u.id == current.loadedOnUnitId);
			if (carrier == null) {
				break;
			}
			current = carrier;
		}
		return current;
	}

	// A square outside the host's territory, unclaimed or the unit's
	// owner's, empty of others' units and cities, on the unit's own element.
	private static bool CanStandOn(MapUnit unit, Tile tile, Player host) {
		Player owner = tile.OwningPlayer();
		if (owner != null && owner != unit.owner) {
			return false;
		}
		if (tile.unitsOnTile.Any(u => u.owner != unit.owner)) {
			return false;
		}
		if (tile.cityAtTile != null && tile.cityAtTile.owner != unit.owner) {
			return false;
		}
		if (tile.IsImpassableTo(unit.unitType)) {
			return false;
		}
		bool ownCity = tile.cityAtTile != null;
		return unit.IsWaterUnit() ? tile.IsWater() || ownCity : tile.IsLand();
	}

	// Puts the unit, with whatever it carries, on the square.
	public static void MoveTo(MapUnit unit, Tile destination) => Relocate(unit, destination);

	private static void Relocate(MapUnit unit, Tile destination) {
		Tile origin = unit.location;
		List<MapUnit> group = new() { unit };
		for (int i = 0; i < group.Count; i++) {
			MapUnit carrier = group[i];
			group.AddRange(origin.unitsOnTile.Where(u => u.loadedOnUnitId == carrier.id && !group.Contains(u)));
		}
		foreach (MapUnit u in group) {
			origin.unitsOnTile.Remove(u);
			destination.unitsOnTile.Add(u);
			u.location = destination;
			new MsgUnitMoved(u).send();
		}
		EngineStorage.gameData.CheckBlockadeChange(unit, origin, destination);
		log.Information($"{unit} withdrew from {origin} to {destination}");
	}
}
