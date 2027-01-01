using System;
using System.Collections.Generic;
using System.Linq;
using C7Engine.AI.StrategicAI;
using C7Engine;
using C7GameData.Save;
using MoonSharp.Interpreter;
using Serilog;
using static C7GameData.EraUtils;
using static C7GameData.MultiTurnDeal;
using static C7GameData.PlayerRelationship;
using static C7GameData.Tile;
using static C7Engine.Translation;

namespace C7GameData {

	// Store IDs only. Units, routes and diplomatic constraints are re-evaluated each turn.
	public sealed record CampaignPlan(ID Enemy, ID Objective, ID Muster, int Started, bool Overseas, bool Launched = false,
		ID Beachhead = null, int? ObjectiveTurn = null, int? LastRelicConvoyMove = null, int? FirstLandingTurn = null, int? ConsolidatingSince = null,
		List<SeaObstruction> Blockades = null, ID WaitingTransport = null, ReliefColumn Relief = null);

	public sealed record SeaObstruction(ID Tile, int Turn);
	public sealed record ReliefColumn(int LandingTurn, int Distance, List<ID> Troops, ID Battery = null, int? LastAdvance = null);

	public struct PlayerCommerceBreakdown {
		public int corrupted;           // Amount of commerce lost directly to corruption
		public int taxes;               // Amount of treasury income from REGULAR citizens working tiles
		public int taxmenTaxes;         // Amount of treasury income from tax collector specialists
		public int beakers;             // Amount of commerce going to science
		public int happiness;           // Amount of commerce going to entertainment
		public int fromOtherCivs;       // Income from other Civ GPT deals
		public int toOtherCivs;         // Expenses paid to other Civ GPT deals
		public int interest;            // Interest income from Wall Street-flag small wonder
		public int maintenance;         // Expenses due to aggregate building maintenance
		public int unitSupport;         // Expenses due to unit support costs
		public int wealthProduction;    // Amount of extra commerce from "building" an Inflow that produces commerce

		public int Inflows() {
			return corrupted + taxes + taxmenTaxes + beakers + happiness + fromOtherCivs + interest + wealthProduction;
		}

		public int Outflows() {
			return corrupted + beakers + happiness + toOtherCivs + maintenance + unitSupport;
		}

		public int Netflows() {
			return Inflows() - Outflows();
		}

		public int CityInflows() {
			return corrupted + taxes + beakers + happiness + wealthProduction;
		}
	}

	public class Alliance {
		public int index;
		public string name;

		// BIQ can lock one coalition into several simultaneous wars. Save
		// only the overflow here, keeping the legacy AllianceWars dictionary.
		public List<int> additionalEnemies;

		public Alliance(int index, string name) {
			this.index = index;
			this.name = name;
		}
	}

	public class Player {
		private static ILogger log = Log.ForContext<Player>();

		public ID id { get; internal set; }
		public int primaryColorIndex;
		public int secondaryColorIndex;
		public bool isBarbarians { get => civilization.isBarbarian; }
		//TODO: Refactor front-end so it sends player GUID with requests.
		//We should allow multiple humans, this is a temporary measure.
		public bool isHuman = false;
		internal int? corruptionDifficultyIndex;

		// Conquests LEAD records can use a different difficulty from GAME.
		// Use it for corruption, citizens born content and barbarian combat.
		// Support allowances and other AI handicaps still use GAME.
		// Retain the original corruption-specific names in the save format.
		internal Difficulty PersonalDifficulty(GameData game) {
			int index = corruptionDifficultyIndex ?? game.rules?.AiCorruptionDifficulty ?? -1;
			return !isHuman && (uint)index < game.difficulties.Count
				? game.difficulties[index] : game.gameDifficulty;
		}
		public bool hasPlayedThisTurn = false;
		public bool skipFirstTurn = false;

		// Has this player been defeated?
		public bool defeated = false;

		public Civilization civilization;

		// Answers if this player-civ is simply included in the game.
		// Some .biq scenarios contain players/civs in their data
		// that are not a part of the gameplay.
		// ex. Mongols in `4 Middle Ages.biq` scenario.
		public bool isIncludedInGame = true;

		// Answers if the human player can pick and play as this player-civ
		// or is it only an AI player
		public bool canBePicked = true;

		public List<MapUnit> units = new List<MapUnit>();
		public List<City> cities = new List<City>();
		public TileKnowledge tileKnowledge { get; private set; }

		//Ordered list of priority data.  First is most important.
		public List<StrategicPriority> strategicPriorityData = new List<StrategicPriority>();

		// A map from player id to the relationship this player has with the other player.
		public Dictionary<ID, PlayerRelationship> playerRelationships = new();

		// The list of techs known by this player.
		public HashSet<ID> knownTechs = new();
		// Starting technologies of eras this player hasn't reached yet, which
		// come on entering them (Civ3Conquests.exe 0x55e140).
		public List<ID> laterStartingTechs = [];

		// A mapping of resource types to their corresponding tiles within player territory.
		// Provides lookup of controlled resources without scanning the entire map.
		public Dictionary<Resource, List<Tile>> resourcesInBorders;

		// The tech the player is currently researching.
		public ID currentlyResearchedTech { get; private set; }
		// Future technologies researched after the end of the tree. They only
		// add to the score.
		public int futureTechs;

		public List<ProductionOrder> productionPlan = [];

		// A queue of technologies the player has specified they want to research
		public Queue<Tech> ResearchQueue { get; private set; } = new();

		// The civilopedia name of the era this player is in.
		//
		// The civilopedia name is what is used for art lookups, not the actual
		// name.
		public string eraCivilopediaName;

		public CampaignPlan campaign;

		// A turn-zero Conquests save can still credit the city-center trade
		// minimum to the first preplaced town. The palace governs rank as usual.
		internal ID initialTradeCenter;
		internal HashSet<Tile> openingTradeWaters;

		internal bool HasCapitalTrade(City city) {
			if (initialTradeCenter != null && EngineStorage.gameData.turn == 0 && cities.Any(c => c.id == initialTradeCenter))
				return city.id == initialTradeCenter;
			return city.IsCapital();
		}

		public int turnsUntilPriorityReevaluation = 0;

		// The values of the science/happiness/tax sliders (tax is implicit)
		// A value of 1 => 10%, a value of 10 => 100%.
		//
		// INVARIANT: LuxuryRate + ScienceRate + TaxRate = 10
		public int luxuryRate = 0;
		public int scienceRate = 5;
		public int taxRate = 5;

		public int maxScienceRate => government?.scienceRateCap ?? 10;
		public int minScienceRate { get; private set; } = 0;
		public int maxLuxuryRate { get; private set; } = 10;
		public int minLuxuryRate { get; private set; } = 0;

		// The amount of gold this player has.
		private int _gold = 0;
		public int gold {
			get => _gold;
			set {
				if (value < 0) {
					// TODO: the exception is ok for development, but perhaps a warning log
					// and a Math Max function (0, value) is more appropriate at some point
					throw new Exception($"bad gold value of {value} for {this}");
				}
				_gold = value;
			}
		}

		// Whether one of this player's armies has won a battle. Some buildings
		// (the Military Academy, the Heroic Epic) need it.
		public bool hasVictoriousArmy;

		// Whether this computer player has already been reborn once (see
		// Respawn).
		public bool hasRespawned;

		// What WorldNews last knew. Not saved: a loaded game takes stock anew.
		internal HashSet<(ID rival, string wonder)> rivalWonders;
		internal HashSet<Resource> knownSupplies;

		// How many military great leaders this player has had, which picks the
		// name of the next one.
		public int greatLeadersCreated;

		// How many scientific leaders this player has had, which picks the name
		// of the next one.
		public int scientificLeadersCreated;

		// -1 if this player hasn't had an Age of Science, otherwise the turn on
		// which the last one ends.
		public int scienceAgeEnds = -1;

		// The capital changed hands this turn: the other cities are readier to
		// defect until the turn ends (see CultureFlip).
		public bool justLostCapital;
		public bool IsInScienceAge => scienceAgeEnds > 0 && EngineStorage.gameData.turn < scienceAgeEnds;
		public bool ScienceAgeHasEnded => EngineStorage.gameData.turn == scienceAgeEnds;

		// Starts an Age of Science, or restarts the current one: they don't add up.
		public void StartScienceAge() {
			scienceAgeEnds = EngineStorage.gameData.turn + rules.GoldenAgeDuration;
			if (isHuman) {
				new MsgScienceAgeStarted(id).send();
			}
		}

		// -1 if GA has not yet started, otherwise turn on which this player's GA ends
		public int goldenAgeEnds = -1;
		public bool HasHadGA => goldenAgeEnds > 0;
		public bool IsInGA => HasHadGA && EngineStorage.gameData.turn < goldenAgeEnds;
		public bool GAHasEnded => EngineStorage.gameData.turn == goldenAgeEnds;

		// Starts this player's golden age, if they haven't already had one. Returns whether it started.
		public bool TryStartGoldenAge() {
			// Do not trigger GA if GA already occurred, player is barbarians, or golden age duration is 0
			if (HasHadGA || isBarbarians || rules.GoldenAgeDuration == 0) {
				return false;
			}
			goldenAgeEnds = EngineStorage.gameData.turn + rules.GoldenAgeDuration;
			Replay.Record(EngineStorage.gameData, ReplayKind.GoldenAge, this, null, null);
			new MsgGoldenAgeStarted(id).send();
			return true;
		}

		/// <summary>
		/// Sets the current gold amount of the player. If the add parameter is true, the gold gets appended.<br/>
		/// </summary>
		/// <param name="amount">The number of gold to be added</param>
		/// <param name="add">If true, the gold gets appended, otherwise it overwrites the current value</param>
		[LuaMethod]
		public void SetGold(int amount, bool add = false) {
			if (add)
				this.gold += amount;
			else
				this.gold = amount;
		}

		// The number of "beakers" (gold) spent on the currently researched
		// tech.
		public int beakers = 0;

		// The number of turns the player has been researching the current tech.
		public int turnsResearched = 0;

		// If the government is anarchy (or a govt with the transition bool set
		// to true), the turn number at which switching governments is allowed.
		public int inAnarchyUntilTurn = 0;

		// The current government of the player.
		private Government currentGovernment;
		public Government government {
			get => currentGovernment;
			set {
				currentGovernment = value;
				// Return excess research to taxes on a revolution or save import.
				if (scienceRate > maxScienceRate) {
					taxRate += scienceRate - maxScienceRate;
					scienceRate = maxScienceRate;
				}
			}
		}

		// How many times this player broke its word (see Reputation).
		public int dealsBroken = 0;
		public List<ID> brokenDealPartners = new();

		// The barbarian tribes that have attacked this player before.
		public HashSet<int> barbarianFoes = new();

		// Passage abuse is remembered separately from temporary credit marks.
		public bool abusedRightOfPassage;

		// The cities this civ has lost to others, which ends it under
		// elimination (see Regicide).
		public int citiesLost = 0;

		// The victory points scored so far (see VictoryPoints).
		public int victoryPoints = 0;
		public int lastWordBrokenTurn = 0;

		// The rules of this game.
		public Rules rules;

		public List<City> citiesWithCorruptionWonders = new();

		// The number of free techs this player has remaining. Free techs can
		// be awarded after researching a tech (like Philosophy) or after
		// completing a wonder (like Theory of Evolution).
		public int freeTechsRemaining = 0;

		// Whether this civ has ever launched a nuclear weapon, which every
		// civ holds against it for good (see Attitude).
		public bool usedNuclearWeapons = false;

		// Once chosen, the war economy lasts until a war ends, even if
		// mobilization was ordered in anticipation of a future conflict.
		public bool mobilized { get; internal set; }
		public bool CanMobilizeEconomy() => !mobilized && !defeated && !isBarbarians && cities.Count > 0
			&& government is { transitionType: false } && KnowsAdvance(t => t.EnablesMobilization);

		public bool MobilizeEconomy() {
			if (!CanMobilizeEconomy()) return false;
			mobilized = true;
			return true;
		}

		// One entry per delivered component. Scenarios can require repeats.
		public List<string> spaceshipParts = new();

		public Alliance alliance;

		public int EraIndex() {
			return GetEraIndex(eraCivilopediaName);
		}

		public static int EraIndex(string era) {
			if (era == "ERAS_Ancient_Times") {
				return 0;
			} else if (era == "ERAS_Middle_Ages") {
				return 1;
			} else if (era == "ERAS_Industrial_Age") {
				return 2;
			} else if (era == "ERAS_Modern_Era") {
				return 3;
			}
			return -1;
		}

		public static string EraIndexToEra(int index) {
			if (index <= 0) {
				return "ERAS_Ancient_Times";
			} else if (index == 1) {
				return "ERAS_Middle_Ages";
			} else if (index == 2) {
				return "ERAS_Industrial_Age";
			} else {
				return "ERAS_Modern_Era";
			}
		}

		public void AddUnit(MapUnit unit) {
			this.units.Add(unit);
		}

		public void SetCurrentlyResearchedTech(ID id) {
			currentlyResearchedTech = id;

			// Clear out previous progress.
			beakers = 0;
			turnsResearched = 0;
		}

		public void AddTechItemToResearchQueue(Tech tech) {
			ResearchQueue.Enqueue(tech);
		}

		// New cities are named in the player's language, as in Civ3.
		private IEnumerable<string> CityNameGenerator() {
			List<string> cityNames = civilization.cityNames.Select(name => Translation.Tr(name)).ToList();
			int loopCounter = 0;

			// Perpetual generator expression to yield all city names lazily
			while (true) {
				foreach (string city in cityNames) {
					if (loopCounter == 0) yield return city;
					else if (loopCounter == 1) yield return Translation.TrFormat("New {0}", city);
					else {
						if (loopCounter % 2 == 0) yield return $"{city} {(loopCounter / 2) + 1}";
						else yield return $"{Translation.TrFormat("New {0}", city)} {(loopCounter / 2) + 1}";
					}
				}
				loopCounter++;
			}
		}

		public string GetNextCityName() {
			// Convert to hashset for faster lookups
			HashSet<string> cityNameHashSet = cities.Select(city => city.name).ToHashSet();

			return CityNameGenerator().First(x => !cityNameHashSet.Contains(x));
		}

		public Player() {
			tileKnowledge = new TileKnowledge(this);
		}

		public bool HasExploredTile(Tile tile) {
			return this.tileKnowledge.knownTiles.Contains(tile);
		}

		public bool IsAtPeaceWith(Player other) {
			return AtPeace(this, other);
		}

		public void EnsureRelationshipExists(Player other) {
			if (this.isBarbarians || other.isBarbarians || this.id == other.id || this.defeated || other.defeated)
				return;

			// If the mutual relationship is not established it means that the 2 civs
			// were not aware of each other (aka they just met), and therefore cannot be at war.
			// Initialize the relationship and establish peace automatically between them.
			if (!this.playerRelationships.ContainsKey(other.id) || !other.playerRelationships.ContainsKey(this.id)) {
				this.playerRelationships.TryAdd(other.id, new PlayerRelationship());
				other.playerRelationships.TryAdd(this.id, new PlayerRelationship());
				RegisterMultiTurnDeal(this, other, DEFAULT_PEACE);

				log.Information($"Established first contact and relationship between players {this} and {other}");
			}
		}

		// honoringTreaty is for automatic intervention under a defensive pact.
		public void DeclareWarOn(Player other, int currentTurn, bool honoringTreaty = false, bool provoked = false) {
			if (EngineStorage.gameData?.AreInLockedPeace(this, other) == true) return;
			EnsureRelationshipExists(other);
			// A repeated order must not reset losses, refusal or war weariness.
			if (!TryGetRelationship(this, other, out var relation) || relation.AtWar())
				return;

			// Staging troops inside foreign borders costs future passage even
			// without a signed agreement. Only a broken deal costs trade credit.
			bool isSneakAttack = !honoringTreaty && IsASneakAttackOn(other);
			abusedRightOfPassage |= isSneakAttack;

			var breaches = Treaties.BreachesOnWar(this, other, currentTurn, isSneakAttack);
			if (Reputation.WarBreaksDeals(this, other, breaches.Count, currentTurn)) {
				Reputation.OnWordBroken(this, $"war on {other}", other);
			}

			DeclareWar(this, other, isSneakAttack, currentTurn, provoked: provoked);
			Attitude.OnWarDeclared(this, other, breaches, honoringTreaty, EngineStorage.gameData?.players ?? new List<Player>());

			// War ends the deals, resources included.
			EngineStorage.gameData?.InvalidateCachedTradeNetwork();

			// Whenever war is declared, re-evaluate priorities.
			turnsUntilPriorityReevaluation = 0;
			other.turnsUntilPriorityReevaluation = 0;
		}

		private bool IsASneakAttackOn(Player other) =>
			units.Any(unit => unit.location?.owningCity?.owner == other && unit.IsCombatUnit());

		public bool WillAcceptCommunicationFrom(Player other, int currentTurn) {
			if (EngineStorage.gameData.AreInLockedWar(this, other)
					|| !TryGetRelationship(this, other, out var ours)) return false;
			if (!ours.AtWar() || isHuman) return true;

			// A leader may receive an envoy before it would send one.
			int remaining = ours.refuseContactUntilTurn - currentTurn;
			if (remaining <= 0) return true;
			if (remaining > 4 || !TryGetRelationship(other, this, out var theirs)) return false;
			return ((long)ours.warDamage - theirs.warDamage) / Math.Max(1, cities.Count) >= remaining;
		}

		public bool SitsOutFirstTurn() {
			return this.isBarbarians || this.skipFirstTurn;
		}

		public static bool CanMoveFreely(Player player, Tile sourceTile, Tile targetTile) {
			if (!player.HasExploredTile(targetTile))
				return true;

			Player targetTileOwner = targetTile.OwningPlayer();
			Player sourceTileOwner = sourceTile.OwningPlayer();

			// We are free to move if:
			// - the tile we are on is unowned, or we own the tile
			// - and the tile we are moving to is unowned, or we own the tile
			if ((sourceTileOwner == null || sourceTileOwner == player)
				&& (targetTileOwner == player || targetTileOwner == null))
				return true;

			// All the other cases are either from or to "enemy" tiles
			// and without a RoP agreement the cost is never reduced.
			// check other && RoP
			if (sourceTileOwner != null && sourceTileOwner != player
				&& HaveActiveRightOfPassage(player, sourceTileOwner)) {
				return true;
			}
			if (targetTileOwner != null && targetTileOwner != player
				&& HaveActiveRightOfPassage(player, targetTileOwner)) {
				return true;
			}

			return false;
		}

		public bool KnowsAboutResource(Resource resource) {
			if (resource.Prerequisite == null) {
				return true;
			}
			return knownTechs.Contains(resource.Prerequisite);
		}

		public int RemainingCities() {
			int result = 0;
			foreach (City city in cities) {
				// Destroyed cities have a size of zero.
				if (city.residents.Count > 0) {
					++result;
				}
			}
			return result;
		}

		public override string ToString() {
			if (civilization != null)
				return $"{civilization.name} [{this.id}]";
			return "";
		}

		internal bool KnowsAdvance(Func<Tech, bool> effect) {
			if (EngineStorage.gameData?.techs is not { } advances) return false;
			foreach (Tech tech in advances) {
				if (effect(tech) && knownTechs.Contains(tech.id)) return true;
			}
			return false;
		}

		[LuaMethod]
		public List<Tech> GetKnownTechs() {
			return EngineStorage.gameData.techs.Where(x => this.knownTechs.Contains(x.id)).ToList();
		}

		public PlayerCommerceBreakdown AggregateFlows() {
			var result = new PlayerCommerceBreakdown
			{
				corrupted = 0,
				taxes = 0,
				taxmenTaxes = 0,
				beakers = 0,
				happiness = 0,
				fromOtherCivs = 0,
				toOtherCivs = 0,
				interest = 0,
				maintenance = 0,
				unitSupport = 0,
				wealthProduction = 0
			};

			// If player has no cities, apply no expenses or income.
			// This is how this behaves in regular Civ 3 as well (if you're not defeated, e.g. you still have a King unit or settler)
			if (cities.Count == 0) return result;

			// Assume player has no buildings that generate interest income until we check
			int interestBuildings = 0;

			foreach (City city in cities) {
				CommerceBreakdown cityCommerce = city.CurrentCommerceYield();
				result.corrupted += cityCommerce.corrupted;
				result.taxes += cityCommerce.taxes;
				result.beakers += cityCommerce.beakers;
				result.happiness += cityCommerce.happiness;
				result.maintenance += city.MaintenanceCosts();
				result.wealthProduction += cityCommerce.wealth;

				interestBuildings += city.constructed_buildings.Count(cb =>
					cb.building.HasWonderFlag(SaveBuilding.WonderFlag.TreasuryEarnsInterest) && cb.building.IsActiveFor(this));

				foreach (CityResident cr in city.residents) {
					// Split city income into "regular citizen" and "tax collector" buckets
					result.taxes -= cr.citizenType.Taxes;
					result.taxmenTaxes += cr.citizenType.Taxes;
				}
			}

			foreach (var pr in playerRelationships.Values) {
				foreach (var mtd in pr.multiTurnDeals) {
					if (mtd.dealSubType == DealSubType.GoldPerTurn) {
						if (mtd.dealDetails == DealDetails.Inbound) result.fromOtherCivs += mtd.goldPerTurn;
						else if (mtd.dealDetails == DealDetails.Outbound) result.toOtherCivs += mtd.goldPerTurn;
					}
				}
			}

			result.unitSupport = TotalUnitsAllowedUnitsAndSupportCost().Item3;

			if (interestBuildings > 0) result.interest = interestBuildings * Math.Min((int)(gold * rules.TreasuryInterestRate), rules.MaxInterest);

			return result;
		}

		public int MaintenanceCosts() {
			int result = 0;
			foreach (City c in cities) {
				result += c.MaintenanceCosts();
			}
			return result;
		}

		// TODO: Add interest and GPT deals
		public int CalculateGoldPerTurn() {
			return AggregateFlows().Netflows();
		}

		public bool WouldAcceptDealFrom(GameData gameData, Player other, TradeOffer theirOffer, TradeOffer ourOffer) {
			return Negotiation.Evaluate(gameData, this, other, theirOffer, ourOffer) == Negotiation.Response.Accept;
		}

		public void ExecuteDeal(GameData gameData, Player other, TradeOffer theirOffer, TradeOffer ourOffer, bool tribute = false) {
			if (!Trade.CanSettleGold(this, ourOffer, other, theirOffer)
					|| !Trade.ValidDraft(gameData, this, ourOffer, other, theirOffer))
				return;
			log.Information($"Executing trade between {this} and {other}");
			log.Information($"  {this} gives {ourOffer.ToString()}, worth {ourOffer.GoldEquivalentFor(gameData, other, this)} gold");
			log.Information($"  {other} gives {theirOffer.ToString()}, worth {theirOffer.GoldEquivalentFor(gameData, this, other)} gold)");
			if (theirOffer.partOfPeaceTreaty) {
				SignPeaceAfterWar(this, other, gameData);
			}

			int netGold = (theirOffer.gold ?? 0) - (ourOffer.gold ?? 0);
			gold += netGold;
			other.gold -= netGold;

			other.AcquireTechs(gameData, ourOffer.techs);
			this.AcquireTechs(gameData, theirOffer.techs);

			TradeOffer agreements = theirOffer.HasAgreements() ? theirOffer : ourOffer;
			bool supplyDeal = ourOffer.OnlyResourcesAndGold() && theirOffer.OnlyResourcesAndGold();
			// A military alliance can also be bought on installments. Link its
			// recurring terms independently of other trades on the same turn.
			bool alliance = agreements.allianceAgainst != null;
			bool recurring = alliance || ourOffer.resources.Count > 0 || theirOffer.resources.Count > 0;
			int supplyId = 0;
			if (recurring) {
				var deals = playerRelationships[other.id].multiTurnDeals;
				int last = deals.Max(d => d.supplyId);
				supplyId = last < int.MaxValue ? last + 1 : 1;
				if (last == int.MaxValue)
					while (deals.Any(d => d.supplyId == supplyId)) ++supplyId;
			}
			Trade.Give(gameData, this, other, ourOffer, supplyDeal && theirOffer.resources.Count > 0, supplyId, alliance);
			Trade.Give(gameData, other, this, theirOffer, supplyDeal && ourOffer.resources.Count > 0, supplyId, alliance);

			if (agreements.HasAgreements()) {
				Treaties.Sign(gameData, this, other, agreements, supplyId);
			}

			// A coerced payment is not a gift.
			if (!tribute) {
				Attitude.OnDeal(gameData, this, other, theirOffer, ourOffer);
			}
		}

		public int EstimateTurnsToResearch(GameData gameData, Tech tech) =>
			EstimateTurnsToResearch(gameData, tech, ResearchPerTurn());

		private int ResearchPerTurn() {
			int beakersPerTurn = 0;
			foreach (City city in cities) {
				beakersPerTurn += city.CurrentCommerceYield().beakers;
			}

			return beakersPerTurn;
		}

		internal int EstimateTurnsToResearch(GameData gameData, Tech tech, int beakersPerTurn) {
			if (beakersPerTurn == 0) {
				// No research is happening.
				return int.MaxValue;
			}

			int remainingCost = gameData.TechCostFor(tech, this);
			int turnsRemaining = (int)Math.Ceiling((double)remainingCost / beakersPerTurn);

			int elapsed = tech.id != currentlyResearchedTech ? 0 : turnsResearched;
			int maxTurnsRemaining = rules.MaximumResearchTime - elapsed;
			int minTurnsRemaining = rules.MinimumResearchTime - elapsed;

			int result = Math.Min(turnsRemaining, maxTurnsRemaining);
			result = Math.Max(result, minTurnsRemaining);

			return Math.Max(0, result);
		}

		// Editing a plan can reorder or drop future steps, never start a new
		// project or put a technology before one of its prerequisites.
		public bool CanReviseResearchQueue(IReadOnlyList<Tech> plan) {
			if (plan.Count == 0 || ResearchQueue.Count == 0 || plan[0] != ResearchQueue.Peek()
					|| plan[0].id != currentlyResearchedTech) return false;
			var remaining = ResearchQueue.ToHashSet();
			var available = new HashSet<ID>(knownTechs);
			foreach (var tech in plan) {
				if (!remaining.Remove(tech) || !tech.Prerequisites.All(t => available.Contains(t.id))
						|| !available.Add(tech.id)) return false;
			}
			return true;
		}

		public bool TryReviseResearchQueue(IReadOnlyList<Tech> original, IReadOnlyList<Tech> plan) {
			if (!ResearchQueue.SequenceEqual(original) || !CanReviseResearchQueue(plan)) return false;
			// SetCurrentlyResearchedTech would reset beakers and elapsed turns.
			ResearchQueue = new Queue<Tech>(plan);
			return true;
		}

		// Get a fresh research queue that overrides any current or previous queues.
		// This queue is being reversed in the end, to provide the actual queue
		// that the player would go through
		public void CalculateFreshTechQueueAndAssignNewCurrent(Tech tech) {
			var techQueue = GetResearchQueueFor(tech, new Queue<Tech>()).Reverse().ToList();
			if (techQueue.Any(t => t.IsHidden)) return;
			ResearchQueue = new Queue<Tech>(techQueue);

			if (ResearchQueue.Count > 0)
				SetCurrentlyResearchedTech(ResearchQueue.Peek().id);
		}

		// Append a new queue at the tail end of the current queue
		public void CalculateTechQueueAndAppendToCurrentQueue(Tech tech) {
			var techQueue = GetResearchQueueFor(tech, new Queue<Tech>()).Reverse().ToList();
			if (techQueue.Any(t => t.IsHidden)) return;
			foreach (Tech t in techQueue) {
				if (!ResearchQueue.Contains(t)) {
					AddTechItemToResearchQueue(t);
				}
			}

			// Queuing with nothing in progress starts the queue head, like a fresh pick.
			if (currentlyResearchedTech == null && ResearchQueue.Count > 0) {
				SetCurrentlyResearchedTech(ResearchQueue.Peek().id);
			}
		}

		/// <summary>
		/// This produces a queue, but in reverse order, going from the last tech to the first.
		/// We can't reverse when returning from this method, because of its recursive nature,
		/// so this must be done from the caller method.
		/// </summary>
		/// <param name="gameData"></param>
		/// <param name="tech"></param>
		/// <returns></returns>
		private Queue<Tech> GetResearchQueueFor(Tech tech, Queue<Tech> tempQueue) {

			if (tech == null) {
				return new Queue<Tech>();
			}

			List<Tech> requiredTechs = OrderTechs(tech.Prerequisites);

			// first, add the tech the user clicked
			if (!knownTechs.Contains(tech.id) && !tempQueue.Contains(tech)) {
				tempQueue.Enqueue(tech);
			}

			// second, get the direct required techs
			foreach (Tech t in requiredTechs) {
				if (!knownTechs.Contains(t.id)) {
					if (!tempQueue.Contains(t)) {
						tempQueue.Enqueue(t);
					}
				}
			}

			// last, recursively get the required techs of these required techs
			foreach (Tech t in requiredTechs) {
				if (!knownTechs.Contains(t.id)) {
					if (t.Prerequisites.Count > 0) {
						GetResearchQueueFor(t, tempQueue);
					}
				}
			}
			return tempQueue;
		}

		/// <summary>
		/// Takes all the techs in the game and keeps only what could be researched next at a particular point in the game.
		/// </summary>
		/// <param name="allTechs"></param>
		/// <returns></returns>
		public List<Tech> GetAvailableTechsToResearch(List<Tech> allTechs) {
			List<Tech> result = new();
			foreach (Tech tech in allTechs) {
				if (knownTechs.Contains(tech.id)) {
					continue;
				}
				if (tech.IsHidden || GetEraIndex(tech.EraCivilopediaName) > EraIndex()) {
					continue;
				}

				bool prereqsKnown = true;
				foreach (Tech prereq in tech.Prerequisites) {
					if (!knownTechs.Contains(prereq.id)) {
						prereqsKnown = false;
						break;
					}
				}
				if (prereqsKnown) {
					result.Add(tech);
				}
			}
			// Past the end of the tree there is always another future technology.
			if (result.Count == 0 && allTechs.Count > 0 && rules?.FutureTech is Tech future && allTechs.All(t => t.IsHidden || knownTechs.Contains(t.id))) {
				result.Add(future);
			}
			return OrderTechs(result.ToList());
		}

		// Placeholder ordering of techs
		private List<Tech> OrderTechs(List<Tech> techs) {
			if (techs == null || techs.Count == 0) {
				return new List<Tech>();
			}
			// TODO: We would want to eventually order them based on how the AI would do it
			// Details on how Civ3 does it: https://forums.civfanatics.com/threads/what-will-the-ai-research-next.45559/
			return techs.OrderBy(t => t.Cost).ToList();
		}

		public List<Government> GetAvailableGovernments(GameData gameData) {
			var known = gameData.governments.FindAll(g => !g.transitionType && HasTech(g.prerequisiteTech));
			// Don't offer a government that would immediately collapse again.
			// Scenarios without a stable alternative still need a working picker.
			var stable = known.FindAll(g => !WarWeariness.WouldRevolt(this, g));
			return stable.Count > 0 ? stable : known;
		}

		internal bool BeginRevolution(GameData game, bool duringSettlement = false, bool overthrown = false) {
			var anarchy = game.governments.Find(g => g.transitionType);
			if (anarchy == null || government == null || government.transitionType || cities.Count == 0)
				return false;
			// The people don't ask whether there is anything to change to.
			if (!duringSettlement && !overthrown && !GetAvailableGovernments(game).Any(g => g != government))
				return false;

			// Empire size is measured under the outgoing government. A collapse
			// during settlement already loses the current round of production.
			int duration = GetTurnsOfAnarchyForTransition(game);
			inAnarchyUntilTurn = game.turn + duration - (duringSettlement ? 1 : 0);
			government = anarchy;
			// TurnHandling refreshes the economy and settles moods immediately
			// after war weariness. Mid-turn changes need their own preview.
			if (!duringSettlement)
				RefreshGovernmentEffects(game);
			return true;
		}

		internal bool AdoptGovernment(GameData game, Government next) {
			if (government?.transitionType != true || game.turn < inAnarchyUntilTurn
					|| !GetAvailableGovernments(game).Contains(next))
				return false;

			government = next;
			if (next.forcedResettlement) {
				ForceResettlement();
			}
			// Keep the end date for the AI's revolution cooldown.
			RefreshGovernmentEffects(game);
			return true;
		}

		private void ForceResettlement() {
			int lost = 0;
			foreach (City city in cities.Where(c => c.residents.Count > 1)) {
				int loss = city.ResettlementLoss(rules);
				city.RemoveCitizens(loss);
				lost += loss;
			}
			if (isHuman && lost > 0) {
				new MsgShowTemporaryPopup(id, TrFormat("Forced resettlement has cost our cities {0} citizens.", lost), cities[0].location).send();
			}
		}

		private void RefreshGovernmentEffects(GameData game) {
			// A government-specific port or airport may have changed status.
			game.InvalidateCachedTradeNetwork();
			DoCorruptionCalculations(game);
			RecalculateCitizenMoods(game);
		}

		public bool HasTech(ID techId) {
			bool hasTech = techId == null || this.knownTechs.Contains(techId);
			return hasTech;
		}

		// See https://forums.civfanatics.com/threads/everything-about-corruption-c3c-edition.76619/
		//
		// This is the empire-wide information factored out of the rank corruption
		// calculations so it can be reused for anarchy calculations.
		public int GetAdjustedOptimalCityNumber(GameData gameData) => GetAdjustedOptimalCityNumber(gameData, government);

		internal int GetAdjustedOptimalCityNumber(GameData gameData, Government government, bool extraWonder = false) {
			int mapCities = gameData.map.optimalNumberOfCities;
			int wonders = cities.Sum(c => c.constructed_buildings.Count(cb => cb.building.IsActiveCorruptionWonder(this, government)));
			if (extraWonder) wonders++;

			// Each empire bonus is a whole number of cities based on the map OCN.
			// Only the completed sum is scaled by the leader's personal difficulty.
			int optimal = mapCities;
			optimal += 3 * mapCities * wonders / (government.corruptionType == Government.CorruptionType.Communal ? 1 : 8);
			if (IsCommercial()) optimal += mapCities / 4;
			optimal += government.corruptionType switch {
				Government.CorruptionType.Minimal or Government.CorruptionType.Nuisance => mapCities / 8,
				Government.CorruptionType.Problematic => mapCities / 16,
				Government.CorruptionType.Communal => 2 * mapCities,
				_ => 0
			};
			// This bonus depends on the selected game level, even when the AI
			// uses a different difficulty for its own corruption percentages.
			if (!isHuman) {
				optimal += gameData.DifficultyIndex switch {
					>= 5 => mapCities / 2,
					4 => mapCities / 4,
					3 => mapCities / 8,
					_ => 0
				};
			}
			return Math.Max(1, optimal * PersonalDifficulty(gameData).PercentageOfOptimalCities / 100);
		}

		// Notes:
		//  - see https://www.civforum.de/showthread.php?3153-Anarchie-Wieviel-Runden-welche-Strategie&p=67682&viewfull=1#post67682 (in German)
		//    This claims Soren Johnson said the time is
		//    1-5 years, random + 0-3 years, depending on the number of cities.
		//    I think the 1-5 is actually 2 to 6, since the min is 2.
		//
		//  - https://forums.civfanatics.com/threads/frequently-asked-questions-civ3-play-the-world-conquests.170282/
		//    For Religious civilizations, anarchy only lasts 1 turn in Vanilla
		//    and Play the World, and 2 turns in Conquests. For non-Religious
		//    civilizations, the formula is: 1 (2 for Conquests) + random number
		//    between 1-4 + number between 0-3 depending on size of your empire.
		public int GetTurnsOfAnarchyForTransition(GameData gameData, bool longest = false) {
			if (IsReligious()) {
				return 2;
			}

			// We add Next(3)+Next(3) to roughly approximate a normal
			// distribution. With the base of 2, this gets us a random value
			// between 2 and 6.
			int randomPortion = longest ? 6 : 2 + GameData.rng.Next(3) + GameData.rng.Next(3);

			// Now we use the OCN to determine the city factor, which is between
			// 0 and 3. This means that sprawling empires will have longer
			// anarchy, but this will scale with map size.
			float numCities = cities.Count;
			int cityPortion = (int)Math.Min(3f, 3f * numCities / GetAdjustedOptimalCityNumber(gameData));

			// The result is the sume of the random portion and the city portion,
			// with the AI cap applied if relevant for this difficulty.
			//
			// Note that this AI transition time is applied after the early
			// return for religious civs. There is a known strategy on higher
			// difficulty levels of using religious civs to help cut down on the
			// AI advantage due to this fact.
			int result = randomPortion + cityPortion;
			if (!isHuman && gameData.gameDifficulty.MaxAiGovernmentTransitionTime > 0) {
				result = Math.Min(result, gameData.gameDifficulty.MaxAiGovernmentTransitionTime);
			}
			return result;
		}

		// Transient settlement figures for economy diagnostics. By the end
		// of the turn, support costs, cities and slider settings may differ.
		internal (int Shortfall, int LuxuryRate, int Support, Government Government, int Beakers, bool Researching)? LastSettlement { get; private set; }

		public void DoPerTurnFinanceUpdates(GameData gameData) {
			if (isBarbarians) {
				return;
			}

			PlayerCommerceBreakdown budget = AggregateFlows();
			if (budget.toOtherCivs > 0 && gold + budget.Netflows() < 0) {
				Trade.CancelGoldPerTurnDealsOf(this, gameData);
				budget = AggregateFlows();
			}

			SettleBudget(gameData, budget);
		}

		// Resolve defaults before crediting anyone. Losing one payment can
		// make a second payer insolvent, so recompute after each round.
		internal static void SettleAllBudgets(GameData gameData) {
			var budgets = new Dictionary<Player, PlayerCommerceBreakdown>();
			bool cancelled;
			do {
				cancelled = false;
				foreach (Player player in gameData.players) {
					if (player.isBarbarians) continue;
					var budget = player.AggregateFlows();
					budgets[player] = budget;
					if (budget.toOtherCivs > 0 && player.gold + budget.Netflows() < 0) {
						// Recipients budgeted for this income. Let them adjust
						// before a missed installment cascades into another default.
						foreach (var recipient in Trade.CancelGoldPerTurnDealsOf(player, gameData))
							C7Engine.AI.DomesticAI.CoverUnexpectedLoss(recipient, gameData);
						cancelled = true;
					}
				}
			} while (cancelled);
			foreach (var (player, budget) in budgets)
				player.SettleBudget(gameData, budget);
		}

		private void SettleBudget(GameData gameData, PlayerCommerceBreakdown budget) {
			// Settle this turn at the rates the player chose. A loss affects
			// upkeep next turn, not the income already earned this turn.
			beakers += budget.beakers;
			int balance = gold + budget.Netflows();
			LastSettlement = cities.Count > 0 ? (Math.Max(0, -balance), luxuryRate, budget.unitSupport, government,
				budget.beakers, currentlyResearchedTech != null) : null;
			gold = Math.Max(0, balance);
			if (balance < 0 && gameData.DifficultyIndex >= 2) {
				ApplyDeficitPenalty(gameData, budget);
			}
		}

		// Chieftain and Warlord forgive deficits. From Regent we take at most one
		// loss per turn, preferring a unit if we're paying for unit support.
		// The exact selection order in Civ3 is uncertain.
		private void ApplyDeficitPenalty(GameData gameData, PlayerCommerceBreakdown budget) {
			if (budget.unitSupport > 0) {
				// Don't sink cargo with a transport or end a regicide game.
				var candidates = units.Where(u => u.RequiresSupport() && !u.unitType.isKing
					&& !u.IsLoaded() && !u.location.unitsOnTile.Any(cargo => cargo.IsLoadedIn(u))).ToList();
				if (candidates.Count > 0) {
					MapUnit unit = candidates[GameData.rng.Next(candidates.Count)];
					log.Information("{Player} cannot pay for {Unit}, disbanding it", this, unit);
					if (isHuman) {
						new MsgShowTemporaryPopup(id, TrFormat("Our treasury is empty. We had to disband {0}.", Tr(unit.name)), unit.location).send();
					}
					gameData.RemoveUnit(unit);
					return;
				}
			}

			if (budget.maintenance <= 0) {
				return;
			}
			var improvements = (from city in cities
								from cb in city.constructed_buildings
								let b = cb.building
								where !b.isCenterOfEmpire && !b.IsGreatWonder() && !b.isSmallWonder
									&& b.spaceshipPart == null && city.MaintenanceOf(b) > 0
								select (city, cb)).ToList();
			if (improvements.Count > 0) {
				var (city, cb) = improvements[GameData.rng.Next(improvements.Count)];
				city.RemoveBuilding(cb);
				log.Information("{Player} lost {Building} in {City} to a deficit", this, cb.building.name, city);
				if (isHuman) {
					new MsgShowTemporaryPopup(id, TrFormat("Our treasury is empty. We lost {0} in {1}.", Tr(cb.building.name), city.name), city.location).send();
				}
			}
		}

		public void HandleCityUpdates(GameData gameData) {
			foreach (City c in cities) {
				// Ensure borders expand before we assign the new citizen, so that
				// the new citizen can go on one of our new tiles.
				if (c.UpdateCultureAndCheckForExpansion()) {
					gameData.UpdateTileOwners();

					new MsgShowTemporaryPopup(c.owner.id, Translation.Tr("Our cultural influence is expanding!"), c.location).send();

					// Update the trade network if borders expanded, as a new
					// resource may be part of the network.
					EngineStorage.gameData.InvalidateCachedTradeNetwork();
				}

				c.HandleCityGrowth(gameData);
				c.HandleCityProduction(gameData);
				WonderEffects.ProduceUnits(gameData, c, c.GetAccessibleResources(gameData));
			}
		}

		public void DoPerTurnScienceUpdates(GameData gameData, int? settledBeakers = null) {
			if (currentlyResearchedTech == null) {
				return;
			}

			// A deficit penalty may have changed the city's output after settlement.
			int rate = settledBeakers ?? ResearchPerTurn();
			if (rate <= 0)
				return;
			turnsResearched++;

			// Check to see if the player has finished researching their
			// tech, and if they have, add it to the list of known techs
			Tech tech = gameData.GetTech(currentlyResearchedTech);
			if (EstimateTurnsToResearch(gameData, tech, rate) > 0) {
				return;
			}

			CompleteResearchAndBeginNew(gameData, tech);
		}

		/// <summary>
		/// Grants techs acquired via a trade, dropping only research they make obsolete.
		/// </summary>
		public void AcquireTechs(GameData gameData, IEnumerable<Tech> techs) {
			foreach (Tech tech in techs) {
				if (tech == null || knownTechs.Contains(tech.id)) {
					continue;
				}
				GrantTech(gameData, tech);
			}

			DropResearchThatIsNowKnown();

			if (isHuman) {
				return;
			}
			PlayerAI.MaybePickTechToResearch(this, gameData.techs);
		}

		private void DropResearchThatIsNowKnown() {
			if (currentlyResearchedTech != null && knownTechs.Contains(currentlyResearchedTech)) {
				SetCurrentlyResearchedTech(null);
			}
			RemoveTechsFromResearchQueue(t => knownTechs.Contains(t.id));

			if (currentlyResearchedTech == null && ResearchQueue.Count > 0) {
				SetCurrentlyResearchedTech(ResearchQueue.Peek().id);
			}
		}

		private void CompleteResearchAndBeginNew(GameData gameData, Tech tech) {
			CompleteResearchingTech(gameData, tech);
			if (isHuman) {
				return;
			}
			PlayerAI.MaybePickTechToResearch(this, gameData.techs);
		}

		/// <summary>
		/// Grants a tech for free. Returns false if there was no advance to spend.
		/// </summary>
		public bool ClaimFreeTech(GameData gameData, Tech tech) {
			if (freeTechsRemaining <= 0 || tech == null || tech.IsHidden) {
				return false;
			}
			if (knownTechs.Contains(tech.id) || !tech.IsFutureTech && GetEraIndex(tech.EraCivilopediaName) > EraIndex()) {
				return false;
			}

			--freeTechsRemaining;
			GrantTech(gameData, tech);
			DropResearchThatIsNowKnown();
			log.Information($"Awarded {tech.Name} to player {this}");
			return true;
		}

		private void CompleteResearchingTech(GameData gameData, Tech tech) {
			// Being the first civilization to research a technology can bring
			// a scientific leader.
			bool firstToResearch = !gameData.players.Any(p => p.HasResearched(tech, futureTechs));
			GrantTech(gameData, tech);
			if (firstToResearch) {
				MapUnit.RollForScientificLeader(this);
			}

			SetCurrentlyResearchedTech(null);

			RemoveTechsFromResearchQueue(t => t.id == tech.id);
		}

		private void RemoveTechsFromResearchQueue(Func<Tech, bool> shouldRemove) {
			int queued = ResearchQueue.Count;
			for (int i = 0; i < queued; ++i) {
				Tech tech = ResearchQueue.Dequeue();
				if (!shouldRemove(tech)) {
					ResearchQueue.Enqueue(tech);
				}
			}
		}

		// Whether this player already has the technology another player is
		// after. Future technologies are numbered: theirs is the one after the
		// `futureTechs` they have.
		internal bool HasResearched(Tech tech, int futureTechs) =>
			tech.IsFutureTech ? this.futureTechs > futureTechs : knownTechs.Contains(tech.id);

		private void GrantTech(GameData gameData, Tech tech) {
			if (tech.IsFutureTech) {
				futureTechs++;
				log.Information($"{this} learned future technology {futureTechs}");
				return;
			}

			// If this tech awards the first civ to research it a free tech and
			// no other civs know about the tech, this player gets the bonus.
			if (tech.BonusTechToFirstCivThatResearches) {
				bool awardBonus = true;
				foreach (Player p in gameData.players) {
					if (p.knownTechs.Contains(tech.id)) {
						awardBonus = false;
					}
				}
				if (awardBonus) {
					++freeTechsRemaining;
				}
			}

			knownTechs.Add(tech.id);
			WorldNews.OnTechLearned(this, tech);
			if (tech.RevealsWorldMap) tileKnowledge.RevealWorld(gameData.map.tiles);
			VictoryPoints.OnAdvance(gameData, this, tech);
			// trigger callback for techs that enable improvements to redraw map
			TechImprovementCallback(this, tech);

			// Research and trade can change the distance penalty immediately.
			// An obsolete second palace also changes the optimum in every city.
			var obsolete = gameData.Buildings.Where(b => b.renderedObsoleteBy?.id == tech.id);
			if (tech.EnablesTradeOverSea || tech.EnablesTradeOverOcean || obsolete.Any(b => b.AffectsTradeRoutes()))
				gameData.InvalidateCachedTradeNetwork();
			if (citiesWithCorruptionWonders.Count > 0 && obsolete.Any(b => b.reducesCorruption || b.AffectsEmpireCorruption()))
				DoCorruptionCalculations(gameData);

			if (CanAdvanceToNextEra(gameData)) {
				string nextEra = GetNextEraNameByIndex(EraIndex());
				bool entered = nextEra != eraCivilopediaName;
				eraCivilopediaName = nextEra;
				if (entered) {
					BarbarianInteractions.CheckForUprising(gameData, this);
					LearnStartingTechsOfThisEra(gameData);
					if (IsScientific()) LearnScientificAdvance(gameData, GetEraIndex(nextEra));
				}
			}
		}

		private void LearnStartingTechsOfThisEra(GameData gameData) {
			foreach (Tech tech in gameData.techs.Where(t => laterStartingTechs.Contains(t.id) && GetEraIndex(t.EraCivilopediaName) <= EraIndex()).ToList()) {
				laterStartingTechs.Remove(tech.id);
				if (!knownTechs.Contains(tech.id)) GrantTech(gameData, tech);
			}
			DropResearchThatIsNowKnown();
		}

		// Nobody chooses it, not even a human player (0x55e140).
		private void LearnScientificAdvance(GameData gameData, int era) {
			if (StartingTechs.ScientificAdvance(gameData.techs, era, knownTechs, GameData.rng) is not Tech advance) return;
			log.Information($"{this} gains {advance.Name} on entering a new era");
			if (isHuman && cities.FirstOrDefault() is City city) {
				new MsgShowTemporaryPopup(id, Translation.TrFormat("Our wise men have mastered a new technology: {0}.",
					Translation.Tr(advance.Name)), city.location).send();
			}
			GrantTech(gameData, advance);
			DropResearchThatIsNowKnown();
		}

		private static void TechImprovementCallback(Player player, Tech tech) {
			var terraforms = EngineStorage.gameData.Terraforms;
			if (terraforms.Any(t => t.Improvement is { layer: TerrainImprovement.Layer.Roads } && t.RequiredTech == tech.id)) {
				foreach (var city in player.cities) {
					var cityLoc = city.location;
					TryAddRoad(cityLoc, cityLoc.HasRoad(), cityLoc.HasRailroad());
					TryAddRailroad(cityLoc, cityLoc.HasRailroad());
				}
			}
		}

		private bool CanAdvanceToNextEra(GameData gameData) {
			return StartingTechs.IsEraComplete(gameData.techs, EraIndex(), t => GetEraIndex(t.EraCivilopediaName),
				t => t.RequiredForEraAdvancement, t => t.Prerequisites, t => knownTechs.Contains(t.id));
		}

		public (int, int, int) TotalUnitsAllowedUnitsAndSupportCostRaw() => TotalUnitsAllowedUnitsAndSupportCostRaw(government);

		// Compare governments without changing the player's actual government.
		internal (int, int, int) TotalUnitsAllowedUnitsAndSupportCostRaw(Government government, int additionalUnits = 0, City lostCity = null) {
			int freeUnits = government.freeUnits;

			Difficulty difficulty = EngineStorage.gameData.gameDifficulty;
			if (!isHuman) {
				freeUnits += difficulty.AdditionalFreeUnitSupport;
			}

			foreach (City city in cities) {
				if (city == lostCity) continue;
				if (!isHuman) {
					freeUnits += difficulty.UnitSupportBonusForEachSettlement;
				}

				// Adoption resettles citizens before the first army payment.
				// For the current government this has already happened.
				int population = city.residents.Count;
				if (government != this.government && government.forcedResettlement && population > 1)
					population -= city.ResettlementLoss(rules);
				if (population <= rules.MaximumLevel1CitySize) {
					freeUnits += government.freeUnitsPerTown;
				} else if (population <= rules.MaximumLevel2CitySize) {
					freeUnits += government.freeUnitsPerCity;
				} else {
					freeUnits += government.freeUnitsPerMetropolis;
				}
			}

			freeUnits += units.Count(u => !u.RequiresSupport());

			int totalUnits = units.Count + additionalUnits;
			if (government.allUnitsFree) {
				freeUnits = totalUnits;
			}

			int allowedUnits = freeUnits;
			int unitSupportCost = Math.Max(0, (totalUnits - allowedUnits) * government.unitCost);
			return (totalUnits, allowedUnits, unitSupportCost);
		}

		[MoonSharpHidden]
		public (int, int, int) TotalUnitsAllowedUnitsAndSupportCost() {
			(int totalUnits, int allowedUnits, int unitSupportCost) result = TotalUnitsAllowedUnitsAndSupportCostRaw();

			foreach (City city in cities) {
				// unitSupport lua infow
				if (city.itemBeingProduced is Inflow inflowUnitSupport && inflowUnitSupport.TryGetInflowYieldFunc(InflowYield.unitsupport, out var unitSupportYieldFunc)) {
					int unitSupportLess = unitSupportYieldFunc.Invoke(new ScriptContext(this, city));
					result.unitSupportCost -= unitSupportLess;
				}
			}

			result.unitSupportCost = Math.Max(0, result.unitSupportCost);

			return (result.totalUnits, result.allowedUnits, result.unitSupportCost);
		}

		// See https://forums.civfanatics.com/threads/military-advisor-relative-strength-assessment-definition.62980/post-1211499 and
		// https://forums.civfanatics.com/threads/study-of-inner-workings-of-military-advisor.83599/
		internal const int MilitaryStrengthBase = 4;
		public float CalculateMilitaryStrength() {
			float result = MilitaryStrengthBase; // The +4 base is hypothesized to avoid div by 0 bugs.
			foreach (MapUnit unit in units) {
				UnitPrototype up = unit.unitType;
				result += unit.maxHitPoints * (up.attack * 3 + up.defense * 2) + up.bombard;
			}
			return result;
		}

		public enum MilitaryStrength {
			WeakTo,
			EquivalentTo,
			StrongTo,
		};

		// See https://forums.civfanatics.com/threads/study-of-inner-workings-of-military-advisor.83599/
		public MilitaryStrength CompareMilitaryStrengthTo(Player other) {
			float us = CalculateMilitaryStrength();
			float them = other.CalculateMilitaryStrength();

			if (us < 0.8 * them) {
				return MilitaryStrength.WeakTo;
			} else if (us > 1.2 * them) {
				return MilitaryStrength.StrongTo;
			} else {
				return MilitaryStrength.EquivalentTo;
			}
		}

		internal IEnumerable<City> CorruptionCenters(Government government) {
			bool foundCapital = false;
			foreach (City c in cities) {
				if (c.IsCapital()) {
					foundCapital = true;
					yield return c;
				} else if (c.constructed_buildings.Any(cb => cb.building.IsActiveCorruptionWonder(this, government))) {
					yield return c;
				}
			}
			// Scenarios can start without a palace.
			if (!foundCapital && cities.Count > 0)
				yield return cities[0];
		}

		public void DoCorruptionCalculations(GameData gameData) {
			if (cities.Count == 0) {
				return;
			}

			// Precalculate the cities of interest for distance corruption.
			citiesWithCorruptionWonders.Clear();
			citiesWithCorruptionWonders.AddRange(CorruptionCenters(government));

			// Conquests breaks distance ties by date of founding, then database
			// order. Acquired cities are appended to the owner's list, so its
			// order can differ from both. Undated scenario towns predate play.
			City capital = cities.Find(x => x.IsCapital());
			if (capital == null) {
				capital = cities[0];
			}
			int empireOptimalCities = GetAdjustedOptimalCityNumber(gameData);
			List<City> citiesInRankOrdering = cities.OrderBy(x => x.location.RankDistanceTo(capital.location))
				.ThenBy(x => x.foundedTurn ?? int.MinValue)
				.ThenBy(x => x.id.GetN)
				.ToList();
			for (int i = 0; i < citiesInRankOrdering.Count; ++i) {
				citiesInRankOrdering[i].rankIndex = i;

				// For each city, calculate its corruption level so this
				// calculation doesn't have to be done on the fly.
				citiesInRankOrdering[i].CalculateCorruption(gameData, empireOptimalCities);
			}
		}

		// Call once at turn advance, decrement penalty turns of unhappiness for drafting / whipping
		public void DecrementCityUnhappinessPenalties(GameData gameData) {
			foreach (City c in cities) {
				c.turnsOfUnhappinessDueToPopRushing -= (c.turnsOfUnhappinessDueToPopRushing > 0) ? 1 : 0;
				c.turnsOfUnhappinessDueToDrafting -= (c.turnsOfUnhappinessDueToDrafting > 0) ? 1 : 0;
				c.unitsDraftedThisTurn = 0;
			}
		}

		// The net number of unhappy faces that become content in the given city,
		// from buildings with empire-wide effects in this player's other cities.
		//
		// The empire-wide effect of a building applies to every other city, so
		// it doesn't stack with the building's own effect in the city that has
		// it. Obsolete buildings have no effect, and buildings with continental
		// mood effects only affect cities on the same continent.
		//
		// We use constructed_buildings rather than City.GetBuildings so that
		// buildings granted by wonders aren't counted once per city.
		public int GetNetContentFacesFromOtherCities(City city) {
			int netContentFaces = 0;
			foreach (City c in cities) {
				if (c == city) {
					continue;
				}
				foreach (CityBuilding cb in c.constructed_buildings) {
					if (!c.IsBuildingActive(cb.building)) {
						continue;
					}
					if (cb.building.continentalMoodEffects && !c.IsOnSameContinentAs(city)) {
						continue;
					}
					netContentFaces += cb.building.contentFacesInAllCities - cb.building.unhappyFacesInAllCities;
				}
			}
			return netContentFaces;
		}

		public void RecalculateCitizenMoods(GameData gameData, bool goIntoDisorderIfUnhappy = false) {
			foreach (City c in cities) {
				City.Mood cityMood = c.RecalculateCitizenMoods(gameData);
				// Loading a game or refreshing faces must not resolve a riot.
				if (goIntoDisorderIfUnhappy) {
					c.isInCivilDisorder = cityMood == City.Mood.Unhappy;
					c.turnsInCivilDisorder = c.isInCivilDisorder ? c.turnsInCivilDisorder + 1 : 0;
					bool wasCelebrating = c.celebratingWeLoveTheKingDay;
					c.celebratingWeLoveTheKingDay = c.QualifiesForWeLoveTheKingDay();
					if (isHuman && wasCelebrating != c.celebratingWeLoveTheKingDay) {
						// Civ3's WELOVEKING and WELOVEKINGOVER.
						string message = c.celebratingWeLoveTheKingDay
							? TrFormat("The people of {0} love you! We Love the King Day has begun!", c.name)
							: TrFormat("We Love the King Day in {0} is over.", c.name);
						new MsgShowTemporaryPopup(id, message, c.location).send();
					}
				}
			}
		}

		// Returns a list of specialists that this player can use.
		public List<CitizenType> GetKnownSpecialists(GameData gameData) {
			return gameData.citizenTypes.FindAll(x => {
				return !x.IsDefaultCitizen && this.HasTech(x.PrerequisiteTech);
			});
		}

		// Returns the list of all wonders owned by this player, excluding those
		// that have become obsolete.
		public List<Tuple<City, CityBuilding>> GetActiveWonders() => GetActiveWonders(government);

		internal List<Tuple<City, CityBuilding>> GetActiveWonders(Government government) {
			List<Tuple<City, CityBuilding>> result = new();
			foreach (City c in cities) {
				foreach (CityBuilding cb in c.constructed_buildings) {
					if (cb.building.greatWonderProperties == null || !c.IsBuildingActive(cb.building, government)) {
						continue;
					}
					result.Add(new Tuple<City, CityBuilding>(c, cb));
				}
			}
			return result;
		}

		public void MaybeSpawnBonusUnits(GameData gD) {
			// Bonus units only spawn on the first turn, if we have a city and
			// are a non-barbarian AI player.
			if (gD.turn != 1 || cities.Count != 1 || isHuman || isBarbarians) {
				return;
			}

			SpawnBonusUnits(gD, cities[0]);
		}

		// The difficulty level's extra units for a computer player, in the
		// given city.
		public static void SpawnBonusUnits(GameData gD, City city) {
			void AddExtras(string name, int count) {
				if (count <= 0 || string.IsNullOrEmpty(name)) return;
				var unit = gD.unitPrototypes.Find(x => x.name == name);
				if (unit == null) return;
				for (int i = 0; i < count; ++i)
					city.AddUnit(unit, gD);
			}
			AddExtras(gD.rules.StartUnitType1, gD.gameDifficulty.ExtraStartUnit1);
			AddExtras(gD.rules.StartUnitType2, gD.gameDifficulty.ExtraStartUnit2);
			SpawnBest(gD, city, u => u.defense, gD.gameDifficulty.NumberOfAIDefensiveStartingUnits);
			SpawnBest(gD, city, u => u.attack, gD.gameDifficulty.NumberOfAIOffensiveStartingUnits);
		}

		// Adds to the city some of the units it can build that score best.
		public static void SpawnBest(GameData gD, City city, Func<UnitPrototype, int> score, int count) {
			for (int i = 0; i < count; ++i) {
				var unit = city.ListProductionOptions(gD).OfType<UnitPrototype>()
					.Where(u => u.IsLandUnit() && !u.isKing && !u.isFlag && !u.isArmy
						&& !u.isWorker && !u.isSettler && score(u) > 0)
					.MaxBy(score);
				if (unit == null) break;
				city.AddUnit(unit, gD);
			}
		}

		public void UpdateResourcesInBorders(IEnumerable<Tile> ownedTiles) {
			resourcesInBorders = ownedTiles
								.Where(t => t.Resource != Resource.NONE)
								.GroupBy(t => t.Resource)
								.ToDictionary(g => g.Key, g => g.ToList());
		}

		public bool HasRequiredTechnology(IProducible producible) {
			return producible.requiredTech == null ||
				   knownTechs.Contains(producible.requiredTech.id);
		}

		// Whether any of this player's cities has already constructed the given
		// building.
		public bool OwnsBuilding(Building building) {
			return cities.Any(c => c.constructed_buildings.Any(cb => cb.building == building));
		}

		// The number of this player's cities that have the given building.
		public int CountBuilding(Building building) {
			return cities.Count(c => c.GetBuildings().Exists(cb => cb.building == building));
		}

		// Whether any of this player's cities has constructed a building that
		// matches the predicate and isn't obsolete.
		public bool OwnsBuilding(Func<Building, bool> predicate) => OwnsBuilding(predicate, government);

		internal bool OwnsBuilding(Func<Building, bool> predicate, Government government) {
			return cities.Any(c => c.constructed_buildings.Any(cb => c.IsBuildingActive(cb.building, government) && predicate(cb.building)));
		}

		// The extra movement points of this player's ships from its wonders:
		// +1 for each one with "+1 Ship Movement" (the Great Lighthouse,
		// Magellan's Voyage) and +2 for each one with "+2 Ship Movement". The
		// editor help says the two attributes add up; that two "+1" wonders
		// also add up is our reading.
		public int ShipMovementBonus() {
			int bonus = 0;
			foreach (City city in cities) {
				foreach (CityBuilding cb in city.constructed_buildings) {
					if (!city.IsBuildingActive(cb.building)) {
						continue;
					}
					if (cb.building.HasWonderFlag(SaveBuilding.WonderFlag.IncreasedShipMovement)) {
						bonus += 1;
					}
					if (cb.building.HasWonderFlag(SaveBuilding.WonderFlag.PlusTwoShipMovement)) {
						bonus += 2;
					}
				}
			}
			return bonus;
		}

		// Whether this player has a wonder with "Safe Sea Travel" (the Great
		// Lighthouse): its ships that would sink on a sea square don't.
		public bool HasSafeSeaTravel() {
			return OwnsBuilding(b => b.HasWonderFlag(SaveBuilding.WonderFlag.SafeSeaTravel));
		}

		// Whether any of this player's cities is currently producing the given
		// item, optionally ignoring one city.
		public bool IsProducing(IProducible item, City excludedCity = null) {
			return cities.Any(c => c != excludedCity && c.itemBeingProduced != null && c.itemBeingProduced.name == item.name);
		}

		public bool CanBridgeRoads() {
			return KnowsAdvance(t => t.EnablesBridges);
		}

		public int ShieldCost(IProducible producible) {
			if (producible == null) {
				return int.MaxValue;
			}
			// At higher difficulties, AI players get a cost discount.
			Difficulty difficulty = EngineStorage.gameData.gameDifficulty;
			float costFactor = isHuman ? 1.0f : difficulty.AiCostFactor / (float)(difficulty.HumanCostFactor);

			int cost = producible.ShieldCost(this, costFactor);
			return rules?.ProductionCost(cost) ?? cost;
		}

		public bool HasUnitsOnTile(Tile location) {
			return location.unitsOnTile.Count > 0 && location.unitsOnTile.Any(u => u.owner == this);
		}

		public void UpdateHistory(GameData gameData) => UpdateHistory(gameData, new Demographics.PowerTable(gameData));

		internal void UpdateHistory(GameData gameData, Demographics.PowerTable powers) {
			if (!gameData.history.ContainsKey(id.ToString()))
				return;

			if (gameData.gameOver) // Game is already over
				return;

			int n = gameData.history[id.ToString()].Count;
			HistTurnRecord lastTurn = gameData.history[id.ToString()].LastOrDefault();

			// TODO: Make formulas moddable
			int power = powers.For(this);

			// Older saves and imported games have only the displayed average.
			// Keep the full sum going forward so rounding never compounds.
			long total = lastTurn?.CumulativeScore ?? (long)(lastTurn?.Score ?? 0) * n;
			total += ScoreVictory.ComputeTurnScore(this, gameData);

			// Culture is "the sum of the cultural value of all your cities"
			int totalCulture = cities.Sum(c => c.GetCulture());

			gameData.history[id.ToString()].Add(new HistTurnRecord {
				Date = gameData.timeOptions.GetRawNumber(gameData.turn),
				Power = power,
				Score = (int)(total / (n + 1)),
				CumulativeScore = total,
				Culture = totalCulture,
				VP = victoryPoints
			});
		}

		public bool HasCivTrait(Civilization.Trait trait) => civilization?.traits?.Contains(trait) ?? false;

		public bool IsMilitaristic() => HasCivTrait(Civilization.Trait.Militaristic);
		public bool IsCommercial() => HasCivTrait(Civilization.Trait.Commercial);
		public bool IsExpansionist() => HasCivTrait(Civilization.Trait.Expansionist);
		public bool IsScientific() => HasCivTrait(Civilization.Trait.Scientific);
		public bool IsReligious() => HasCivTrait(Civilization.Trait.Religious);
		public bool IsIndustrious() => HasCivTrait(Civilization.Trait.Industrious);
		public bool IsAgricultural() => HasCivTrait(Civilization.Trait.Agricultural);
		public bool IsSeafaring() => HasCivTrait(Civilization.Trait.Seafaring);
	}

}
