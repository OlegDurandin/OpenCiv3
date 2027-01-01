using System.Collections.Generic;
using System.Linq;
using System.Text.Json.Serialization;

namespace C7GameData.Save {

	public class SavePlayer {
		public ID id;
		public int primaryColorIndex;
		public int secondaryColorIndex;
		public bool human = false;
		public int? corruptionDifficultyIndex;
		public bool hasPlayedCurrentTurn = false;
		public bool defeated = false;
		public bool mobilized;
		public bool isIncludedInGame = true;
		public bool canBePicked = true;
		public bool skipFirstTurn = false;

		public string civilization;

		public List<TileLocation> reconTiles = new();
		public List<TileLocation> tileKnowledge = new List<TileLocation>();
		public Dictionary<string, List<string>> knownTerrainImprovements = new ();

		// A map from player id to the relationship this player has with the other player.
		public Dictionary<string, PlayerRelationship> playerRelationships = new();

		// The list of techs known by this player.
		public HashSet<ID> knownTechs = new();
		// Starting technologies of eras this player hasn't reached yet.
		public List<ID> laterStartingTechs = [];

		// The tech the player is currently researching.
		public ID currentlyResearchedTech;

		// The tech queue the player is currently researching.
		public List<ID> researchQueue = new();
		public int futureTechs;

		// How many free tech advances the player still has to spend.
		public int freeTechsRemaining;

		// The player starts the game in an era it has just entered and is
		// scientific: the game gives it a random advance when it is created.
		public bool hasScientificAdvanceDue;

		public bool usedNuclearWeapons;

		public List<string> spaceshipParts = new();

		// The civilopedia name of the era this player is in.
		//
		// The civilopedia name is what is used for art lookups, not the actual
		// name.
		public string eraCivilopediaName;

		public CampaignPlan campaign;
		public ID initialTradeCenter;
		[JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
		public List<TileLocation> openingTradeWaters;
		public int turnsUntilPriorityReevaluation = 0;

		// The values of the science/happiness/tax sliders (tax is implicit)
		// A value of 1 => 10%, a value of 10 => 100%.
		//
		// INVARIANT: LuxuryRate + ScienceRate + TaxRate = 10
		public List<ProductionOrder> productionPlan = [];
		public int luxuryRate = 0;
		public int scienceRate = 5;
		public int taxRate = 5;

		// The amount of gold this player has.
		public int gold = 0;

		// The number of "beakers" (gold) spent on the currently researched
		// tech.
		public int beakers = 0;

		// The number of turns the player has been researching the current tech.
		public int turnsResearched = 0;

		// If the government is anarchy (or a govt with the transition bool set
		// to true), the turn number at which switching governments is allowed.
		public int inAnarchyUntilTurn = 0;

		// -1 if this player has not yet had a golden age, otherwise the turn on which it ends.
		public int goldenAgeEnds = -1;

		// Whether one of this player's armies has won a battle, and how many
		// military great leaders this player has had.
		public bool hasVictoriousArmy;
		public bool hasRespawned;
		public int greatLeadersCreated;
		public int scientificLeadersCreated;
		public int dealsBroken;
		public List<ID> brokenDealPartners = new();
		public HashSet<int> barbarianFoes = new();
		public bool abusedRightOfPassage;
		public int citiesLost;
		public int victoryPoints;
		public int lastWordBrokenTurn;
		public int scienceAgeEnds = -1;
		public bool justLostCapital;

		// The current government of the player.
		public ID governmentId;

		public string alliance;

		// Used when importing from .biq, to make it easier to distinguish barbarians from other players.
		// It's not meant to be saved in the json.
		[JsonIgnore]
		public bool isBarbarian { get; init; }

		public Player ToPlayer(GameMap map, List<Civilization> civilizations, List<Government> governments, List<Tech> techs, Rules rules, HashSet<Alliance> alliances) {
			Player player = new Player{
				id = id,
				isHuman = human,
				corruptionDifficultyIndex = corruptionDifficultyIndex,
				isIncludedInGame = isIncludedInGame,
				canBePicked = canBePicked,
				alliance = alliance is not null ? alliances.First(a => a.name == alliance) : null,
				hasPlayedThisTurn = hasPlayedCurrentTurn,
				skipFirstTurn = skipFirstTurn,
				defeated = defeated,
				primaryColorIndex = primaryColorIndex,
				secondaryColorIndex = secondaryColorIndex,
				civilization = civilization is not null ? civilizations.Find(civ => civ.name == civilization) : null,
				knownTechs = knownTechs,
				laterStartingTechs = [.. laterStartingTechs ?? []],
				eraCivilopediaName = eraCivilopediaName,
				productionPlan = new(productionPlan),
				luxuryRate = luxuryRate,
				scienceRate = scienceRate,
				taxRate = taxRate,
				gold = gold,
				campaign = campaign,
				initialTradeCenter = initialTradeCenter,
				openingTradeWaters = openingTradeWaters?.Select(loc => map.tileAt(loc.X, loc.Y)).ToHashSet(),
				turnsUntilPriorityReevaluation = turnsUntilPriorityReevaluation,
				inAnarchyUntilTurn = inAnarchyUntilTurn,
				goldenAgeEnds = goldenAgeEnds,
				hasVictoriousArmy = hasVictoriousArmy,
				hasRespawned = hasRespawned,
				greatLeadersCreated = greatLeadersCreated,
				scientificLeadersCreated = scientificLeadersCreated,
				dealsBroken = dealsBroken,
				brokenDealPartners = new List<ID>(brokenDealPartners),
				barbarianFoes = [.. barbarianFoes ?? []],
				abusedRightOfPassage = abusedRightOfPassage,
				citiesLost = citiesLost,
				victoryPoints = victoryPoints,
				lastWordBrokenTurn = lastWordBrokenTurn,
				scienceAgeEnds = scienceAgeEnds,
				justLostCapital = justLostCapital,
				mobilized = mobilized,
				government =governments.Find(x => x.id == governmentId),
				rules = rules,
			};
			foreach (TileLocation loc in tileKnowledge) {
				var tile = map.tileAt(loc.X, loc.Y);
				player.tileKnowledge.AddTileToKnown(tile, recomputeActiveTiles: false);
			}
			player.tileKnowledge.reconTiles.UnionWith(reconTiles.Select(loc => map.tileAt(loc.X, loc.Y)).Where(Tile.IsTileValid));
			player.tileKnowledge.RecomputeActiveTiles();

			player.tileKnowledge.FromSerializedImprovementsData(knownTerrainImprovements);

			foreach (KeyValuePair<string, PlayerRelationship> keyValuePair in this.playerRelationships) {
				player.playerRelationships.Add(ID.FromString(keyValuePair.Key), keyValuePair.Value);
			}

			// Because of the custom setter we need to set the researched tech
			// and then set the beakers and turns researched - otherwise they'd
			// be reset by the setter.
			player.SetCurrentlyResearchedTech(currentlyResearchedTech);
			player.beakers = beakers;
			player.turnsResearched = turnsResearched;

			foreach (ID techId in researchQueue) {
				Tech tech = techId == Rules.FutureTechId ? rules.FutureTech : techs.Find(x => x.id == techId);
				player.AddTechItemToResearchQueue(tech);
			}

			player.freeTechsRemaining = freeTechsRemaining;
			player.futureTechs = futureTechs;
			player.usedNuclearWeapons = usedNuclearWeapons;
			player.spaceshipParts = new List<string>(spaceshipParts ?? []);

			if (player.civilization.isBarbarian) {
				player.canBePicked = false;
			}

			return player;
		}

		public SavePlayer() { }

		public SavePlayer(Player player) {
			id = player.id;
			isIncludedInGame = player.isIncludedInGame;
			canBePicked = player.canBePicked;
			alliance = (player.isBarbarians || player.alliance == null) ? null : player.alliance.name;
			primaryColorIndex = player.primaryColorIndex;
			secondaryColorIndex = player.secondaryColorIndex;
			human = player.isHuman;
			corruptionDifficultyIndex = player.corruptionDifficultyIndex;
			hasPlayedCurrentTurn = player.hasPlayedThisTurn;
			defeated = player.defeated;
			civilization = player.civilization?.name;
			// TODO: this should be computed by looking at cities defined in the save
			// so that adding cities in the save structure doesn't require updating this value
			reconTiles = player.tileKnowledge.reconTiles.Select(t => new TileLocation(t)).ToList();
			tileKnowledge = player.tileKnowledge.AllKnownTiles().ConvertAll(tile => new TileLocation(tile));
			campaign = player.campaign;
			initialTradeCenter = player.initialTradeCenter;
			openingTradeWaters = player.openingTradeWaters?.Select(t => new TileLocation(t)).ToList();
			turnsUntilPriorityReevaluation = player.turnsUntilPriorityReevaluation;
			knownTechs = player.knownTechs;
			laterStartingTechs = [.. player.laterStartingTechs];
			currentlyResearchedTech = player.currentlyResearchedTech;
			researchQueue = new List<ID>(player.ResearchQueue.Select(t => t.id));
			freeTechsRemaining = player.freeTechsRemaining;
			futureTechs = player.futureTechs;
			mobilized = player.mobilized;
			usedNuclearWeapons = player.usedNuclearWeapons;
			spaceshipParts = new List<string>(player.spaceshipParts);
			eraCivilopediaName = player.eraCivilopediaName;
			productionPlan = new(player.productionPlan);
			luxuryRate = player.luxuryRate;
			scienceRate = player.scienceRate;
			taxRate = player.taxRate;
			gold = player.gold;
			beakers = player.beakers;
			turnsResearched = player.turnsResearched;
			inAnarchyUntilTurn = player.inAnarchyUntilTurn;
			goldenAgeEnds = player.goldenAgeEnds;
			hasVictoriousArmy = player.hasVictoriousArmy;
			hasRespawned = player.hasRespawned;
			greatLeadersCreated = player.greatLeadersCreated;
			scientificLeadersCreated = player.scientificLeadersCreated;
			dealsBroken = player.dealsBroken;
			brokenDealPartners = new List<ID>(player.brokenDealPartners);
			barbarianFoes = [.. player.barbarianFoes];
			abusedRightOfPassage = player.abusedRightOfPassage;
			citiesLost = player.citiesLost;
			victoryPoints = player.victoryPoints;
			lastWordBrokenTurn = player.lastWordBrokenTurn;
			scienceAgeEnds = player.scienceAgeEnds;
			justLostCapital = player.justLostCapital;
			governmentId = player.government.id;

			foreach (KeyValuePair<ID, PlayerRelationship> keyValuePair in player.playerRelationships) {
				playerRelationships.Add(keyValuePair.Key.ToString(), keyValuePair.Value);
			}

			foreach (var (tile, improvements) in player.tileKnowledge.KnownTerrainImprovements) {
				if (!improvements.Any()) continue;

				if (!knownTerrainImprovements.ContainsKey(tile.ToString()))
					knownTerrainImprovements[tile.ToString()] = [];

				knownTerrainImprovements[tile.ToString()].AddRange(improvements);
			}
		}

		public override string ToString() {
			if (civilization != null)
				return $"{civilization} [{this.id}]";
			return "";
		}
	}
}
