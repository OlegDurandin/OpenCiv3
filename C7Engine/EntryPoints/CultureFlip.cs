using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using C7GameData;
using Serilog;

namespace C7Engine {
	// Civ3's cultural conversion ("culture flip"): a city can defect to a
	// civilization whose culture outweighs its owner's.
	//
	// The rules are those of Conquests, read from Civ3Conquests.exe (0x4b2960
	// and 0x5633c0). They refine the formula Firaxis gave the community
	// ("Culture-Flipping Exposed" on CivFanatics). Each turn the city rolls
	// against every other civilization in turn until one of them gets it:
	//
	//   chance = points / divisor, all in whole numbers
	//
	// - Points start with the city's citizens of the other nationality,
	//   resisters counting twice, plus the squares of the city's radius inside
	//   the other civilization's borders beyond the first two. 10 at most.
	// - They double in civil disorder, and double again if the other
	//   civilization has more culture in the city.
	// - They are multiplied by the ratio of the civilizations' total culture,
	//   4 at most, and halved during We Love the King Day.
	// - Each land unit able to attack or defend takes away the "military law"
	//   of the owner's difficulty (1 in Civ3). An army counts, and so do the
	//   units in it.
	// - If the owner has just lost its capital, what remains grows by 40%.
	// - The divisor is 2000 times the distance to the other capital over the
	//   distance to the owner's, between 500 and 8000. It is 2000 if either
	//   civilization has no capital.
	//
	// A capital never flips, barbarians neither lose nor gain cities this way,
	// and the rule can be turned off (Civ3's "Allow Cultural Conversions"). A
	// city that changed hands or was founded is safe for a while, see
	// ProtectFromFlips.
	public static class CultureFlip {
		private static ILogger log = Log.ForContext<City>();

		public const int MaxPressure = 10;
		public const int FreeForeignSquares = 2;
		public const int MaxCultureRatio = 4;
		public const int MaxDistanceRatio = 4;

		// How many turns a city is safe after an army took it, and after it
		// changed hands in any other way or was founded.
		public const int SafeTurnsAfterConquest = 1;
		public const int SafeTurnsAfterTransfer = 10;

		// The chance, between 0 and 1, that the city defects to the player this
		// turn.
		public static double Chance(City city, Player other) {
			int points = Points(city, other);
			return points <= 0 ? 0 : Math.Min(1, (double)points / Divisor(city, other));
		}

		private static int Points(City city, Player other) {
			Player owner = city.owner;
			if (!owner.rules.AllowCulturalConversions || other == owner || other.isBarbarians || owner.isBarbarians
				|| other.defeated || city.IsCapital() || city.turnsSafeFromFlips > 0) {
				return 0;
			}

			int foreigners = city.residents.Where(r => r.nationality == other.civilization).Sum(r => r.isResisting ? 2 : 1);
			int foreignSquares = city.location
				.GetTilesWithinRankDistance(owner.rules.MaxRankOfWorkableTiles)
				.Count(t => t != city.location && t.OwningPlayer() == other);
			long points = Math.Min(MaxPressure, foreigners + Math.Max(0, foreignSquares - FreeForeignSquares));
			if (points <= 0) {
				return 0;
			}

			if (city.isInCivilDisorder) {
				points *= 2;
			}
			if (city.GetCultureFor(other) > city.GetCultureFor(owner)) {
				points *= 2;
			}
			long theirs = TotalCulture(other) + 1L, ours = TotalCulture(owner) + 1L;
			points = theirs > MaxCultureRatio * ours ? points * MaxCultureRatio : points * theirs / ours;
			if (city.celebratingWeLoveTheKingDay) {
				points /= 2;
			}
			points -= (long)Garrison(city) * Math.Max(0, owner.PersonalDifficulty(EngineStorage.gameData).MilitaryLaw);
			if (points > 0 && owner.justLostCapital) {
				points = points * 7 / 5;
			}
			return (int)Math.Clamp(points, 0, int.MaxValue);
		}

		// What the points are rolled against.
		private static int Divisor(City city, Player other) {
			int basis = Math.Max(1, (int)city.owner.rules.CultureFlipDivisor);
			City ourCapital = city.owner.cities.Find(c => c.IsCapital());
			City theirCapital = other.cities.Find(c => c.IsCapital());
			if (ourCapital == null || theirCapital == null) {
				return basis;
			}
			int ours = Math.Max(1, city.location.RankDistanceTo(ourCapital.location));
			int theirs = city.location.RankDistanceTo(theirCapital.location);
			return Math.Clamp(basis * theirs / ours, Math.Max(1, basis / MaxDistanceRatio), basis * MaxDistanceRatio);
		}

		public static int TotalCulture(Player player) => player.cities.Sum(c => c.GetCulture());

		// The land units in the city that can attack or defend. The units in an
		// army count beside the army itself, those on a ship don't.
		public static int Garrison(City city) {
			return city.location.unitsOnTile.Count(u => u.owner == city.owner && StandsGuard(u));
		}

		internal static bool StandsGuard(MapUnit u) => u.IsLandUnit()
			&& (u.IsArmy() ? u.IsCombatUnit() : u.unitType.attack > 0 || u.unitType.defense > 0)
			&& (!u.IsLoaded() || (u.Carrier() is MapUnit army && army.IsArmy() && !army.IsLoaded()));

		// A new city, or one that changed hands, doesn't defect for a few turns,
		// and neither do the cities around it that its new owner doesn't hold.
		public static void ProtectFromFlips(City city, GameData gameData, int turns) {
			city.turnsSafeFromFlips = turns;
			foreach (City other in gameData.cities) {
				if (other.owner != city.owner && IsNear(city.location, other.location)) {
					other.turnsSafeFromFlips = Math.Max(other.turnsSafeFromFlips, turns);
				}
			}
		}

		// The square of nine by nine tiles around the city, without its corners.
		private static bool IsNear(Tile city, Tile other) {
			int dx = Math.Abs(city.map.CalculateXDelta(other.XCoordinate, city.XCoordinate));
			int dy = Math.Abs(city.map.CalculateYDelta(other.YCoordinate, city.YCoordinate));
			return dx + dy <= 8 && dx != 8 && dy != 8;
		}

		// An AI takes the city if it is at war with its owner, if the city has
		// a great wonder that works for it or that it built, or if citizens of
		// its own live there. Otherwise only while it holds fewer than twice its
		// optimal number of cities.
		public static bool AIAccepts(City city, Player ai, GameData gameData) {
			return PlayerRelationship.AtWar(ai, city.owner)
				|| city.constructed_buildings.Any(b => b.building.IsGreatWonder()
					&& (b.building.IsActiveFor(ai) || b.builtByPlayer == ai))
				|| city.residents.Any(r => r.nationality == ai.civilization)
				|| ai.cities.Count < 2 * ai.GetAdjustedOptimalCityNumber(gameData);
		}

		// Whether the civilization the city chose takes it in. A human is asked.
		private static async Task<bool> Accepts(City city, Player other, GameData gameData) {
			if (other.isHuman) {
				if (gameData.observerMode) {
					return true;
				}
				new MsgCityWantsToJoin(other, city).send();
				return (await EngineStorage.WaitForMessageToEngine<MsgCityWantsToJoinAnswer>()).accept;
			}
			if (AIAccepts(city, other, gameData)) {
				return true;
			}
			if (city.owner.isHuman) {
				new MsgCityFlipRefused(city.owner.id, city.name, other.civilization.name, city.location).send();
			}
			return false;
		}

		// Rolls for every city, once a turn.
		public static async Task CheckAllCities(GameData gameData) {
			foreach (City city in gameData.cities.ToList()) {
				// A city destroyed or taken earlier in the loop.
				if (!gameData.cities.Contains(city)) {
					continue;
				}
				if (city.turnsSafeFromFlips > 0) {
					--city.turnsSafeFromFlips;
					continue;
				}
				foreach (Player other in gameData.players.ToList()) {
					int points = Points(city, other);
					if (points <= 0) {
						continue;
					}
					int divisor = Divisor(city, other);
					if (GameData.rng.Next(divisor) >= points) {
						continue;
					}
					log.Information($"{city.name} wants to leave {city.owner} for {other} ({points} in {divisor})");
					if (!await Accepts(city, other, gameData)) {
						continue;
					}
					CityInteractions.DefectCity(city, other);
					break;
				}
			}
			foreach (Player player in gameData.players) {
				player.justLostCapital = false;
			}
		}
	}
}
