using System;
using System.Collections.Generic;
using System.Linq;
using C7Engine;

namespace C7GameData;

// Conquests checks city batteries, up to four guns and finally individual
// interceptors, in that order (0x5c65b0). An engaged battery or fighter
// stops the mission even if the attacker survives.
public static class AirDefense {
	public enum Outcome {
		Through,
		TurnedBack,
		ShotDown,
	}

	public const int MaxAntiAircraftShots = 4;

	public static Outcome Defend(GameData gameData, MapUnit plane, Tile target, Random random) {
		Player attacker = plane.owner;
		int chance = plane.unitType.stealth ? gameData.rules.StealthInterceptChance : gameData.rules.InterceptChance;

		int defense = Math.Max(plane.unitType.defense, 0);
		City city = target.cityAtTile;
		if (city != null && Hostile(city.owner, attacker)) {
			int airPower = city.ActiveBuildings().Sum(b => b.airPower);
			if (airPower > 0 && random.Next(100) < chance) {
				if (random.Next(airPower + defense) >= defense) {
					Tell(attacker, TrFormat("Our {0} was shot down over {1}.", plane.GetDisplayName(), city.name), target);
					Tell(city.owner, TrFormat("Our air defenses in {0} shot down an enemy {1}.", city.name, plane.GetDisplayName()), target);
					gameData.RemoveUnit(plane);
					return Outcome.ShotDown;
				}
				Tell(attacker, TrFormat("Our {0} was driven off by the air defenses of {1}.", plane.GetDisplayName(), city.name), target);
				return Outcome.TurnedBack;
			}
		}

		// The plane's experience index, not its remaining HP, scales
		// resistance. A regular plane uses ten times its defense.
		int rank = gameData.experienceLevels.IndexOf(plane.experienceLevel);
		int resistance = 5 * (rank < 0 ? 2 : rank + 1) * defense;
		foreach (MapUnit gun in AntiAircraft(target, attacker)) {
			if (random.Next(gun.unitType.airDefense + resistance) >= resistance) {
				Tell(attacker, TrFormat("Our {0} was shot down by an enemy {1}.", plane.GetDisplayName(), gun.GetDisplayName()), target);
				Tell(gun.owner, TrFormat("Our {0} shot down an enemy {1}.", gun.GetDisplayName(), plane.GetDisplayName()), target);
				gameData.RemoveUnit(plane);
				return Outcome.ShotDown;
			}
		}

		// A failed roll leaves that patrol available for a later mission.
		foreach (var interceptor in Interceptors(gameData, plane, target)) {
			if (random.Next(100) >= chance) continue;
			interceptor.hasInterceptedThisTurn = true;
			interceptor.movementPoints.onConsumeAll();
			interceptor.Wake();
			MapUnit loser = Dogfight(interceptor, plane, random);
			MapUnit winner = loser == plane ? interceptor : plane;
			winner.RollToPromote(loser, random);
			Tell(interceptor.owner, TrFormat("Our {0} intercepted an enemy {1}.", interceptor.GetDisplayName(), plane.GetDisplayName()), target);
			if (loser == plane) {
				Tell(attacker, TrFormat("Our {0} was shot down by an enemy {1}.", plane.GetDisplayName(), interceptor.GetDisplayName()), target);
				gameData.RemoveUnit(plane);
				return Outcome.ShotDown;
			}
			Tell(attacker, TrFormat("Our {0} was intercepted by an enemy {1} and shot it down.", plane.GetDisplayName(), interceptor.GetDisplayName()), target);
			gameData.RemoveUnit(interceptor);
			return Outcome.TurnedBack;
		}
		return Outcome.Through;
	}

	public static MapUnit Interceptor(GameData gameData, MapUnit plane, Tile target) =>
		Interceptors(gameData, plane, target).FirstOrDefault();

	private static IEnumerable<MapUnit> Interceptors(GameData gameData, MapUnit plane, Tile target) =>
		gameData.mapUnits.Where(u => u.onAirSuperiority && !u.hasInterceptedThisTurn && u.hitPointsRemaining > 0
			&& u.HasAirMission(UnitAction.AirSuperiority) && Hostile(u.owner, plane.owner)
			&& Tile.IsTileValid(u.location) && u.location.DistanceTo(target) <= u.InterceptRange());

	// Preserve slot order. Once full, Conquests replaces the first weaker
	// gun, even if another slot holds a still weaker gun (0x5c6990).
	public static List<MapUnit> AntiAircraft(Tile target, Player attacker, bool visibleOnly = false) {
		var guns = new List<MapUnit>(MaxAntiAircraftShots);
		foreach (var unit in target.unitsOnTile) {
			// The flak scan includes cargo on the tile. The AI cannot see
			// inside hostile transports when estimating risk before a raid.
			if (unit.unitType.airDefense <= 0 || !Hostile(unit.owner, attacker)
					|| unit.hitPointsRemaining <= 0 || (visibleOnly && (unit.IsLoaded() || !unit.IsVisibleTo(attacker)))) continue;
			if (guns.Count < MaxAntiAircraftShots) {
				guns.Add(unit);
			} else {
				int index = guns.FindIndex(g => g.unitType.airDefense < unit.unitType.airDefense);
				if (index >= 0) guns[index] = unit;
			}
		}
		return guns;
	}

	// Rounds of the fighter's attack against the plane's defense until one
	// has no hit points left. Returns the loser.
	public static MapUnit Dogfight(MapUnit interceptor, MapUnit plane, Random random) {
		double a = Math.Max(interceptor.unitType.attack, 0);
		double d = Math.Max(plane.unitType.defense, 0);
		if (a + d <= 0) {
			return plane;
		}
		double odds = MapUnit.RoundWinChance(a, d);
		while (interceptor.hitPointsRemaining > 0 && plane.hitPointsRemaining > 0) {
			if (MapUnit.RollHit(odds, random)) {
				--plane.hitPointsRemaining;
			} else {
				--interceptor.hitPointsRemaining;
			}
		}
		return plane.hitPointsRemaining <= 0 ? plane : interceptor;
	}

	private static bool Hostile(Player defender, Player attacker) {
		return defender != attacker && PlayerRelationship.AtWar(defender, attacker);
	}

	private static string TrFormat(string format, params object[] args) {
		object[] names = args.Select(a => a is MapUnit u ? (object)Translation.Tr(u.unitType.name) : a).ToArray();
		return Translation.TrFormat(format, names);
	}

	private static void Tell(Player player, string message, Tile tile) {
		if (player.isHuman) {
			new MsgShowTemporaryPopup(player.id, message, tile).send();
		}
	}
}
