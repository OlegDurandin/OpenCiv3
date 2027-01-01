using System.Collections.Generic;

namespace C7GameData {
	// Extra yield added to tiles for a player in a golden age.
	public struct GoldenAgeBonus {
		public int Shields;
		public int Commerce;
	}

	// How one civilization regards another's culture (Civ3's "cultural
	// opinions", the BIQ's CULT section): it holds the opinion when the other
	// civilization's culture is at least ratioNumerator / ratioDenominator
	// times its own. The opinion of the conquered towards the conqueror sets
	// the chance, in percent, that a citizen resists when its city is taken
	// and that a resister keeps resisting each turn. See Resistance.
	// It also helps or hinders propaganda, see Espionage.
	public class CulturalOpinion {
		public string name;
		public int ratioNumerator;
		public int ratioDenominator;
		public int initialResistanceChance;
		public int continuedResistanceChance;
		// Added to the chance, in percent, that propaganda by the civilization
		// held in this regard sways a citizen (see Espionage).
		public int propagandaChance;
	}

	// One of Civ3's diplomatic and espionage missions (the BIQ's ESPN
	// section): what it costs at least, and who can run it.
	public class EspionageMissionRule {
		public int baseCost;
		public bool byDiplomat;
		public bool bySpy;
	}

	public class Rules {
		// read from the BIQ's RULE section when importing Civ3 data
		public int GoldenAgeDuration = 20;
		// BIQ default for the AI leader level. Older saves without a baseline
		// keep using the selected difficulty.
		public int? AiCorruptionDifficulty;
		// Defense against bombardment. Older saves lack the RULE fields.
		public int BuildingDefensiveBonus = 16;
		public int CitizenDefensiveBonus = 16;
		// Not in Civ3's BIQ, so this is also the default for Civ3 imports and anything that doesn't specify it
		public GoldenAgeBonus GoldenAgeBonuses = new() { Shields = 1, Commerce = 1 };
		// Null keeps the legacy save format when the option is not set.
		public bool? AcceleratedProduction;
		internal bool FastProduction => AcceleratedProduction == true;

		// Apply speed after difficulty and trait discounts. Never turn a
		// positive cost into a free item, or charge for continuous Wealth.
		internal int ProductionCost(int cost) =>
			FastProduction && cost > 0 && cost != int.MaxValue ? System.Math.Max(1, cost / 2) : cost;

		public int MaximumResearchTime;
		public int MinimumResearchTime;
		public int ShieldValueInGold;
		public int ForestValueInShields;
		public int CitizenValueInShields;
		public int TurnPenaltyForEachHurrySacrifice;
		// How long each drafted citizen keeps one citizen unhappy (BIQ RULE).
		public int TurnPenaltyForEachDraftedCitizen = 20;
		// Gold per shield of difference when upgrading a unit (BIQ RULE).
		public int UpgradeCost = 3;
		// The smallest city that may draft (Civilopedia: "not less than 7").
		public int DraftMinimumCitySize = 7;
		public int MaximumLevel1CitySize;
		public int MaximumLevel2CitySize;
		public int FoodPerCitizen = 2;
		public int FoodNeededToGrowForLevel1Cities = 20;
		public int FoodNeededToGrowForLevel2Cities = 40;
		public int FoodNeededToGrowForLevel3Cities = 60;
		public int CapitalNeighborDistance = 8; // for capital relocation calculations
		public float BuildingDiscountForCivTraits = .5f;
		public string StartUnitType1;
		public string StartUnitType2;
		public string ScoutUnitType;
		public int MaxRankOfWorkableTiles;
		public int BarbarianCampGold = 25; // gold for dispersing a barbarian camp; not in Civ3's BIQ, so this is also the default for Civ3 saves and older OpenCiv3 saves
		public int DefaultDealDuration;
		public float TreasuryInterestRate = .05f;
		public int MaxInterest = 50;
		public int ShieldCostPerGold;
		public float ShieldRateForDisbanding; // per cent
		public bool AllowLesserUnitProduction; // for example, allow building a Spearman/Pikeman when we can build a Musketman (simultaneously)
		public int RadarTileVisibility; // how many tiles, a unit with the Radar ability, can see ahead

		// A conqueror keeps the culture a city gathered (scenario option).
		public bool RetainCultureOnCapture;

		// Military great leaders and armies: the unit an elite unit's victory
		// can create, the unit a leader turns into to create an army, and how
		// many cities each army needs.
		public string BattleCreatedUnit = "Leader";
		public string BuildArmyUnit = "Army";
		public int CitiesNeededToSupportAnArmy = 4;

		// "Determines the cost of each future technology. Default is 400"
		// (editor help), on the scale of the other technologies' costs. Zero
		// means there are none.
		public int FutureTechCost;

		public static readonly ID FutureTechId = new("future-tech", 1);
		private Tech futureTech;
		[System.Text.Json.Serialization.JsonIgnore]
		public Tech FutureTech {
			get {
				if (FutureTechCost <= 0) return null;
				return futureTech ??= new Tech {
					id = FutureTechId, Name = "Future Technology", Cost = FutureTechCost,
					EraCivilopediaName = EraUtils.MODERN_ERA_CVLPD,
				};
			}
		}

		// What land units with the Enslave ability turn their victims into.
		public string SlaveUnit = "Worker";

		// The chance that an elite unit's victory over another civilization
		// creates a leader, and that chance when the civilization has a building
		// that increases it (the Heroic Epic). Civ3 doesn't store these in the
		// BIQ; the values are the ones the Civ3 community measured.
		public float LeaderChance = 1f / 16;
		public float IncreasedLeaderChance = 1f / 12;

		// How many military leaders a civilization can have at once.
		public int MaxMilitaryLeaders = 1;

		// Scientific leaders: the chance that being the first civilization to
		// research a technology produces one, a higher chance for Scientific
		// civilizations, and how many a civilization can have at once. Civ3
		// doesn't store the chances; these are the Civ3 community's figures.
		public bool AllowScientificLeaders = true;
		public float ScientificLeaderChance = .03f;
		public float ScientificLeaderChanceForScientificCivs = .05f;
		public int MaxScientificLeaders = 1;

		// An Age of Science multiplies the research of every city by this, for
		// as many turns as a golden age lasts.
		public float ScienceAgeMultiplier = 1.25f;

		// Estimated chance of losing each ordinary non-cultural improvement on conquest.
		public float CaptureBuildingLossChance = .25f;

		// The chance that a ship that can sink (a Galley on a sea or an ocean
		// square, a Caravel on an ocean square) is lost when it ends its turn
		// there. The manual gives 50%. Seafaring ships sink less often, but no
		// source says how much less: half the chance is our choice.
		public float SinkingChance = .5f;
		public float SinkingChanceForSeafaringCivs = .25f;

		// Cultural conversion: whether cities can defect to a civilization of
		// greater culture (Civ3's "Allow Cultural Conversions", on by default),
		// and what the flip points are divided by to get the chance when the
		// two capitals are equally far (2000 in Civ3). See CultureFlip.
		public bool AllowCulturalConversions = true;
		public float CultureFlipDivisor = 2000;

		// The culture of one city, and of all of a civ's cities on a standard
		// map, that wins a cultural victory (the editor's scenario
		// properties; see CulturalVictory).
		public int OneCityCultureWin = 20000;
		public int AllCitiesCultureWin = 100000;

		// The share of the world's land inside a civ's borders, and of the
		// world's population in its cities, that wins a domination victory
		// (the editor's scenario properties: 66% each in Conquests, though
		// the Civilopedia says 70%).
		public int DominationTerrainPercent = 66;
		public int DominationPopulationPercent = 66;

		// Under elimination, a civilization is out of the game once it has
		// lost this many cities (the editor's "maximum cities lost", 1 in
		// Conquests). See Regicide.
		public int CityEliminationCount = 1;

		// How many kings each civilization starts with under mass regicide.
		// Not in the BIQ: players report seven.
		public int MassRegicideKings = 7;

		// The gold each civilization starts with (the editor's "starting
		// treasury"). A reborn civilization gets ten times as much.
		public int StartingTreasury = 10;

		// Victory points (the editor's "Victory Point Limits", Conquests'
		// values; see VictoryPoints): the points that win, and what a great
		// wonder (per tenth of its shields), a unit defeated in battle (per
		// tenth of its shields), an advance (per unit of its cost), a captured
		// city (per citizen) and a victory location held for a turn are
		// worth.
		public int VictoryPointLimit = 50000;
		public int WonderVictoryPoints = 10;
		public int UnitKillVictoryPoints = 5;
		public int AdvanceVictoryPoints = 5;
		public int CityConquestVictoryPoints = 100;
		public int VictoryLocationPoints = 25;
		public string FlagUnit;
		public int FlagPoints = 1000;
		public int FlagGold;
		public bool CaptureAnyFlag;
		public bool RespawnFlags;

		// Cultural opinions, from the most to the least impressed. These are
		// Civ3's values, also the default for rulesets without them.
		public List<CulturalOpinion> CulturalOpinions = [
			new() { name = "In Awe Of", ratioNumerator = 3, ratioDenominator = 1, initialResistanceChance = 40, continuedResistanceChance = 30, propagandaChance = 30 },
			new() { name = "Admirers Of", ratioNumerator = 2, ratioDenominator = 1, initialResistanceChance = 50, continuedResistanceChance = 40, propagandaChance = 25 },
			new() { name = "Impressed With", ratioNumerator = 1, ratioDenominator = 1, initialResistanceChance = 60, continuedResistanceChance = 50, propagandaChance = 20 },
			new() { name = "Unimpressed By", ratioNumerator = 3, ratioDenominator = 4, initialResistanceChance = 70, continuedResistanceChance = 60, propagandaChance = 10 },
			new() { name = "Dismissive Of", ratioNumerator = 1, ratioDenominator = 2, initialResistanceChance = 80, continuedResistanceChance = 70, propagandaChance = 5 },
			new() { name = "Disdainful Of", ratioNumerator = 1, ratioDenominator = 3, initialResistanceChance = 90, continuedResistanceChance = 80, propagandaChance = 3 },
		];

		// In the order of the BIQ: establish embassy, investigate city, steal
		// technology, steal world map, plant spy, steal plans, initiate
		// propaganda, sabotage production, expose enemy spy. These are Civ3's
		// values, also the default for rulesets without them.
		public List<EspionageMissionRule> EspionageMissions = [
			new() { baseCost = 20, byDiplomat = true },
			new() { baseCost = 10, byDiplomat = true, bySpy = true },
			new() { baseCost = 10, byDiplomat = true, bySpy = true },
			new() { baseCost = 1, bySpy = true },
			new() { baseCost = 60, bySpy = true },
			new() { baseCost = 10, bySpy = true },
			new() { baseCost = 100, bySpy = true },
			new() { baseCost = 10, bySpy = true },
			new() { baseCost = 80, bySpy = true },
		];

		// The chance, in percent, that a fighter on air superiority or a SAM
		// battery takes on a plane bombing nearby; stealth planes have their
		// own, smaller one.
		public int InterceptChance = 50;
		public int StealthInterceptChance = 5;

		// The chance a civ with Strategic Missile Defense shoots down a
		// nuclear missile whose blast would affect it.
		public int MissileInterceptChance = 75;

		// Indexed by BLDG.SpaceshipPart. Legacy saves and the default
		// ruleset have no RULE array and need one of each component.
		public int[] SpaceshipPartRequirements;

		// Each volcano erupts at least once in this many years (the editor's
		// Disasters page; 5000 in Conquests).
		public int EruptionPeriod = 5000;

		// One check per active plant during sustained disorder.
		public int MeltdownChancePercent = 10;

		// The chance a turn that people riot in a city left in civil disorder
		// (the editor's "Chance of Rioting"); see Riots.
		public int RiotChancePercent = 20;

		public int MinimumPopulationForWeLoveTheKing = 6; // smallest city that can celebrate "We Love the King Day"
	}
}
