using System;
using System.Collections.Generic;
using System.Linq;
using Serilog;
using C7Engine;
using MoonSharp.Interpreter;

namespace C7GameData {
	public class CityBuilding {
		public Building building;
		public Player builtByPlayer;
		public int year;
		public int totalCulture; // This represents the total culture produced by the building.
								 // In Civ3, this value is displayed in the cultural advisor tab

		internal int AgeInYears() {
			int unitsPerYear = EngineStorage.gameData?.timeOptions?.UnitsPerYear ?? 1;
			return Math.Max(0, City.CurrentYear() - year) / unitsPerYear;
		}
	}

	public struct CommerceBreakdown {
		public int corrupted;
		public int taxes;
		public int beakers;
		public int happiness;
		public int wealth;
	}

	public struct CorruptableValue {
		public CorruptableValue(int value, float corruption) : this(value, Loss(value, corruption)) { }

		internal CorruptableValue(int value, int lost) {
			// There is always at least one shield/commerce if we started with
			// at least one.
			useful = value - lost;
			if (value > 0) {
				useful = Math.Max(1, useful);
			}

			// Whatever is left over is corrupt.
			corrupt = value - useful;
		}

		internal static int Loss(int value, float rate) =>
			(int)MathF.Round(value * rate, MidpointRounding.AwayFromZero);

		// Policemen recover whole units before difficulty scales the remainder.
		// The local cap applies last and drops the fraction (90% of 13 is 11).
		internal static CorruptableValue After(int value, int lost, int percent, int police, int capTenths) =>
			new(value, (int)Math.Min(Math.Max(0L, (long)lost - police) * percent / 100, (long)value * capTenths / 10));

		public int useful;
		public int corrupt;
	}

	public partial class City {
		private static ILogger log = Log.ForContext<City>();

		public ID id { get; set; }
		public Tile location { get; internal set; }
		public string name;
		public int? foundedTurn;
		public Dictionary<Player, int> perPlayerCulture = new();

		//Temporary production code because production is fun.
		public IProducible itemBeingProduced;
		public int shieldsStored { get; private set; } = 0;

		public int foodStored = 0;

		public bool capital = false;
		public Player owner { get; set; }
		public List<CityResident> residents = new List<CityResident>();

		// The list of buildings built in this city. You probably want to use
		// GetBuildings, which can also include buildings granted by wonders.
		public List<CityBuilding> constructed_buildings;

		// Turns counted toward the next unit of a building that produces them.
		// The city keeps the count when the building is lost, and a new one
		// goes on from it. Conquests only resets it with a unit (CITY+0x37c).
		public Dictionary<Building, int> unitProductionTurns = new();

		// The order of this city within all the cities of a player for the
		// purposes of rank corruption calculations.
		//
		// This is updated each turn to avoid each city needing to do an O(n)
		// scan of the list, which would cause an O(n^2) overall calcuation.
		public int rankIndex = -1;

		// Keep the full rates so that police can reduce losses before the city cap.
		private CorruptionRates cachedLosses = new(default, default, 10, 100);
		private int? tradeRevision;
		private int cachedEmpireOptimalCities;
		private bool cachedCelebration;

		// A road, harbor or airport can change the distance penalty mid-turn.
		// Rank and the empire-wide optimum are independent of trade routes.
		private CorruptionRates CurrentLosses {
			get {
				if (tradeRevision is int revision && EngineStorage.gameData is GameData game
						&& (revision != game.TradeNetworkRevision || cachedCelebration != celebratingWeLoveTheKingDay)
						&& owner.citiesWithCorruptionWonders.Count > 0)
					CalculateCorruption(game, cachedEmpireOptimalCities);
				return cachedLosses;
			}
		}
		public float corruption {
			get => CurrentLosses.CappedCommerce;
			set => cachedLosses = cachedLosses with { Commerce = new CorruptionFactor(value) };
		}
		public float waste {
			get => CurrentLosses.CappedWaste;
			set => cachedLosses = cachedLosses with { Waste = new CorruptionFactor(value) };
		}

		// Whether the city is celebrating "We Love the King Day".
		public bool celebratingWeLoveTheKingDay = false;

		// The number of turns of unhappiness this city will experience due to
		// pop rushing. Larger values result in larger numbers of citizens being
		// unhappy as well, in addition to the time penalty.
		public int turnsOfUnhappinessDueToPopRushing = 0;
		// Like pop rushing, each drafted citizen adds its turns of unhappiness.
		public int turnsOfUnhappinessDueToDrafting = 0;
		public int unitsDraftedThisTurn = 0;

		// The last turn a building was sold: one a turn (see BuildingSales).
		public int? lastSaleTurn;

		public int? lastConquestTurn;

		// For how many more turns the city won't defect (see CultureFlip).
		public int turnsSafeFromFlips;

		// Workers can start on the capture turn, before the first harvest.
		internal bool RecentlyConquered(GameData game) =>
			lastConquestTurn is int taken && game.turn - taken is >= 0 and <= 10;

		// The last turns a unit was airlifted out of and into the city: one
		// each way a turn (manual p.208). -1 for never.
		public int lastAirliftOutTurn = -1;
		public int lastAirliftInTurn = -1;

		// Citizens a failed propaganda left confused: an unhappy face each,
		// one fewer every turn (see Espionage).
		public int confusedCitizens = 0;

		public bool isInCivilDisorder = false;

		// How many turns in a row the city has started in civil disorder.
		public int turnsInCivilDisorder = 0;
		public bool hasFreshwaterAccess => location.BordersRiver() || location.NeighborsFreshWater();
		// The part of its owner's gold that goes with the city when it is taken,
		// razed or defects (Civ3Conquests.exe 0x563eee): an equal share for each
		// city, of which a town brings half and a city three quarters. The last
		// city brings all.
		public int goldOnDestruction {
			get {
				int gold = Math.Max(0, owner.gold);
				if (owner.cities.Count <= 1) return gold;
				int share = gold / owner.cities.Count;
				return residents.Count > owner.rules.MaximumLevel2CitySize ? share
					: residents.Count > owner.rules.MaximumLevel1CitySize ? share * 3 / 4 : share / 2;
			}
		}

		public static City NONE = new City(Tile.NONE, null, "Dummy City", ID.None("city"));

		public static bool IsValidCity(City city) {
			return city != null && city != City.NONE;
		}

		public City(Tile location, Player owner, string name, ID id) {
			this.id = id;
			this.location = location;
			this.owner = owner;
			this.name = name;
			if (owner != null) {
				this.perPlayerCulture.Add(owner, 0);
			}
			constructed_buildings = new();
		}

		internal City() {
			constructed_buildings = new();
		}

		public void SetItemBeingProduced(IProducible producible) {
			this.itemBeingProduced = producible;
			if (producible is Inflow)
				pendingProduction.Clear();
			else if (producible is Building)
				pendingProduction.Remove(producible);
		}

		public bool IsCapital() {
			return capital;
		}

		// Whether the two cities are on the same continent, i.e., a land unit
		// could get from one to the other without a boat.
		public bool IsOnSameContinentAs(City other) {
			return location.continent == other.location.continent;
		}

		// Whether a unit disbanded in this city adds shields to its production:
		// not to a great wonder, and not to an ongoing inflow (like wealth).
		[LuaMethod]
		public bool TakesDisbandShields() {
			// Civ3Conquests.exe 0x4b50e0, 0x569b60: any unit, but only ordinary buildings.
			return itemBeingProduced is not Inflow && !(itemBeingProduced is Building b
				&& (b.IsGreatWonder() || b.isSmallWonder || b.isCenterOfEmpire || b.spaceshipPart != null));
		}

		/// <summary>
		/// Sets the current shield amount in the production box. If the add parameter is true, the shields get appended.<br/>
		/// </summary>
		/// <param name="shields">The number of shields to be added</param>
		/// <param name="add">If true, the shields get appended, otherwise they overwrite the current value</param>
		[LuaMethod]
		public void SetStoredShields(int shields, bool add = false) {
			// TODO: account for overflow if needed
			if (add)
				this.shieldsStored += shields;
			else
				this.shieldsStored = shields;
		}

		public List<CityBuilding> GetBuildings() => GetBuildings(owner.government);

		private List<CityBuilding> GetBuildings(Government government, Building additional = null,
				(City source, Building wonder)? preview = null) {
			HashSet<Building> buildingsSeen = new();
			List<CityBuilding> result = new();
			foreach (CityBuilding cb in constructed_buildings) {
				if (additional?.replacesOtherBuildings == true && cb.building.replacesOtherBuildings) continue;
				result.Add(cb);
				buildingsSeen.Add(cb.building);
			}
			if (additional != null && buildingsSeen.Add(additional))
				result.Add(new CityBuilding { building = additional, builtByPlayer = owner });

			if (additional?.greatWonderProperties != null && IsBuildingActive(additional, government))
				preview = (this, additional);
			foreach (var grant in WonderGrants(government, preview)) {
				if (buildingsSeen.Add(grant.building))
					result.Add(new CityBuilding { building = grant.building, builtByPlayer = owner, year = grant.year });
			}
			return result;
		}

		// A constructed improvement keeps its own history, but the wonder
		// covers its upkeep just as it does for a virtual copy.
		private IEnumerable<(Building building, int year)> WonderGrants(Government government,
				(City source, Building wonder)? preview = null) {
			// GetActiveWonders builds a temporary list. Share its normal scope
			// and deduplication rules without installing the candidate in a city.
			var wonders = owner.GetActiveWonders(government);
			if (preview is { } candidate && candidate.wonder.greatWonderProperties != null)
				wonders.Add(Tuple.Create(candidate.source, new CityBuilding { building = candidate.wonder, builtByPlayer = owner }));
			foreach ((City source, CityBuilding wonder) in wonders) {
				var properties = wonder.building.greatWonderProperties;
				if (properties.buildingGainedInEveryCity is Building global)
					yield return (global, wonder.year);
				if (properties.buildingGainedInEveryCityOnContinent is Building local && source.IsOnSameContinentAs(this))
					yield return (local, wonder.year);
			}
		}

		// Per-building culture and commerce for the City screen indicators.
		// Commerce is negative when the building costs gold (maintenance).
		public IEnumerable<(Building building, int commerce, int culture)> GetPerBuildingYields() {
			foreach (CityBuilding cb in GetBuildings()) {
				// Free buildings from wonders do not appear in the maintenance bill.
				int upkeep = constructed_buildings.Contains(cb) ? MaintenanceOf(cb.building) : 0;
				yield return (cb.building, -upkeep, CultureFrom(cb));
			}
		}

		public IEnumerable<IProducible> ListProductionOptions(GameData gameData) {
			HashSet<Resource> accessibleResources = GetAccessibleResources(gameData);

			IEnumerable<IProducible> producibles = gameData.unitPrototypes.Cast<IProducible>()
													.Concat(gameData.Buildings.Cast<IProducible>()
														.Concat(gameData.Inflows.Cast<IProducible>()));

			return producibles.Where(p => p.CanProduce(this, accessibleResources));
		}

		internal HashSet<Resource> GetAccessibleResources(GameData gameData) {
			return gameData.GetTradeNetwork().GetResourcesAvailableToCity(owner, this).Keys.ToHashSet();
		}

		// 1 for a town, 2 for a city, 3 for a metropolis, by the rules' size limits.
		public int SizeLevel() {
			Rules rules = owner.rules;
			if (residents.Count <= rules.MaximumLevel1CitySize) {
				return 1;
			} else if (residents.Count <= rules.MaximumLevel2CitySize) {
				return 2;
			} else {
				return 3;
			}
		}

		public int FoodNeededToGrow() {
			Rules rules = owner.rules;
			if (residents.Count <= rules.MaximumLevel1CitySize) {
				return rules.ProductionCost(rules.FoodNeededToGrowForLevel1Cities);
			} else if (residents.Count <= rules.MaximumLevel2CitySize) {
				return rules.ProductionCost(rules.FoodNeededToGrowForLevel2Cities);
			} else {
				return rules.ProductionCost(rules.FoodNeededToGrowForLevel3Cities);
			}
		}

		public int TurnsUntilGrowth() {
			int surplus = FoodSurplus();
			if (surplus < 0)
				return int.MinValue;
			if (!CanGrowTo(residents.Count + 1, owner.rules))
				return int.MaxValue;
			int remaining = FoodNeededToGrow() - foodStored;
			// A full food box can be waiting for an aqueduct or a hospital.
			// After construction the next growth check is still one turn away.
			if (remaining <= 0)
				return 1;
			return surplus == 0 ? int.MaxValue : (remaining + surplus - 1) / surplus;
		}

		public int TurnsToProduce(IProducible item) => TurnsToProduce(item, useStoredShields: true);

		public int TurnsToProduce(IProducible item, bool useStoredShields) {
			int additionalProductionNeeded = owner.ShieldCost(item) - (useStoredShields ? shieldsStored : 0);
			int usefulShields = ProductionYieldFor(item).useful;
			if (usefulShields == 0) {
				return int.MaxValue;
			}

			int turnsRoundedDown = additionalProductionNeeded / usefulShields;
			if (additionalProductionNeeded % usefulShields != 0) {
				return Math.Max(turnsRoundedDown + 1, 1);
			}
			return Math.Max(turnsRoundedDown, 1);
		}

		public int TurnsUntilProductionFinished() {
			return TurnsToProduce(itemBeingProduced);
		}

		private int ShieldCostForHurrying() {
			// If there are no shields in the box, hurrying costs double.
			if (shieldsStored == 0) {
				return owner.ShieldCost(itemBeingProduced) * 2;
			}
			return owner.ShieldCost(itemBeingProduced) - shieldsStored;
		}

		// Returns the feasibility of hurrying production
		public class HurryProductionDetails {
			internal IProducible project;
			public string? errorMessage;
			public string? costMessage;
			public Government.HurryProductionType hurryProductionType = Government.HurryProductionType.CannotHurry;

			public int popCost = -1;
			public int goldCost = -1;
		}
		public HurryProductionDetails GetHurryProductionDetails() {
			Rules rules = EngineStorage.gameData.rules;

			if (isInCivilDisorder) {
				return new HurryProductionDetails() { errorMessage = Translation.Tr("The city is in disorder and cannot hurry production.") };
			}

			// The Civ3 manual: "you cannot rush completion of a job if there
			// are any resistors in a city".
			if (ResisterCount() > 0) {
				return new HurryProductionDetails() { errorMessage = Translation.Tr("The city has resisters and cannot hurry production.") };
			}

			if (this.itemBeingProduced is Building building) {
				// TODO: expose rules and make configurable
				if (building.greatWonderProperties != null || building.isSmallWonder)
					return new HurryProductionDetails() { errorMessage = Translation.TrFormat("We cannot hurry {0}", Translation.Tr(building.name)) };
			}

			if (itemBeingProduced == null || itemBeingProduced is Inflow || ShieldCostForHurrying() <= 0)
				return new HurryProductionDetails { errorMessage = Translation.Tr("There is nothing left to hurry.") };

			int shieldCost = ShieldCostForHurrying();
			switch (owner.government.hurryingType) {
				case Government.HurryProductionType.ForcedLabor when rules.CitizenValueInShields <= 0:
				case Government.HurryProductionType.PaidLabor when rules.ShieldValueInGold <= 0:
				case Government.HurryProductionType.CannotHurry:
					return new HurryProductionDetails() { errorMessage = Translation.Tr("We cannot hurry production with this government.") };

				case Government.HurryProductionType.ForcedLabor:
					int popCost = (int)Math.Ceiling((float)shieldCost / rules.CitizenValueInShields);
					if (popCost > residents.Count / 2f) {
						return new HurryProductionDetails() { errorMessage = Translation.TrFormat("Rushing this project would cost the lives of too many citizens ({0}).", popCost) };
					}
					return new HurryProductionDetails() {
						project = itemBeingProduced,
						costMessage = Translation.TrPlural("Are you sure? Hurrying {1} will take the lives of {0} citizen.", "Are you sure? Hurrying {1} will take the lives of {0} citizens.", popCost, Translation.Tr(this.itemBeingProduced.name)),
						popCost = popCost,
						hurryProductionType = Government.HurryProductionType.ForcedLabor,
					};

				case Government.HurryProductionType.PaidLabor:
					int goldCost = shieldCost * rules.ShieldValueInGold;
					if (goldCost > owner.gold) {
						return new HurryProductionDetails() { errorMessage = Translation.TrFormat("Ummm.. sir. We would need at least {0} gold to do that..", goldCost) };
					}
					return new HurryProductionDetails() {
						project = itemBeingProduced,
						costMessage = Translation.TrFormat("Hurrying {0} will cost {1} gold... Are you sure?", Translation.Tr(this.itemBeingProduced.name), goldCost),
						goldCost = goldCost,
						hurryProductionType = Government.HurryProductionType.PaidLabor,
					};
			}
			throw new Exception($"Unknown hurrying type: {owner.government.hurryingType}");
		}

		public void HurryProduction() => TryHurryProduction(null);

		internal bool TryHurryProduction(HurryProductionDetails confirmed) {
			var details = GetHurryProductionDetails();
			if (details.errorMessage != null) return false;
			// A queued confirmation only authorizes the project and price shown to the player.
			if (confirmed != null && (confirmed.project != itemBeingProduced
					|| confirmed.hurryProductionType != details.hurryProductionType
					|| confirmed.popCost != details.popCost || confirmed.goldCost != details.goldCost))
				return false;

			if (details.popCost > 0) {
				RemoveCitizens(details.popCost);
				turnsOfUnhappinessDueToPopRushing += EngineStorage.gameData.rules.TurnPenaltyForEachHurrySacrifice * details.popCost;
			} else if (details.goldCost > 0) {
				owner.gold -= details.goldCost;
			} else {
				return false;
			}
			shieldsStored = owner.ShieldCost(itemBeingProduced);
			return true;
		}

		public void HandleCityProduction(GameData gameData) {
			IProducible producedItem = ComputeTurnProduction();
			if (producedItem == null) {
				return;
			}

			log.Debug($"Produced {producedItem} in {this}");
			if (producedItem is UnitPrototype prototype) {
				AddUnit(prototype, gameData);
				new MsgShowTemporaryPopup(this.owner.id, Translation.TrFormat("{0} built {1}.", this.name, Translation.Tr(prototype.name)), this.location).send();
			} else if (producedItem is Building part && part.spaceshipPart != null) {
				SpaceRace.OnPartBuilt(gameData, this, part);
			} else if (producedItem is Building building) {
				BuildingSales.SellReplacedBy(gameData, this, building);
				AddBuilding(building);
				// Only actual production warrants a celebration, never loading,
				// capture, or a free building granted by another wonder.
				if (owner.isHuman && (building.IsGreatWonder() || building.isSmallWonder))
					new MsgWonderCompleted(this, building).send();
				if (building.isCenterOfEmpire) {
					// Completing a Palace relocates the capital. The old city's
					// accumulated culture stays there, as do any small wonders.
					foreach (City other in owner.cities.Where(c => c != this)) {
						other.capital = false;
						foreach (CityBuilding old in other.constructed_buildings.Where(cb => cb.building.isCenterOfEmpire).ToList())
							other.RemoveBuilding(old);
					}
					capital = true;
					gameData.InvalidateCachedTradeNetwork();
					owner.DoCorruptionCalculations(gameData);
				}

				// If we completed a great wonder, mark it as completed so no
				// other civ can build it. Respect queued replacements first.
				// AI cities reconsider their priorities with the stored shields.
				//
				// TODO: This should interrupt the player's turn to let them
				// make the choice. And does the game allow wonder shuffling in
				// this situation?
				if (building.greatWonderProperties != null) {
					gameData.GreatWondersBuilt.Add(building.name);
					Replay.Record(gameData, ReplayKind.WonderBuilt, owner, location, building.name);
					VictoryPoints.OnWonderBuilt(gameData, owner, building);
					WonderEffects.OnWonderBuilt(gameData, this, building);
					WorldNews.OnWonderBuilt(gameData, this, building);

					// Check if we meet the Wonder trait criteria to trigger a golden age
					// Don't use the GetActiveWonders method because it excludes obsolete wonders
					HashSet<Civilization.Trait> wonderTraits = owner.cities
						.SelectMany(city => city.constructed_buildings)
						.Where(cb => cb.building.greatWonderProperties != null)
						.SelectMany(cb => cb.building.ToSaveBuilding().traits)
						.ToHashSet();

					if (owner.civilization.traits.Count > 0 && owner.civilization.traits.IsSubsetOf(wonderTraits)) {
						owner.TryStartGoldenAge();
					}

					foreach (Player p in gameData.players) {
						if (p == this.owner) {
							continue;
						}

						foreach (City c in p.cities) {
							if (c.itemBeingProduced is Building project && project.IsGreatWonder() && project.name == building.name) {
								var replacement = c.NextOrder(gameData);
								if (replacement == null && !p.isHuman && !p.isBarbarians)
									replacement = ChooseProducible.Choose(c, p);
								c.SetItemBeingProduced(replacement ?? c.GetMostExpensiveItemToProduce());
							}
						}
					}

					// With the wonder victory, the last great wonder ends the
					// game at once.
					if (gameData.victories.Any(v => v is WonderVictory) && WonderVictory.AllBuilt(gameData)) {
						TurnHandling.CheckVictory(gameData);
					}
				}
			} else if (producedItem is Inflow) {
				// Only the AI periodically reconsiders an open-ended project.
				if (!owner.isHuman && !owner.isBarbarians && gameData.turn % 5 == 0)
					SetItemBeingProduced(ChooseProducible.Choose(this, owner));
				return;
			}

			SetItemBeingProduced(NextOrder(gameData) ?? RepeatOrder(gameData, producedItem) ?? ChooseProducible.Choose(this, owner));
		}

		// Civ3's preference "continue building the same units".
		private IProducible RepeatOrder(GameData gameData, IProducible built) =>
			owner.isHuman && built is UnitPrototype && Governor == GovernorFocus.Manual
				&& C7Settings.GetBoolOrDefault("Preferences", "RepeatUnits", false)
				&& ListProductionOptions(gameData).Contains(built) ? built : null;

		private IProducible GetMostExpensiveItemToProduce() {
			IProducible best = null;
			foreach (IProducible ip in ListProductionOptions(EngineStorage.gameData)) {
				if (best == null || owner.ShieldCost(ip) > owner.ShieldCost(best)) {
					best = ip;
				}
			}
			return best;
		}

		public void HandleCityGrowth(GameData gameData) {
			int foodNeededToGrow = FoodNeededToGrow();
			int foodGrowth = FoodSurplus();
			bool hasGranary = HasGranary();

			foodStored += foodGrowth;
			foodStored = Math.Min(foodStored, foodNeededToGrow);

			// Handle the city starving.
			if (foodStored < 0) {
				// A city never starves below size 1, otherwise we'd be left with
				// an empty city that still exists on the map.
				// Resisters are the first to starve.
				if (residents.Count > 1) {
					gameData.cityEconomyTrace?.Invoke(this, GameData.CityEvent.Starvation);
					int resister = residents.FindLastIndex(r => r.isResisting);
					RemoveCitizenAt(resister >= 0 ? resister : residents.Count - 1);
					gameData.scenarioTrace?.Invoke(owner, "starvation");
				}
				foodStored = 0;
				return;
			}

			// No growth necessary.
			if (foodStored < foodNeededToGrow) {
				return;
			}

			if (CanGrowPopulationByOne(gameData)) {
				AddDefaultCitizen(gameData);
				// Longevity: two citizens rather than one, size limits allowing.
				for (int i = 1; i < WonderEffects.CitizensPerGrowth(owner) && CanGrowPopulationByOne(gameData); i++) {
					AddDefaultCitizen(gameData);
				}

				if (hasGranary) {
					foodStored /= 2;
				} else {
					foodStored = 0;
				}
			}
		}

		private bool CanGrowPopulationByOne(GameData gD) => CanGrowPopulationBy(1, gD);

		// Whether the city may grow by `count` citizens, as its water and its
		// aqueduct or hospital allow.
		public bool CanGrowPopulationBy(int count, GameData gD) => CanGrowTo(residents.Count + count, gD.rules);

		internal bool CanGrowTo(int size, Rules rules) {
			if (size <= rules.MaximumLevel1CitySize)
				return true;
			if (size > rules.MaximumLevel2CitySize)
				return ActiveBuildings().Any(b => b.allowsCitySize3);
			return hasFreshwaterAccess || ActiveBuildings().Any(b => b.allowsCitySize2 || b.allowsCitySize3);
		}

		// Includes free buildings granted by wonders. Keep the full inventory
		// for display, culture, prerequisites and capture.
		internal IEnumerable<Building> ActiveBuildings(Government government = null, Building additional = null,
				(City source, Building wonder)? preview = null) =>
			GetBuildings(government, additional, preview).Select(cb => cb.building).Where(b => IsBuildingActive(b, government));

		internal bool IsBuildingActive(Building building, Government government = null) =>
			(!building.onlyUsefulInTowns || SizeLevel() == 1)
			&& building.IsActiveFor(owner, government);

		// A wonder's free improvements are virtual. Only actual, destructible
		// buildings in this city can be removed by a strike.
		internal IEnumerable<CityBuilding> BombardableBuildings() =>
			constructed_buildings.Where(cb => !cb.building.isCenterOfEmpire
				&& !cb.building.isSmallWonder && cb.building.greatWonderProperties == null);

		public bool HasGranary() => ActiveBuildings().Any(b => b.doublesCityGrowthRate);

		public bool HasWalls() => ActiveBuildings().Any(b => b.providesWalls);

		// A building's bonus against ships (navalDefenseBonus, the Coastal
		// Fortress's 50%) isn't here: the rules and the Civilopedia promise it,
		// but Conquests never reads it in combat (0x4a0f60, 0x56ce20).
		public IEnumerable<StrengthBonus> GetDefenseBonuses() {
			GameData gD = EngineStorage.gameData;

			// While anyone in the city resists, its garrison gets nothing for the
			// city's size or buildings (Conquests 0x56ce20, resisters counted by
			// 0x4bb330).
			if (ResisterCount() > 0) yield break;

			// Cities give defense bonuses based on their size.
			yield return SizeLevel() switch {
				1 => gD.cityLevel1DefenseBonus,
				2 => gD.cityLevel2DefenseBonus,
				_ => gD.cityLevel3DefenseBonus,
			};

			// Conquests (0x4c1140) counts only the strongest building, not the sum.
			// The wonder flag doubles fortifications, i.e. buildings with a
			// bombard defense of their own, in all of the owner's towns.
			StrengthBonus? strongest = null;
			foreach (Building building in ActiveBuildings()) {
				if (building.combatDefenseBonus is StrengthBonus bonus) {
					if (building.bombardDefense > 0 && WonderEffects.DoublesFortifications(owner)) bonus.amount *= 2;
					if (strongest == null || bonus.amount > strongest.Value.amount) strongest = bonus;
				}
			}
			if (strongest is StrengthBonus defenseBonus)
				yield return defenseBonus;
		}

		/**
		 * Computes turn production.  If the production queue finishes,
		 * returns the item that is built.  Otherwise, returns null.
		 */
		public IProducible ComputeTurnProduction() {
			shieldsStored += CurrentProductionYield().useful;
			// An army the civilization can't support waits, keeping its shields,
			// until the civilization has enough cities for it.
			bool unsupportedArmy = itemBeingProduced is UnitPrototype { isArmy: true } && !MapUnit.CanSupportAnotherArmy(owner);
			if (unsupportedArmy && shieldsStored >= owner.ShieldCost(itemBeingProduced) && owner.isHuman) {
				new MsgShowTemporaryPopup(owner.id, Translation.Tr("We do not have enough cities to support another army."), location).send();
			}
			if (!unsupportedArmy && shieldsStored >= owner.ShieldCost(itemBeingProduced) && residents.Count > itemBeingProduced.populationCost) {
				shieldsStored = 0;
				RemoveCitizens(itemBeingProduced.populationCost);
				return itemBeingProduced;
			}

			shieldsStored = Math.Min(shieldsStored, owner.ShieldCost(itemBeingProduced));
			return null;
		}

		public int CurrentFoodYield() {
			int yield = location.FoodYield(this).yield;
			foreach (CityResident r in residents) {
				if (r.tileWorked != Tile.NONE)
					yield += r.tileWorked.FoodYield(this).yield;
			}
			return yield;
		}

		// The multiplier on this city's shields from buildings such as the
		// factory and power plants.
		//
		// Bonuses add up, except for buildings that replace each other (the
		// power plants): a city only ever has one of those, so only the best
		// one counts. A building that needs another building to be built, like
		// a power plant needing a factory, only gives its bonus while that
		// building is still in the city.
		public double ProductionMultiplier() => ProductionMultiplier(null);

		private double ProductionMultiplier(Building additional, (City source, Building wonder)? preview = null) {
			HashSet<Building> buildingsInCity = ActiveBuildings(additional: additional, preview: preview).ToHashSet();
			List<Building> bonusBuildings = buildingsInCity
				.Where(b => b.productionBonus > 0)
				.Where(b => b.requiredBuilding == null || buildingsInCity.Contains(b.requiredBuilding))
				.ToList();

			double stackingBonus = bonusBuildings.Where(b => !b.replacesOtherBuildings).Sum(b => b.productionBonus);
			double bestReplacingBonus = bonusBuildings
				.Where(b => b.replacesOtherBuildings)
				.Select(b => b.productionBonus)
				.DefaultIfEmpty(0)
				.Max();
			return 1 + stackingBonus + bestReplacingBonus;
		}

		public CorruptableValue CurrentProductionYield() => ProductionYieldFor(itemBeingProduced);

		// Exclude construction specialists and bonuses tied to the current order.
		internal int SustainedProduction() => ProductionYieldFor(null).useful;

		private CorruptableValue ProductionYieldFor(IProducible item, Building additional = null, CorruptionRates? projected = null,
				(City source, Building wonder)? preview = null) {
			int yield = location.ProductionYield(this, item).yield;
			foreach (CityResident r in residents) {
				if (r.tileWorked != Tile.NONE)
					yield += r.tileWorked.ProductionYield(this, item).yield;
			}
			var losses = projected ?? CurrentLosses;
			CorruptableValue result = ApplyCorruption(yield, losses.Waste, losses);

			// Using our value of waste, figure out how much useful
			// production we have to work with. Special case the catastrophic
			// corruption of anarchy, where no useful production is available.
			// We do this here rather than setting corruption to 100% because
			// CorruptableValue would give us one useful shield.
			//
			// The same is true for civil disorder.
			if (LosesAllOutput(owner.government) || isInCivilDisorder) {
				result.useful = 0;
				result.corrupt = yield;
			} else {
				// Like the commerce bonuses, production bonuses apply to the
				// shields left after waste.
				result.useful = (int)Math.Floor(result.useful * ProductionMultiplier(additional, preview));
				// Civil engineers add their shields to buildings and wonders,
				// never to units (editor help on the Construction Bonus).
				if (item is Building) {
					result.useful += residents.Sum(r => r.citizenType?.Construction ?? 0);
				}
			}

			return result;
		}

		// "For each point set here, this citizen makes 1 corrupted commerce
		// and 1 corrupted shield become uncorrupted" (editor help on the
		// Corruption Bonus): the policemen. Those who resist do no work.
		public int PoliceReduction() {
			return residents.Sum(r => r.isResisting ? 0 : r.citizenType?.Corruption ?? 0);
		}

		// Catastrophic corruption takes everything, even in the capital, and
		// police recover none of it. An empire without a capital loses nothing
		// under any government (Conquests, 0x4b1220).
		private bool LosesAllOutput(Government government) =>
			government.corruptionType == Government.CorruptionType.Catastrophic && owner.cities.Any(c => c.IsCapital());

		private CorruptableValue ApplyCorruption(int value, CorruptionFactor rate, CorruptionRates losses) =>
			CorruptableValue.After(value, rate.Loss(value), losses.Percent, PoliceReduction(), losses.CapTenths);

		// The game's current year, by its calendar.
		public static int CurrentYear() {
			GameData gameData = EngineStorage.gameData;
			return gameData?.timeOptions?.GetRawNumber(gameData.turn) ?? 1;
		}

		public CommerceBreakdown CurrentCommerceYieldRaw() => CommerceYieldFor(null);

		// Project local corruption and multiplier effects with the same rounding, waste and
		// specialist rules as the city screen. Never change the actual inventory.
		internal (int taxes, int science, int shields) ExtraOutput(Building building) {
			if (!IsBuildingActive(building))
				return (0, 0, 0);
			int taxes = 0, science = 0, shields = 0;
			CorruptionRates? projected = null;
			bool newCenter = building.IsActiveCorruptionWonder(owner);
			if ((building.reducesCorruption || building.AffectsEmpireCorruption()) && !ActiveBuildings().Contains(building)) {
				var game = EngineStorage.gameData;
				var centers = owner.CorruptionCenters(owner.government).ToList();
				if (newCenter) centers.Add(this);
				int optimal = owner.GetAdjustedOptimalCityNumber(game, owner.government, newCenter);
				projected = LocalCorruption(game, optimal, additional: building, centers: centers);
			}
			if (projected != null || building.commerceBonus > 0 || building.researchBonus > 0 || building.replacesOtherBuildings) {
				var before = CurrentCommerceYieldRaw();
				var after = CommerceYieldFor(building, projected);
				taxes = after.taxes - before.taxes;
				science = after.beakers - before.beakers;
			}
			if (projected != null || building.productionBonus > 0 || building.replacesOtherBuildings || building.GrantsProduction())
				shields = ProductionYieldFor(null, building, projected).useful - ProductionYieldFor(null).useful;
			return (taxes, science, shields);
		}

		// ExtraOutput covers the host. Elsewhere, apply the new loss rate
		// and granted factories or power plants together, keeping current
		// projects, sliders and ranks. Capitals can still gain production.
		internal (int taxes, int science, int shields) ExtraOutputElsewhere(Building building, int stopAt = int.MaxValue) {
			bool industry = building.GrantsProduction();
			bool corruption = building.AffectsEmpireCorruption();
			if ((!industry && !corruption) || !IsBuildingActive(building)
					|| owner.cities.Any(c => c.constructed_buildings.Any(cb => cb.building == building)))
				return default;

			var game = EngineStorage.gameData;
			var centers = owner.CorruptionCenters(owner.government).ToList();
			bool newCenter = building.IsActiveCorruptionWonder(owner);
			if (newCenter) centers.Add(this);
			int optimal = owner.GetAdjustedOptimalCityNumber(game, owner.government, extraWonder: newCenter);
			int taxes = 0, science = 0, shields = 0;
			foreach (var city in owner.cities) {
				if (city == this) continue;
				var projected = corruption
					? city.LocalCorruption(game, optimal, centers: centers, preview: (this, building))
					: city.CurrentLosses;
				if (projected != city.CurrentLosses) {
					var before = city.CurrentCommerceYieldRaw();
					var after = city.CommerceYieldFor(null, projected);
					taxes += after.taxes - before.taxes;
					science += after.beakers - before.beakers;
				} else if (!industry) continue;
				shields += city.ProductionYieldFor(city.itemBeingProduced, projected: projected, preview: (this, building)).useful
					- city.CurrentProductionYield().useful;
				if (taxes + science + shields >= stopAt) break;
			}
			return (taxes, science, shields);
		}

		internal int TileCommerce(Government government) {
			int uncorruptedCommerce = location.CommerceYield(this, government).yield;
			foreach (CityResident r in residents) {
				if (r.tileWorked != Tile.NONE)
					uncorruptedCommerce += r.tileWorked.CommerceYield(this, government).yield;
			}
			// Tourists come to see the city's old wonders.
			return uncorruptedCommerce + WonderEffects.TouristCommerce(this);
		}

		internal int UsefulTileCommerce() {
			var losses = CurrentLosses;
			return ApplyCorruption(TileCommerce(owner.government), losses.Commerce, losses).useful;
		}

		private CommerceBreakdown CommerceYieldFor(Building additional, CorruptionRates? projected = null) {
			return CommerceAtRates(owner.government, additional, projected)
				.Allocate(owner.scienceRate, owner.luxuryRate);
		}

		// Project the same worked squares and specialists under a different
		// government without changing the owner, city caches or slider settings.
		internal CommerceBudget ProjectCommerce(GameData game, Government government, int optimalCities, List<City> centers) {
			var rates = LocalCorruption(game, optimalCities, government: government, centers: centers);
			return CommerceAtRates(government, null, rates);
		}

		internal int TaxesAtScienceRate(int rate) =>
			CurrentCommerceBudget().Allocate(rate, owner.luxuryRate).taxes;

		// Scenario projects recover or consume actual commerce. Split the result
		// between taxes, science and luxuries before applying building bonuses.
		// The raw API stays script-free so a project can query its own baseline.
		private CommerceBudget CurrentCommerceBudget() {
			var budget = CommerceAtRates(owner.government, null, null);
			if (LosesAllOutput(owner.government)
					|| itemBeingProduced is not Inflow project
					|| !project.TryGetInflowYieldFunc(InflowYield.corruption, out var relief))
				return budget;

			var commerce = budget.commerce;
			int restored = Math.Clamp(relief.Invoke(new ScriptContext(owner, this)), -commerce.useful, commerce.corrupt);
			commerce.useful += restored;
			commerce.corrupt -= restored;
			return budget with { commerce = commerce };
		}

		private CommerceBudget CommerceAtRates(Government government, Building additional, CorruptionRates? projected) {
			int uncorruptedCommerce = TileCommerce(government);
			// Using our value of corruption, figure out how much useful
			// commerce we have to work with. Special case the catastrophic
			// corruption of anarchy, where no useful commerce is available.
			// We do this here rather than setting corruption to 100% because
			// CorruptableValue would give us one useful commerce.
			//
			// A city in civil disorder still pays: the Civilopedia says it
			// earns nothing, but Conquests takes only its shields (0x4b1220)
			// and adds up the taxes of every city (0x560110).
			var losses = projected ?? CurrentLosses;
			CorruptableValue commerce = ApplyCorruption(uncorruptedCommerce, losses.Commerce, losses);
			if (LosesAllOutput(government)) {
				commerce.useful = 0;
				commerce.corrupt = uncorruptedCommerce;
			}

			var activeBuildings = ActiveBuildings(government, additional).ToList();
			double researchMultiplier = 1 + activeBuildings.Sum(b => b.researchBonus);
			double luxuryMultiplier = 1 + activeBuildings.Sum(b => b.luxuryBonus);
			double taxMultiplier = 1 + activeBuildings.Sum(b => b.commerceBonus);

			return new CommerceBudget(this, commerce, researchMultiplier, luxuryMultiplier, taxMultiplier);
		}

		internal readonly record struct CommerceBudget(City city, CorruptableValue commerce,
				double researchMultiplier, double luxuryMultiplier, double taxMultiplier) {
			internal CommerceBreakdown Allocate(int scienceRate, int luxuryRate) {
				// Split the commerce first, then apply the building bonuses to each part.
				int baseBeakers = (commerce.useful * scienceRate + 5) / 10;
				int baseHappiness = (commerce.useful * luxuryRate + 5) / 10;

				// If the total exceeds available commerce, truncate luxury spending
				if (baseBeakers + baseHappiness > commerce.useful) {
					baseHappiness = commerce.useful - baseBeakers;
				}

				int baseTaxes = commerce.useful - baseBeakers - baseHappiness;

				// TODO: Science/Luxury commerce doesn't seem to be tabulating correctly, can be negative in some cases with specialists, might be ImportCiv3 issue?
				CommerceBreakdown result = new();
				result.corrupted = commerce.corrupt;
				result.beakers = (int)Math.Floor(baseBeakers * researchMultiplier);
				result.happiness = (int)Math.Floor(baseHappiness * luxuryMultiplier);
				result.taxes = (int)Math.Floor(baseTaxes * taxMultiplier);

				foreach (CityResident cr in city.residents) {
					result.beakers += cr.citizenType.Research;
					result.happiness += cr.citizenType.Luxuries;
					result.taxes += cr.citizenType.Taxes;
				}

				// An Age of Science speeds up all of the city's research.
				if (city.owner.IsInScienceAge) {
					result.beakers = (int)Math.Floor(result.beakers * city.owner.rules.ScienceAgeMultiplier);
				}

				return result;
			}
		}

		[MoonSharpHidden]
		public CommerceBreakdown CurrentCommerceYield() {
			CommerceBreakdown result = CurrentCommerceBudget().Allocate(owner.scienceRate, owner.luxuryRate);

			// commerce lua infow
			if (this.itemBeingProduced is Inflow inflowCommerce && inflowCommerce.TryGetInflowYieldFunc(InflowYield.commerce, out var commerceYieldFunc)) {
				int extraCommerce = commerceYieldFunc.Invoke(new ScriptContext(this.owner, this));
				result.wealth += extraCommerce;
			}

			// science lua infow
			if (this.itemBeingProduced is Inflow inflowScience && inflowScience.TryGetInflowYieldFunc(InflowYield.science, out var scienceYieldFunc)) {
				int extraBeakers = scienceYieldFunc.Invoke(new ScriptContext(this.owner, this));
				result.beakers += extraBeakers;
			}

			// happiness lua infow
			if (this.itemBeingProduced is Inflow inflowHappiness && inflowHappiness.TryGetInflowYieldFunc(InflowYield.happiness, out var happinessYieldFunc)) {
				int extraHappiness = happinessYieldFunc.Invoke(new ScriptContext(this.owner, this));
				result.happiness += extraHappiness;
			}

			return result;
		}

		// A building's upkeep in this city: none for trade installations
		// under Smith's Trading Company.
		public int MaintenanceOf(Building building) {
			if (owner.government?.ChargesBuildingUpkeep == false) return 0;
			int cost = BaseMaintenance(building, owner.government);
			return cost > 0 && WonderGrants(owner.government).Any(g => g.building == building) ? 0 : cost;
		}

		private int BaseMaintenance(Building building, Government government) {
			return !IsBuildingActive(building, government) || WonderEffects.PaysMaintenanceOf(owner, building, government) ? 0 : building.maintenanceCost;
		}

		internal int AdditionalMaintenance(Building building) {
			int saved = building.replacesOtherBuildings
				? constructed_buildings.Where(cb => cb.building.replacesOtherBuildings).Sum(cb => MaintenanceOf(cb.building))
				: 0;
			return MaintenanceOf(building) - saved;
		}

		public int MaintenanceCostsRaw() => MaintenanceCostsRaw(owner.government);

		internal int MaintenanceCostsRaw(Government government) =>
			government?.ChargesBuildingUpkeep == false ? 0 : NominalMaintenance(government);

		// CITY.MaintenanceGPT can retain the cost of active improvements even
		// when the government waives the bill. The treasury uses the amount above.
		internal int NominalMaintenance(Government government) {
			if (constructed_buildings.Count == 0) return 0;
			var grants = WonderGrants(government).Select(g => g.building).ToHashSet();
			int result = 0;
			foreach (CityBuilding cb in constructed_buildings) {
				if (!grants.Contains(cb.building))
					result += BaseMaintenance(cb.building, government);
			}
			return result;
		}

		[MoonSharpHidden]
		public int MaintenanceCosts() {
			if (owner.government?.ChargesBuildingUpkeep == false) return 0;
			int result = NominalMaintenance(owner.government);
			if (this.itemBeingProduced is Inflow inflowMaintenance && inflowMaintenance.TryGetInflowYieldFunc(InflowYield.maintenance, out var maintenanceYieldFunc)) {
				int lessMaintenance = maintenanceYieldFunc.Invoke(new ScriptContext(this.owner, this));
				result = Math.Max(0, result - lessMaintenance);
			}
			return result;
		}

		// What the fields yield beyond what the citizens eat, in good order.
		public int FoodGrowthPerTurn() {
			return CurrentFoodYield() - FoodConsumedPerTurn();
		}

		// What goes into the food box, or comes out of it. A city in disorder
		// eats exactly what it harvests (Conquests, 0x4b05d0): it neither
		// grows nor starves.
		public int FoodSurplus() => isInCivilDisorder ? 0 : FoodGrowthPerTurn();

		internal int FoodPerCitizen => owner.rules.FoodPerCitizen;

		// Resisters don't eat.
		public int FoodConsumedPerTurn() {
			return residents.Count(r => !r.isResisting) * FoodPerCitizen;
		}

		public int ResisterCount() {
			return residents.Count(r => r.isResisting);
		}

		// Puts every citizen who isn't resisting back to work, one at a time,
		// using the same logic as for a new citizen, so that the city's tiles
		// are chosen afresh. The citizens keep their nationality.
		public void ReassignCitizens(GameData gameData, bool manageMoods) {
			var role = C7Engine.AI.DomesticAI.RoleFor(this);
			List<CityResident> workers = residents.Where(r => !r.isResisting).ToList();
			foreach (CityResident r in workers) {
				if (r.tileWorked != Tile.NONE) {
					r.tileWorked.personWorkingTile = null;
					r.tileWorked = Tile.NONE;
				}
				r.citizenType = gameData.citizenTypes.Find(x => x.IsDefaultCitizen);
				residents.Remove(r);
			}
			C7Engine.AI.CityTileAssignmentAI.Reassign(gameData, this, workers, manageMoods, role);
		}


		private void RemoveLastCitizen() {
			RemoveCitizenAt(residents.Count - 1);
		}

		public void RemoveRandomCitizen(Random random = null) {
			if (residents.Count == 1)
				return; // TODO: Handle extreme case

			var idx = (random ?? GameData.rng).Next(residents.Count);
			RemoveCitizenAt(idx);
		}

		// How many citizens forced resettlement costs the city: one from a
		// town, two from a city, three from a metropolis. Ours: the last
		// citizen stays, as resettlement founds no ruins.
		internal int ResettlementLoss(Rules rules) {
			int loss = residents.Count > rules.MaximumLevel2CitySize ? 3
				: residents.Count > rules.MaximumLevel1CitySize ? 2 : 1;
			return Math.Min(loss, residents.Count - 1);
		}

		private void RemoveCitizenAt(int index) {
			if (residents[index].tileWorked is Tile worked) worked.personWorkingTile = null;
			residents.RemoveAt(index);
		}

		// A citizen dies, for example working a square the lava runs over.
		public void RemoveCitizen(CityResident resident) {
			int index = residents.IndexOf(resident);
			if (index >= 0 && residents.Count > 1) {
				RemoveCitizenAt(index);
			}
		}

		public void AddCitizen(CityResident cr) {
			// Ours: men and women in turn. Rolling for it would disturb the game's dice.
			cr.woman = residents.Count(r => r.woman) * 2 < residents.Count;
			residents.Add(cr);
		}

		// Adds one citizen of the owner's nationality and the default citizen
		// type, and puts them to work on a tile.
		public void AddDefaultCitizen(GameData gameData, Civilization nationality = null) {
			CityResident newResident = new CityResident();
			newResident.nationality = nationality ?? owner.civilization;
			newResident.city = this;
			newResident.citizenType = gameData.citizenTypes.Find(x => x.IsDefaultCitizen);
			AddCitizen(newResident);
			C7Engine.AI.CityTileAssignmentAI.AssignNewCitizenToTile(gameData, newResident);
		}

		public void RemoveCitizens(int number) {
			for (int i = 0; i < number; i++) {
				if (residents.Count > 0) {
					RemoveLastCitizen();
				} else {
					Log.Warning("Trying to remove last citizen from " + name);
					break;
				}
			}
		}

		public void RemoveAllCitizens() {
			while (residents.Count > 0) {
				RemoveLastCitizen();
			}
		}

		public override string ToString() {
			return $"{name} ({residents.Count})";
		}

		public int GetCulture() {
			return perPlayerCulture[owner];
		}

		public int GetCultureFor(Player player) {
			return perPlayerCulture.GetValueOrDefault(player, 0);
		}

		private int CultureFrom(CityBuilding cb) {
			// Captured wonders retain their effects but only produce culture for their builder.
			if (cb.builtByPlayer != null && cb.builtByPlayer != owner) {
				return 0;
			}
			if (IsCultureSuppressed()) return 0;
			int culture = cb.building.culturePerTurn;
			if (culture != 0 && cb.AgeInYears() >= 1000) culture *= 2;
			return owner.mobilized ? culture / 2 : culture;
		}

		public int GetCulturePerTurnRaw() => GetBuildings().Sum(CultureFrom);

		[MoonSharpHidden]
		public int GetCulturePerTurn() => GetCulturePerTurnRaw() + InflowCulture();

		// A xenophobic government's culture takes no root among foreigners.
		internal bool IsCultureSuppressed(Government government = null) =>
			(government ?? owner.government)?.xenophobic == true
			&& 2 * residents.Count(r => r.nationality == owner.civilization) < residents.Count;

		private int InflowCulture() {
			if (IsCultureSuppressed()) return 0;
			if (itemBeingProduced is Inflow inflow && inflow.TryGetInflowYieldFunc(InflowYield.culture, out var cultureYieldFunc)) {
				return cultureYieldFunc.Invoke(new ScriptContext(owner, this));
			}
			return 0;
		}

		public int GetBorderExpansionLevel() {
			// Give ourselves a minimum of 1 culture to avoid taking the log of 0
			int culture = Math.Max(1, GetCulture());

			// Take the log10 of culture, rounding down (so a culture of 123
			// would be 2, a culture of 5 would be 0, etc) and then add one to
			// get the expansion level. With 0-9 culture our culture goal is 10^1
			// and we have one tile of borders, with 10-99 our culture goal is
			// 10^2 and we have two tiles of borders.
			return (int)Math.Floor(Math.Log10(culture)) + 1;
		}

		public void AddBuilding(Building building) {
			// The editor defines one mutually exclusive class (power plants).
			// Only replace actual improvements, never a wonder's virtual grant.
			if (building.replacesOtherBuildings) {
				foreach (var old in constructed_buildings.Where(cb => cb.building.replacesOtherBuildings).ToList())
					RemoveBuilding(old);
			}
			constructed_buildings.Add(new CityBuilding {
				building = building,
				builtByPlayer = owner,
				year = CurrentYear(),
				totalCulture = 0
			});
			RefreshBuildingEffects(building);
		}

		public void RemoveBuilding(CityBuilding building) {
			if (constructed_buildings.Remove(building))
				RefreshBuildingEffects(building.building);
		}

		private void RefreshBuildingEffects(Building building) {
			var game = EngineStorage.gameData;
			if (building.AffectsTradeRoutes())
				game?.InvalidateCachedTradeNetwork();
			// During creation and import the owner establishes the ranks once
			// all cities and their palaces have been added.
			if (!tradeRevision.HasValue || owner.citiesWithCorruptionWonders.Count == 0) return;
			if (building.AffectsEmpireCorruption())
				owner.DoCorruptionCalculations(game);
			else if (building.reducesCorruption)
				CalculateCorruption(game);
		}

		// The same facilities that train veterans repair and upgrade their
		// branch of the military. Free facilities from wonders count too.
		internal bool HasTrainingFacility(MapUnit unit) =>
			ActiveBuildings().Any(b => unit.IsLandUnit() && b.providesVeteranGroundUnits
				|| unit.IsWaterUnit() && b.providesVeteranSeaUnits
				|| unit.IsAirUnit() && b.providesVeteranAirUnits);

		public void AddUnit(UnitPrototype proto, GameData gameData) {
			MapUnit newUnit = proto.GetInstance(gameData.GenerateID(proto.name), proto, owner, location: location);
			newUnit.experienceLevelKey = gameData.defaultExperienceLevelKey;
			newUnit.experienceLevel = gameData.defaultExperienceLevel;
			// Start at full health, including the unit type's HP bonus.
			newUnit.hitPointsRemaining = newUnit.maxHitPoints;

			location.unitsOnTile.Add(newUnit);
			gameData.mapUnits.Add(newUnit);
			owner.AddUnit(newUnit);

			foreach (Building building in ActiveBuildings())
				building.onFinishedUnitProduction?.Invoke(newUnit);
			RallyNewUnit(newUnit);
		}

		// Keep other assignments (including manual specialists) intact.
		internal void RelocateBlockedWorker(CityResident worker, GameData game) {
			Tile tile = worker.tileWorked;
			if (tile == Tile.NONE || (!tile.HasCity() && tile.owningCity?.owner == owner && !MapUnit.HasHostileUnits(tile, owner))) return;
			tile.personWorkingTile = null;
			worker.tileWorked = Tile.NONE;
			C7Engine.AI.CityTileAssignmentAI.AssignNewCitizenToTile(game, worker);
		}

		// The list of tiles that could be worked by this city.
		// This isn't necessarily a subset of our borders, because we're allowed
		// to work tiles owned by our civ in our big fat cross, even if our
		// borders haven't expanded yet.
		public List<Tile> GetWorkableTiles(bool includeOccupied = false) {
			List<Tile> result = new();
			foreach (Tile t in GetTilesOfRank(owner.rules.MaxRankOfWorkableTiles)) {
				// Skip tiles not owned by this player.
				if (t.owningCity == null || t.owningCity.owner != this.owner) {
					continue;
				}

				// Occupation blocks labor without moving the border or the
				// resources that count for building prerequisites.
				if (t.HasCity() || (!includeOccupied && MapUnit.HasHostileUnits(t, owner))) {
					continue;
				}

				result.Add(t);
			}
			return result;
		}

		// The list of tiles that are within the borders of this city, without
		// taking into account border collisions with other cities.
		public List<Tile> GetTilesWithinBorders() {
			return GetTilesOfRank(GetBorderExpansionLevel());
		}

		// Like GetTilesWithinRankDistance, but with the filtering of ocean
		// tiles for city border calculations.
		private List<Tile> GetTilesOfRank(int rank) {
			List<Tile> result = new();
			foreach (Tile t in location.GetTilesWithinRankDistance(rank)) {
				// Law II
				// Ocean tiles may only hold claims of rank 2.
				if (t.baseTerrainType.Key == "ocean" && t.RankDistanceTo(location) > 2) {
					continue;
				}
				result.Add(t);
			}
			return result;
		}

		private int CorruptionDistance(GameData game, Government government, List<City> centers, int maximum) {
			int distance = centers.Min(x => location.RankDistanceTo(x.location));
			distance = government.corruptionType switch {
				Government.CorruptionType.Minimal => 3 * distance / 4,
				Government.CorruptionType.Rampant => 3 * distance / 2,
				Government.CorruptionType.Communal => maximum / 4,
				_ => distance
			};
			if (!game.GetTradeNetwork().ConnectedForCorruption(owner, this))
				distance = 5 * distance / 4;
			return Math.Clamp(distance, 2, maximum);
		}

		// A displayed percentage cannot represent the rounding of an odd
		// rank times an odd yield. Cache the inputs for each actual yield.
		internal readonly record struct CorruptionFactor(int Distance, int Maximum, int Rank, int Optimal) {
			private readonly float fixedRate;
			public CorruptionFactor(float rate) : this(0, 0, 0, 0) => fixedRate = rate;

			private int AdjustedRank => Rank < Optimal ? Rank : 2 * Rank - Optimal;
			public float Rate => Maximum == 0 ? fixedRate : (float)Distance / Maximum + AdjustedRank / (2f * Optimal);

			public int Loss(int value) {
				if (Maximum == 0) return CorruptableValue.Loss(value, fixedRate);
				long rankPart = ((long)AdjustedRank * value + 1) / 2;
				long denominator = (long)Maximum * Optimal;
				long numerator = (long)Distance * value * Optimal + rankPart * Maximum;
				return (int)((numerator + denominator / 2) / denominator);
			}
		}

		public void CalculateCorruption(GameData gameData) {
			CalculateCorruption(gameData, owner.GetAdjustedOptimalCityNumber(gameData));
		}

		internal void CalculateCorruption(GameData gameData, int empireOptimalCities) {
			cachedLosses = LocalCorruption(gameData, empireOptimalCities);
			cachedEmpireOptimalCities = empireOptimalCities;
			cachedCelebration = celebratingWeLoveTheKingDay;
			tradeRevision = gameData.TradeNetworkRevision;
		}

		private readonly record struct CorruptionRates(CorruptionFactor Commerce, CorruptionFactor Waste, int CapTenths, int Percent) {
			public float CappedCommerce => Math.Min(Commerce.Rate * Percent / 100, CapTenths / 10f);
			public float CappedWaste => Math.Min(Waste.Rate * Percent / 100, CapTenths / 10f);
		}

		private CorruptionRates LocalCorruption(GameData gameData, int empireOptimalCities, Building additional = null,
				Government government = null, List<City> centers = null, (City source, Building wonder)? preview = null) {
			government ??= owner.government;
			// "In [...] capital cities [...] corruption is automatically set and
			// no formula is calculated" (editor help on the Corruption
			// Modifier). This matters under Communism, whose rank and distance
			// are the same in every city: "corruption for the Palace city
			// itself is always 0, and this applies even in Communism" (T-hawk
			// in the thread cited above).
			// Without a capital there is nothing to measure from, and Conquests
			// takes no losses at all, even with a Forbidden Palace (0x4b1220).
			centers ??= owner.citiesWithCorruptionWonders;
			if (government.corruptionType == Government.CorruptionType.Off || IsCapital() || centers.Count == 0)
				return new(default, default, 10, 100);

			List<CityBuilding> buildings = GetBuildings(government, additional, preview);
			int improvements = buildings.Count(cb => cb.building.reducesCorruption && IsBuildingActive(cb.building, government));
			int wonders = buildings.Count(cb => cb.building.IsActiveCorruptionWonder(owner, government));
			int mapCities = gameData.map.optimalNumberOfCities;
			int optimalCities = empireOptimalCities + mapCities * improvements / 4;
			int rank = government.corruptionType == Government.CorruptionType.Communal
				? owner.cities.Count / 2 : Math.Max(0, rankIndex);

			int maximum = Math.Max(2, (location.map.numTilesWide + location.map.numTilesTall) / 4);
			int distance = CorruptionDistance(gameData, government, centers, maximum);
			int reductions = improvements + 7 * wonders;
			for (int i = 0; i < reductions && distance > 1; i++)
				distance = (distance + 1) / 2;

			var commerce = new CorruptionFactor(distance, maximum, rank, optimalCities);
			// Celebration adds a separate quarter of the map OCN and one
			// more rounded halving for waste only. It leaves the cap intact.
			var waste = celebratingWeLoveTheKingDay
				? new CorruptionFactor((distance + 1) / 2, maximum, rank, optimalCities + mapCities / 4)
				: commerce;
			int cap = Math.Max(0, 9 - reductions);
			return new(commerce, waste, cap, Math.Max(0, owner.PersonalDifficulty(gameData).CorruptionPercentage));
		}

		// Conquests (0x4be4d0) wants more happy citizens than content ones,
		// with no unhappy citizens, resistance or food deficit. Specialists
		// have a mood of their own: they count toward the minimum size, but
		// neither as happy nor as content, whatever mood we still cache.
		// The moods at the end of the turn decide whether disorder begins, goes on
		// or ends. Loading a game or refreshing faces must not (0x4be080).
		public void UpdateDisorder(GameData gameData) {
			bool wasInDisorder = isInCivilDisorder;
			isInCivilDisorder = RecalculateCitizenMoods(gameData) == Mood.Unhappy;
			turnsInCivilDisorder = isInCivilDisorder ? turnsInCivilDisorder + 1 : 0;
			if (owner.isHuman && wasInDisorder && !isInCivilDisorder) {
				// Civ3's CIVIL_DISORDER_OVER. Riots announces the rest.
				new MsgShowTemporaryPopup(owner.id, Translation.TrFormat("Civil disorder in {0} is over.", name), location).send();
			}
		}

		// Follows UpdateDisorder (0x4be4d0).
		public void UpdateCelebration() {
			bool wasCelebrating = celebratingWeLoveTheKingDay;
			celebratingWeLoveTheKingDay = QualifiesForWeLoveTheKingDay();
			if (owner.isHuman && wasCelebrating != celebratingWeLoveTheKingDay) {
				// Civ3's WELOVEKING and WELOVEKINGOVER.
				string message = celebratingWeLoveTheKingDay
					? Translation.TrFormat("The people of {0} love you! We Love the King Day has begun!", name)
					: Translation.TrFormat("We Love the King Day in {0} is over.", name);
				new MsgShowTemporaryPopup(owner.id, message, location).send();
			}
		}

		// A turn passes for the anger over sacrificed and drafted citizens, and
		// the city may draft again.
		public void WearOffAnger() {
			if (turnsOfUnhappinessDueToPopRushing > 0) --turnsOfUnhappinessDueToPopRushing;
			if (turnsOfUnhappinessDueToDrafting > 0) --turnsOfUnhappinessDueToDrafting;
			unitsDraftedThisTurn = 0;
		}

		public bool QualifiesForWeLoveTheKingDay() {
			if (isInCivilDisorder || residents.Count == 0 || residents.Count < owner.rules.MinimumPopulationForWeLoveTheKing)
				return false;

			int happy = 0, content = 0;
			foreach (CityResident resident in residents) {
				if (resident.isResisting) return false;
				if (!resident.IsLaborer) continue;
				if (resident.mood == CityResident.Mood.Unhappy) return false;
				if (resident.mood == CityResident.Mood.Happy) ++happy;
				else ++content;
			}
			return happy > content && FoodGrowthPerTurn() >= 0;
		}

		// Does the per turn culture updating for the city and returns whether
		// the borders need to be updated.
		public bool UpdateCultureAndCheckForExpansion() {
			int start = GetBorderExpansionLevel();
			int culture = 0;
			foreach (CityBuilding cb in GetBuildings()) {
				int produced = CultureFrom(cb);
				cb.totalCulture += produced;
				culture += produced;
			}
			perPlayerCulture[owner] += culture + InflowCulture();

			return start != GetBorderExpansionLevel();
		}

		// Initializes the citizen moods, before positive and negative
		// influcences are added. A fixed number of citizens are born content,
		// based on the difficulty level, and after that all citizens are born
		// unhappy. Specialists and resisters are excluded from this.
		private void InitializeMoodsForDifficulty(Difficulty gameDifficulty) {
			int numLaborers = residents.Count(x => x.IsLaborer);
			int content = Math.Min(gameDifficulty.NumberOfCitizensBornContent, numLaborers);

			foreach (CityResident r in residents) {
				if (!r.IsLaborer) {
					continue;
				}

				r.hasImportedMood = false;
				if (content > 0) {
					--content;
					r.mood = CityResident.Mood.Content;
				} else {
					r.mood = CityResident.Mood.Unhappy;
				}
			}
		}

		// Attemps to move the specified number of citizens that have mood `from`
		// to mood `to`, returning the actual number changed.
		private int ApplyMoodChange(int count, CityResident.Mood from, CityResident.Mood to) {
			int result = 0;

			foreach (CityResident r in residents) {
				if (!r.IsLaborer) {
					continue;
				}

				if (count <= 0) {
					break;
				}

				if (r.mood == from) {
					--count;
					++result;
					r.mood = to;
				}
			}

			return result;
		}

		// Handles the process of consuming content to happy moves, first making
		// content faces happy, then unhappy to happy at 1/2 the rate, and then
		// applying the remainder of unhappy->content, if any.
		private void ConsumeContentToHappyMoves(int contentToHappyMoves) {
			CityResident.Mood happy = CityResident.Mood.Happy;
			CityResident.Mood content = CityResident.Mood.Content;
			CityResident.Mood unhappy = CityResident.Mood.Unhappy;

			// Now move content faces to happy faces.
			contentToHappyMoves -= ApplyMoodChange(contentToHappyMoves, content, happy);

			// If there are moves left over we can try moving unhappy
			// faces to happy, but it takes two "points".
			contentToHappyMoves -= 2 * ApplyMoodChange(contentToHappyMoves / 2, unhappy, happy);

			// Account for the remainder of the integer division
			// (ApplyMoodChange ignores a negative input).
			ApplyMoodChange(contentToHappyMoves, unhappy, content);
		}

		public enum Mood {
			Unhappy,
			Happy
		};

		// Civ3 editor help: the government's military police limit is how many
		// "military units (units with attack rating greater than zero)" in a
		// city reduce unhappiness. Only our own land units count.
		public int MilitaryPoliceCount() => MilitaryPoliceCount(owner.government);

		internal int MilitaryPoliceCount(Government government) {
			int eligible = Resistance.PoliceUnits(this);
			return Math.Min(government.militaryPoliceLimit, eligible);
		}

		// Keep only the police needed for the current jobs. A forecast
		// must not replace imported moods or change which faces the UI shows.
		internal int PoliceNeededForOrder(GameData game) {
			int present = MilitaryPoliceCount();
			if (present == 0) return 0;
			var faces = residents.Select(r => (r, r.mood, r.hasImportedMood)).ToList();
			try {
				for (int count = 0; count <= present; ++count)
					if (RecalculateCitizenMoods(game, count) != Mood.Unhappy) return count;
				// The current jobs cannot be maintained even at full strength.
				// Leave the usual garrison and let the governor reassign them.
				return 0;
			} finally {
				foreach (var (resident, mood, imported) in faces) {
					resident.mood = mood;
					resident.hasImportedMood = imported;
				}
			}
		}

		// This function does the heavy lifting of happiness calculations,
		// combining the various bonuses and penalties that affect citizen moods.
		//
		// Some references:
		//  - https://forums.civfanatics.com/threads/how-is-happiness-calculated.74966/
		//  - https://codehappy.net/apolyton/threads/83368-1.htm
		//
		// Unhappiness from war, hurrying and the like cancels happy faces before
		// it touches content ones. Players describe it the other way round, but
		// all the cities of France, at war under a Republic, and of the Zulus,
		// Mayans and Aztecs after hurrying agree with this in Conquests saves
		// (CitizenMoodTest).
		public Mood RecalculateCitizenMoods(GameData gameData) =>
			RecalculateCitizenMoods(gameData, MilitaryPoliceCount());

		internal static int LuxuryFaces(int types, bool marketplace) =>
			marketplace ? (types / 2 + 1) * ((types + 1) / 2) : types;

		internal Mood RecalculateCitizenMoods(GameData gameData, int police, Building additional = null,
				int newLuxuries = 0, bool ignoreLuxuryRate = false) {
			CityResident.Mood happy = CityResident.Mood.Happy;
			CityResident.Mood content = CityResident.Mood.Content;
			CityResident.Mood unhappy = CityResident.Mood.Unhappy;
			InitializeMoodsForDifficulty(owner.PersonalDifficulty(gameData));

			// We want to track the move deltas from content to happy and unhappy
			// to content. We can also move from unhappy straight to content,
			// but it costs 2 "points" from the contentToHappy counter, and is
			// only applied if there are no content faces.
			int contentToHappyMoves = 0;
			int unhappyToContentMoves = 0;

			// Each citizen lost to pop rushing has a 20 turn penalty, so
			// multiple citizens lost causes multiple unhappy faces.
			if (turnsOfUnhappinessDueToPopRushing > 0) {
				contentToHappyMoves -= (turnsOfUnhappinessDueToPopRushing - 1) / gameData.rules.TurnPenaltyForEachHurrySacrifice + 1;
			}

			// Each drafted citizen likewise leaves one unhappy for its turns.
			if (turnsOfUnhappinessDueToDrafting > 0) {
				contentToHappyMoves -= (turnsOfUnhappinessDueToDrafting - 1) / Math.Max(1, gameData.rules.TurnPenaltyForEachDraftedCitizen) + 1;
			}
			contentToHappyMoves += WarWeariness.HappyCitizens(this) - WarWeariness.UnhappyCitizens(this);
			contentToHappyMoves -= confusedCitizens;
			contentToHappyMoves -= Resistance.HomeCountryUnhappiness(this, gameData);

			// Building happiness/unhappiness, which only affects the unhappy to
			// content transition, nothing with happy faces.
			var activeBuildings = ActiveBuildings(additional: additional).ToList();
			foreach (Building building in activeBuildings) {
				unhappyToContentMoves -= building.unhappyFacesInCity;
				unhappyToContentMoves += building.contentFacesInCity;
				// The Oracle doubles what temples do.
				if (building.contentFacesInCity > 0 && WonderEffects.DoublesHappinessOf(owner, building)) {
					unhappyToContentMoves += building.contentFacesInCity;
				}
			}

			// Buildings in our other cities with an empire-wide effect.
			unhappyToContentMoves += owner.GetNetContentFacesFromOtherCities(this);

			// Depending on the government type, military units can serve as
			// military police.
			unhappyToContentMoves += police;

			// Luxury spending moves content faces to happy faces.
			contentToHappyMoves += ignoreLuxuryRate
				? residents.Sum(r => r.citizenType.Luxuries)
				: CurrentCommerceYield().happiness;

			// As do luxury resources, which can be boosted by marketplaces.
			contentToHappyMoves += LuxuryFaces(GetLuxuries(gameData).Count + newLuxuries,
				activeBuildings.Any(b => b.increasesLuxuryTrade));

			if (contentToHappyMoves >= 0) {
				if (unhappyToContentMoves >= 0) {
					// First apply all the unhappy->content moves. If there are
					// left over content faces that's ok, they can't be used to
					// get a citizen to happy.
					ApplyMoodChange(unhappyToContentMoves, unhappy, content);

					// Then do the same for content->happy moves, which can also
					// make unhappy->happy moves.
					ConsumeContentToHappyMoves(contentToHappyMoves);
				} else {
					int happyPoints = contentToHappyMoves;
					int sadPoints = -unhappyToContentMoves; // Deal with positive numbers

					// Each "sadness point" wipes away a content->happy move,
					// so netralize things out.
					contentToHappyMoves = Math.Max(0, happyPoints - sadPoints);
					sadPoints = Math.Max(0, sadPoints - happyPoints);

					// Use up all our content to happy moves.
					ConsumeContentToHappyMoves(contentToHappyMoves);

					// Now apply any remaining "sadness points", moving happy
					// faces back to content.
					ApplyMoodChange(sadPoints, happy, content);
				}
			} else {
				if (unhappyToContentMoves >= 0) {
					int sadPoints = -contentToHappyMoves; // Deal with positive numbers
					int contentPoints = unhappyToContentMoves;

					// Each H->C move point wipes away a content move, so
					// netralize things out.
					unhappyToContentMoves = Math.Max(0, contentPoints - sadPoints);
					sadPoints = Math.Max(0, sadPoints - contentPoints);

					// Content faces get moved to unhappy by the penalty. We
					// start with some content based on the difficulty level so
					// this is meaningful. We don't need to worry about H->U
					// moves because there is no way to have happy faces on this
					// code path.
					ApplyMoodChange(sadPoints, content, unhappy);

					// Then our positive U->C moves get applied.
					ApplyMoodChange(unhappyToContentMoves, unhappy, content);
				} else {
					int sadPoints = -contentToHappyMoves; // Deal with positive numbers

					// We have buildings that make happy faces go to content
					// faces, but there is no way to have happy faces on this
					// code path, so we just need to move content faces to
					// unhappy faces with the main penalty.
					ApplyMoodChange(sadPoints, content, unhappy);
				}
			}

			int happyCount = 0;
			int unhappyCount = 0;
			// Only loop through default citizens
			// Specialists retain their mood in CityResident data which we don't want to count here
			foreach (CityResident cr in residents.Where(c => c.IsLaborer)) {
				if (cr.mood == CityResident.Mood.Happy) { ++happyCount; }
				if (cr.mood == CityResident.Mood.Unhappy) { ++unhappyCount; }
			}
			if (unhappyCount > 0 && unhappyCount > happyCount) {
				return Mood.Unhappy;
			} else {
				return Mood.Happy;
			}
		}

		private Dictionary<Resource, int> ListResourceAccess(GameData gameData, ResourceCategory category) {
			Dictionary<Resource, int> availableResources = gameData.GetTradeNetwork().GetResourcesAvailableToCity(owner, this);
			Dictionary<Resource, int> result = new();
			foreach ((Resource r, int count) in availableResources) {
				if (r.Category == category) {
					result[r] = count;
				}
			}
			return result;
		}

		public Dictionary<Resource, int> GetStrategicResources(GameData gameData) {
			return ListResourceAccess(gameData, ResourceCategory.STRATEGIC);
		}

		public Dictionary<Resource, int> GetLuxuries(GameData gameData) {
			return ListResourceAccess(gameData, ResourceCategory.LUXURY);
		}
	}
}
