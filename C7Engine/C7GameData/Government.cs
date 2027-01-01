using System;
using System.Collections.Generic;
using System.Text.Json.Serialization;

namespace C7GameData {
	public class Government {
		public ID id;
		public string name;
		public string civilopediaEntry;

		// How the people address the ruler, see RulerTitle.
		public List<RulerTitlePair> rulerTitles = new();

		// If non-null, the tech required to use this government.
		public ID prerequisiteTech;

		// If true, this is the starting government.
		public bool defaultType;

		// If true, this is the government used while switching governments.
		public bool transitionType;

		// The "despotism penalty" applies for this goverment; reduces all
		// commerce, production and food output done by citizen laborers by -1
		// when they produce more than 2.
		public bool hasTilePenalty {
			get => _hasTilePenalty;
			set {
				_hasTilePenalty = value;
				if (value) {
					tileModifier += TilePenalty;
				}
			}
		}
		private bool _hasTilePenalty;

		// +1 commerce any tile with at least 1 commerce.
		public bool hasTradeBonus {
			get => _hasTradeBonus;
			set {
				_hasTradeBonus = value;
				if (value) {
					tileModifier += TradeBonus;
				}
			}
		}
		private bool _hasTradeBonus;

		// Editor help: "no culture is gained in cities where less than half of
		// the population of the city is from the same race as the controlling
		// civilization" (Fascism).
		public bool xenophobic;

		// Editor help: "When switching to the selected government, each town in
		// the nation loses 1 population, each city loses 2 population, and each
		// metropolis loses 3 population" (Fascism).
		public bool forcedResettlement;

		[JsonIgnore]
		public Action<Tile.Yield> tileModifier;

		// See https://codehappy.net/apolyton/threads/46801-1.htm and
		// https://forums.civfanatics.com/threads/everything-about-corruption-c3c-edition.76619/.
		public enum CorruptionType {
			Minimal,
			Nuisance,
			Problematic,
			Rampant,
			Catastrophic,
			Communal,
			Off
		};
		public CorruptionType corruptionType;

		public enum HurryProductionType {
			CannotHurry,
			ForcedLabor,
			PaidLabor,
		};
		public HurryProductionType hurryingType;

		// How strongly citizens tire of war under this government, see
		// WarWeariness: 0 none, 1 low (Republic, Feudalism), 2 high (Democracy).
		public int warWeariness;

		public int draftLimit;
		public int militaryPoliceLimit;

		// The chance, in percent, that a foreign citizen in a city under this
		// government takes on the city's nationality each turn.
		public int assimilationChance;

		// Added to a citizen's chance of resisting, in percent, when a city
		// under this government rules citizens of a civilization under the
		// named government: e.g. -5 for Democracy over Anarchy. See Resistance.
		public Dictionary<string, int> resistanceModifiers = new();

		// Added to the chance, in percent, that propaganda by a civilization
		// under this government sways a citizen of a city whose civilization
		// is under the named government (Civ3's "bribery modifiers"): e.g.
		// +30 for Democracy against Despotism. See Espionage.
		public Dictionary<string, int> briberyModifiers = new();

		// The mission that can't be run against a civilization under this
		// government, as its place in Rules.EspionageMissions, or -1. Democracy
		// is immune to propaganda (6) in the standard rules.
		public int immuneToMission = -1;

		// How experienced the agents of our embassies and our spies are: 0
		// conscript, 1 regular, 2 veteran, 3 elite. Spies of Communism and
		// Fascism are veterans in the standard rules. See Espionage.
		public int diplomatLevel = 1;
		public int spyLevel = 1;

		// Read from saves made before the levels were kept. Never written.
		public bool immuneToPropaganda { set { if (value) immuneToMission = Espionage.RuleIndex(Espionage.Mission.Propaganda); } }
		public bool veteranSpies { set { if (value) spyLevel = 2; } }

		// How fast workers work under this government, in steps of 50%: in the
		// Civ3 rules Anarchy has 1 (50%), most governments 2 (100%), Democracy
		// 3 (150%) and Fascism 4 (200%).
		public int workerRate;

		// Multiplier on worker speed, 1.0 being the normal speed. Rulesets
		// without a worker rate work at normal speed.
		public float WorkerSpeedMultiplier() {
			return workerRate > 0 ? workerRate / 2f : 1f;
		}

		// Older saves have no maintenance setting. Use the standard rules
		// for those, but allow a scenario to override them in either direction.
		public bool? requiresMaintenance;
		internal bool ChargesBuildingUpkeep => requiresMaintenance ?? !transitionType;
		public int scienceRateCap = 10;
		public int freeUnits;
		public bool allUnitsFree;
		public int freeUnitsPerTown;
		public int freeUnitsPerCity;
		public int freeUnitsPerMetropolis;
		public int unitCost;

		private static void TradeBonus(Tile.Yield yield) {
			if (yield.type == Tile.YieldType.Commerce && yield.baseYield > 0) {
				yield.bonus += 1;
			}
		}

		private static void TilePenalty(Tile.Yield yield) {
			Tile t = yield.tile;

			// Agricultural civs keep the third food of their city center when the
			// city has fresh water access. Shields and commerce are still penalized.
			bool exempt = yield.type == Tile.YieldType.Food
				&& t.HasCity()
				&& t.cityAtTile.owner.IsAgricultural()
				&& t.cityAtTile.hasFreshwaterAccess;

			if (!exempt) {
				yield.penalty += yield.yield > 2 ? 1 : 0;
			}
		}
	}
}
