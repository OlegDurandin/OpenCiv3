using System;
using System.Linq;
using C7GameData;
using Serilog;

namespace C7Engine {
	// Civ3's cultural conversion ("culture flip"): a city can defect to a
	// civilization whose culture outweighs its owner's.
	//
	// The Civilopedia (GCON_Conversion) lists the factors: foreign citizens,
	// disorder, propaganda and a nearby foreign border or capital make it more
	// likely; land troops in the city, We Love the King Day and a nearby own
	// capital make it less likely. The numbers are from the formula Firaxis
	// gave the Civ3 community (Soren Johnson via Dan Magaha, CivFanatics,
	// "Culture-Flipping Exposed", and the Civ3 FAQ):
	//
	//   chance = [(F + T) * C * H * (their culture / our culture) - G] * distance / 2000
	//
	// - F: the city's citizens of the other civilization's nationality,
	//   resisters counting twice.
	// - T: squares of the city's radius inside the other civilization's
	//   borders.
	// - C: 2 if the other civilization has more historic culture in the city
	//   (why conquered cities flip back), otherwise 1.
	// - H: 2 in civil disorder, 1/2 during We Love the King Day.
	// - Culture: both civilizations' total culture.
	// - distance: the city's distance to its owner's capital over its distance
	//   to the other civilization's capital, kept between 1/4 and 4 (the
	//   community's "D ranges from 500 to 8000"). A capital never flips.
	// - G: land combat units in the city (attack and defense of at least 1).
	//
	// The roll happens once a turn for every city, against the civilization
	// most likely to win it. Barbarians neither lose nor gain cities this way,
	// and the rule can be turned off (Civ3's "Allow Cultural Conversions").
	public static class CultureFlip {
		private static ILogger log = Log.ForContext<City>();

		public const float MinDistanceRatio = .25f;
		public const float MaxDistanceRatio = 4f;

		// The chance, between 0 and 1, that the city defects to the player this
		// turn.
		public static double Chance(City city, Player other) {
			Player owner = city.owner;
			if (!owner.rules.AllowCulturalConversions || other == owner || other.isBarbarians || owner.isBarbarians || other.defeated || city.IsCapital()) {
				return 0;
			}
			// TurnHandling increments the calendar before checking conversions.
			// The first interturn after conquest is safe for the garrison.
			if (city.lastConquestTurn is int captured && EngineStorage.gameData.turn - captured <= 1)
				return 0;
			City ourCapital = owner.cities.Find(c => c.IsCapital());
			City theirCapital = other.cities.Find(c => c.IsCapital());
			if (theirCapital == null) {
				return 0;
			}

			// Resisters count twice.
			int foreigners = city.residents.Where(r => r.nationality == other.civilization).Sum(r => r.isResisting ? 2 : 1);
			int foreignTiles = city.location
				.GetTilesWithinRankDistance(owner.rules.MaxRankOfWorkableTiles)
				.Count(t => t != city.location && t.OwningPlayer() == other);
			if (foreigners + foreignTiles == 0) {
				return 0;
			}

			double points = foreigners + foreignTiles;
			if (city.GetCultureFor(other) > city.GetCultureFor(owner)) {
				points *= 2;
			}
			if (city.isInCivilDisorder) {
				points *= 2;
			}
			if (city.celebratingWeLoveTheKingDay) {
				points /= 2;
			}
			points *= (double)Math.Max(1, TotalCulture(other)) / Math.Max(1, TotalCulture(owner));
			// Distance changes the remaining risk, never the number of troops
			// needed to suppress a flip (https://civfanatics.com/civ3/faq/).
			points -= Garrison(city);
			points *= DistanceRatio(city, ourCapital, theirCapital);

			return Math.Clamp(points / owner.rules.CultureFlipDivisor, 0, 1);
		}

		// How much farther the city is from its owner's capital than from the
		// other civilization's. Without a capital of its own the city is as
		// far as it can be.
		private static double DistanceRatio(City city, City ourCapital, City theirCapital) {
			if (ourCapital == null) {
				return MaxDistanceRatio;
			}
			double ours = city.location.DistanceTo(ourCapital.location);
			double theirs = Math.Max(1, city.location.DistanceTo(theirCapital.location));
			return Math.Clamp(ours / theirs, MinDistanceRatio, MaxDistanceRatio);
		}

		public static int TotalCulture(Player player) => player.cities.Sum(c => c.GetCulture());

		// The owner's land combat units in the city. An army counts as one
		// unit, and only when it has units in it.
		public static int Garrison(City city) {
			return city.location.unitsOnTile.Count(u =>
				u.owner == city.owner && u.IsLandUnit() && !u.IsLoaded()
				&& (u.IsArmy() ? u.IsCombatUnit() : u.unitType.attack >= 1 && u.unitType.defense >= 1));
		}

		// The civilization most likely to win the city this turn, and the
		// chance.
		public static (Player player, double chance) MostLikely(City city, GameData gameData) {
			Player best = null;
			double bestChance = 0;
			foreach (Player other in gameData.players) {
				double chance = Chance(city, other);
				if (chance > bestChance) {
					best = other;
					bestChance = chance;
				}
			}
			return (best, bestChance);
		}

		// Rolls for every city, once a turn.
		public static void CheckAllCities(GameData gameData) {
			if (!gameData.rules.AllowCulturalConversions) {
				return;
			}
			foreach (City city in gameData.cities.ToList()) {
				// A city destroyed or taken earlier in the loop.
				if (!gameData.cities.Contains(city)) {
					continue;
				}
				(Player other, double chance) = MostLikely(city, gameData);
				if (other == null || GameData.rng.NextDouble() >= chance) {
					continue;
				}
				log.Information($"{city.name} defects from {city.owner} to {other} (chance {chance:P2})");
				CityInteractions.FlipCity(city, other);
			}
		}
	}
}
