using System.Collections.Generic;
using System.Text.Json.Serialization;

namespace C7GameData {
	/**
	 * Represents a civilization, such as the French, which can be
	 * assigned to a player.
	 */
	public enum Gender {
		Male,
		Female,
	}

	public class CultureGroup() {
		public int index { get; init; }
		public string name { get; init; }
	}

	public class Civilization {
		public enum Trait {
			Militaristic,
			Commercial,
			Expansionist,
			Scientific,
			Religious,
			Industrious,
			Agricultural,
			Seafaring,
		}

		public Civilization() { }

		public Civilization(string name) {
			this.name = name;
		}
		public string name;
		public string civilopediaEntry;

		// `noun` is "Americans" for "America", or "Spanish" for "Spain", etc.
		public string noun;
		// `adjective` is "American" for "America", or "Celtic" for "Celts", etc.
		public string adjective;
		public string leader;
		public int primaryColorIndex;
		public int secondaryColorIndex;
		public Gender leaderGender;
		// What other leaders are announced as: "Empress" for Catherine.
		public string leaderTitle;

		[JsonIgnore]
		public CultureGroup cultureGroup { get; private set; }

		// This is null during gameplay to discourage usage, and instead use the cultureGroup
		// It's only used for saving/loading
		public string cultureGroupKey;

		public void SetCultureGroup(int index, string cultureGroupName) {
			cultureGroupKey = null;
			var cg = new CultureGroup {
				index = index,
				name = cultureGroupName
			};
			cultureGroup = cg;
		}

		// Like `art\advisors\LZ_all.pcx` for the English.
		public string leaderArtFile;
		// Full-size diplomatic portraits, one FLC per era in imported rules.
		public string[] leaderFlics;

		public List<string> cityNames = new List<string>();

		// The names given, in order, to the military great leaders this
		// civilization's units earn in battle.
		public List<string> greatLeaderNames = new List<string>();

		// The names given, in order, to this civilization's scientific leaders.
		public List<string> scientificLeaderNames = new List<string>();

		// The IDs of all the techs that this civ starts with.
		public HashSet<ID> startingTechs = new();

		// The traits that this civilization has.
		public HashSet<Trait> traits = new();

		public bool isBarbarian = false;

		// How warlike the AI leading this civilization is, from -2 (peaceful)
		// to 2 (aggressive), as in the editor's "aggression level".
		public int aggression = 0;

		// FLAV rows for each possible item flavor, restricted to the
		// columns selected by this civilization. Unflavored civs need none.
		public int[][] flavorPreferences;

		internal int FlavorAffinity(int flavors) {
			if (flavors == 0 || flavorPreferences == null) return 50;
			int sum = 0, pairs = 0;
			for (int i = 0; i < flavorPreferences.Length; i++) {
				if ((flavors & (1 << i)) == 0) continue;
				foreach (int rating in flavorPreferences[i]) {
					if (rating >= 100) return 100;
					sum += rating;
					pairs++;
				}
			}
			return pairs > 0 ? sum / pairs : 50;
		}

		// The names of the governments the AI leading this civilization likes
		// and dislikes, if any.
		public string favoriteGovernment;
		public string shunnedGovernment;

		// The editor's civilization governor: whether the AI leading this
		// civilization builds culture often or never, and whether it never
		// builds great or small wonders.
		public bool cultureOften;
		public bool cultureNever;
		// The other kinds of production it is told to build often or never.
		// See BuildPreferences.
		public enum BuildKind {
			OffensiveLandUnits, DefensiveLandUnits, Artillery, Settlers, Workers, NavalUnits, AirUnits,
			Growth, Production, Happiness, Science, Wealth, Trade, Exploration,
		}
		public HashSet<BuildKind> buildOften = [];
		public HashSet<BuildKind> buildNever = [];
		public bool noWonders;
		public bool noSmallWonders;

		// The name of the unit that is this civilization's king under
		// regicide (the BIQ's king unit of the civ, e.g. Caesar for Rome).
		public string kingUnit;

		public class SettlerTileAdjustments {
			public int DistancePenaltyRadius = 4;

			// Resource bonuses are for first access. Additional sources
			// retain part of the bonus for trade.

			// multipliers
			public float CommerceYieldBonus = 2;
			public float DistancePenalty = -2;
			public float FoodYieldBonus = 5;
			public float ProductionYieldBonus = 3;

			// constants
			public float HillsBonus = 10;
			public float LuxuryResourceBonus = 15;
			public float StrategicResourceBonus = 20;
			public float WaterBonus = 10;
		}

		public SettlerTileAdjustments Adjustments = new();
	}
}
