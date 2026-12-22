using System;
using System.Collections.Generic;
using System.Linq;
using C7Engine;

namespace C7GameData;

// What meets a plane on a bombing mission, in Civ3's order as the players
// worked it out (Apolyton "How do Intercept and Air Supremacy really work?",
// "Flak Units"; CivFanatics "Air units bombing mechanics in the open"):
//
// 1. A fighter on air superiority whose defensive radius (half its
//    operational range) covers the target may intercept: the rules'
//    interception chance (50%, 5% against stealth planes), rolled once for
//    the mission. The two fight it out, attack against defense, until one
//    falls; "If an aircraft is intercepted it will always fail to bomb the
//    target even if it wins the air battle" (Civ3 FAQ).
// 2. A SAM battery (a building with air power) in the target city fires
//    with the same chance; if it does, it shoots the plane down with
//    A/(A+D), A its air power and D the plane's defense, and a plane that
//    survives the shot still turns back (alexman, quoted on Apolyton).
// 3. Up to four units on the square with air defense each take a shot,
//    with a tenth of their air defense as A in the same formula (alexman);
//    a hit downs the plane outright.
//
// Then the plane bombs. The fighters' duel to the last hit point is ours;
// the sources only say that one of the two is destroyed.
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

		MapUnit interceptor = Interceptor(gameData, plane, target);
		if (interceptor != null && random.Next(100) < chance) {
			interceptor.hasInterceptedThisTurn = true;
			MapUnit loser = Dogfight(interceptor, plane, random);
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

		int defense = Math.Max(plane.unitType.defense, 1);
		City city = target.cityAtTile;
		if (city != null && Hostile(city.owner, attacker)) {
			int airPower = city.GetBuildings().Select(b => b.building.airPower).DefaultIfEmpty(0).Max();
			if (airPower > 0 && random.Next(100) < chance) {
				if (random.NextDouble() < (double)airPower / (airPower + defense)) {
					Tell(attacker, TrFormat("Our {0} was shot down over {1}.", plane.GetDisplayName(), city.name), target);
					Tell(city.owner, TrFormat("Our air defenses in {0} shot down an enemy {1}.", city.name, plane.GetDisplayName()), target);
					gameData.RemoveUnit(plane);
					return Outcome.ShotDown;
				}
				Tell(attacker, TrFormat("Our {0} was driven off by the air defenses of {1}.", plane.GetDisplayName(), city.name), target);
				return Outcome.TurnedBack;
			}
		}

		foreach (MapUnit gun in AntiAircraft(target, attacker)) {
			double a = gun.unitType.airDefense / 10.0;
			if (random.NextDouble() < a / (a + defense)) {
				Tell(attacker, TrFormat("Our {0} was shot down by an enemy {1}.", plane.GetDisplayName(), gun.GetDisplayName()), target);
				Tell(gun.owner, TrFormat("Our {0} shot down an enemy {1}.", gun.GetDisplayName(), plane.GetDisplayName()), target);
				gameData.RemoveUnit(plane);
				return Outcome.ShotDown;
			}
		}
		return Outcome.Through;
	}

	// The strongest enemy fighter on air superiority whose radius covers
	// the target and that hasn't intercepted since its last turn.
	public static MapUnit Interceptor(GameData gameData, MapUnit plane, Tile target) {
		return gameData.mapUnits
			.Where(u => u.onAirSuperiority && !u.hasInterceptedThisTurn && u.hitPointsRemaining > 0
				&& u.unitType.actions.Contains(UnitAction.AirSuperiority) && Hostile(u.owner, plane.owner)
				&& Tile.IsTileValid(u.location) && u.location.DistanceTo(target) <= u.InterceptRange())
			.OrderByDescending(u => u.unitType.attack)
			.ThenByDescending(u => u.hitPointsRemaining)
			.FirstOrDefault();
	}

	// The enemy units on the square that shoot at planes, best first.
	public static List<MapUnit> AntiAircraft(Tile target, Player attacker) {
		return target.unitsOnTile
			.Where(u => u.unitType.airDefense > 0 && Hostile(u.owner, attacker) && u.hitPointsRemaining > 0)
			.OrderByDescending(u => u.unitType.airDefense)
			.Take(MaxAntiAircraftShots)
			.ToList();
	}

	// Rounds of the fighter's attack against the plane's defense until one
	// has no hit points left. Returns the loser.
	public static MapUnit Dogfight(MapUnit interceptor, MapUnit plane, Random random) {
		double a = Math.Max(interceptor.unitType.attack, 0);
		double d = Math.Max(plane.unitType.defense, 0);
		if (a + d <= 0) {
			return plane;
		}
		while (interceptor.hitPointsRemaining > 0 && plane.hitPointsRemaining > 0) {
			if (random.NextDouble() < a / (a + d)) {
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
