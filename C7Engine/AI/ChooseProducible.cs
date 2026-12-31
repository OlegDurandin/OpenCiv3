using System;
using System.Collections.Generic;
using System.Linq;
using Serilog;
using C7GameData;
using C7GameData.Save;
using C7Engine.AI;
using C7Engine.AI.UnitAI;
using static C7GameData.PlayerRelationship;

namespace C7Engine {
	public class ChooseProducible {
		private static ILogger log = Log.ForContext<ChooseProducible>();

		record struct ProducibleStats(
			float bestAttack,
			float bestDefense,
			int numberOfReachableOpenCitySpots,
			UnitPrototype expeditionOrder,
			bool canBuildWarship,
			bool inExpansionPhase,
			PlayerCommerceBreakdown budget,
			CityRole role,
			VictoryPlan victory,
			int projectedSupport,
			bool needsReinforcements,
			bool crowdsOutResearch
		) {
			// Reserve part of recurring output for science. Temporary wealth
			// production and a large stockpile cannot sustain a standing army.
			private int Available => budget.taxes + budget.taxmenTaxes + budget.beakers
				+ budget.fromOtherCivs - budget.toOtherCivs - budget.maintenance;
			// Leave at least a quarter of recurring income for research or
			// a drop in trade. Wealth and treasury reserves are temporary.
			public bool RecruitmentStrainsBudget => crowdsOutResearch || (projectedSupport > 0 && 4L * projectedSupport >= 3L * Available);
			public bool HighSupport => projectedSupport > 0 && 3 * projectedSupport >= Available;
			public bool Overextended(int support) => support > 0 && 2 * support >= Available;
		}

		public static IProducible Choose(City city, Player player) => Choose(city, player, null);

		internal static IProducible Choose(City city, Player player, SettlerLocationAI.WaitingSettlers sites) {
			List<IProducible> options = city.ListProductionOptions(EngineStorage.gameData).ToList();
			if (options.Count == 0)
				return null;
			ProducibleStats stats = CalculateStats(city, options, sites);

			IProducible best = null;
			float bestScore = int.MinValue;

			log.Debug($"{player.civilization.name}: {city}---- {stats.inExpansionPhase} {stats.numberOfReachableOpenCitySpots}");
			foreach (IProducible option in options) {
				// Get the item score, with a +/- 10% random adjustment to make
				// things seem appropriately random.
				float score = BuildPreferences.Apply(player, option, ScoreProducible(stats, city, player, option));
				float variation = GameData.rng.Next(90, 110) / 100.0f;
				if (score == int.MinValue)
					continue;
				// After another nation wins a race, favor useful alternatives
				// that can absorb the shields. Never override an illegal choice.
				if (!player.isHuman && city.shieldsStored > 0 && option is not Inflow
						&& city.itemBeingProduced is Building lost && lost.IsGreatWonder()
						&& EngineStorage.gameData.GreatWondersBuilt.Contains(lost.name))
					score += 20f * Math.Min(city.shieldsStored, player.ShieldCost(option)) / city.shieldsStored;
				score *= variation;
				if (score > bestScore) {
					bestScore = score;
					best = option;
				}
				log.Debug($"\t{option}: {score}");
			}
			log.Debug($"\t\tchose {best}");
			return best;
		}

		// The score of one option, without the random adjustment.
		internal static float Score(City city, Player player, IProducible option) {
			List<IProducible> options = city.ListProductionOptions(EngineStorage.gameData).ToList();
			return ScoreProducible(CalculateStats(city, options), city, player, option);
		}

		private static float ScoreProducible(ProducibleStats stats, City city, Player player, IProducible option) {
			if (option is UnitPrototype unit) {
				return ScoreUnit(stats, city, player, unit);
			} else if (option is Building building) {
				float score = ScoreBuilding(stats, city, player, building);
				bool preferred = city.Governor switch {
					GovernorFocus.Growth => building.doublesCityGrowthRate || building.allowsCitySize2 || building.allowsCitySize3,
					GovernorFocus.Production => building.productionBonus > 0,
					GovernorFocus.Commerce => building.commerceBonus > 0 || building.reducesCorruption,
					_ => false
				};
				return preferred && score > 0 ? score * 2 : score;
			} else if (option is Inflow inflow) {
				return ScoreInflow(stats, city, player, inflow);
			} else {
				throw new Exception($"Unexpected producible: {option}");
			}
		}

		private static float ScoreInflow(ProducibleStats stats, City city, Player player, Inflow inflow) {
			// Zero research can be a result of slider rounding or a completed
			// technology. Check the actual budget before suspending construction.
			if (!inflow.TryGetInflowYieldFunc(InflowYield.commerce, out _) || player.government.transitionType
				|| !city.location.unitsOnTile.Any(u => u.owner == player && !u.IsLoaded() && u.CanDefendOnLand()))
				return -1000;

			// During a review, count only the income that will remain if this
			// city stops making wealth. Other cities may still be covering costs.
			int income = stats.budget.Netflows() - city.CurrentCommerceYield().wealth;
			if (income < 0 && player.gold + 5L * income < 0)
				return 80;
			// A temporary fallback when even the best alternative would be
			// another expensive garrison. Useful construction still wins.
			return stats.HighSupport || stats.crowdsOutResearch ? 0 : -1000;
		}

		// How many nuclear weapons the AI keeps at most.
		public const int MaxNuclearWeapons = 2;

		// Keep a single deterrent in peacetime only after observing a
		// nuclear rival. Count orders across all cities toward the cap.
		internal static bool WantsMissile(Player player, City city, UnitPrototype unit, bool atWar) {
			if (unit.nuclearWeapon) {
				int arsenal = CountOwnedOrInProduction(player, city, u => u.nuclearWeapon);
				if (atWar) return arsenal < MaxNuclearWeapons;
				return arsenal == 0 && unit.icbm && EngineStorage.gameData.GetKnownRivals(player)
					.Any(rival => rival.isIncludedInGame && MissileAI.KnownNuclearPower(player, rival));
			}
			return atWar && unit.cruiseMissile && CountOwnedOrInProduction(player, city, u => u.cruiseMissile) < player.cities.Count;
		}

		// Whether the AI wants a submarine for a tactical nuke that has none.
		internal static bool WantsNukeCarrier(Player player, City city, bool atWar) {
			if (!atWar || !city.location.NeighborsOcean()) {
				return false;
			}
			int nukesToCarry = player.units.Count(u => u.unitType.tacticalMissile && u.loadedOnUnitId == null)
				+ CountInProduction(player, city, u => u.tacticalMissile);
			int emptySubs = player.units.Count(u => u.unitType.canCarryTacticalMissiles && NukeSubAI.Nukes(u).Count == 0)
				+ CountInProduction(player, city, u => u.canCarryTacticalMissiles);
			return nukesToCarry > emptySubs;
		}

		// A single strike aircraft, ready or nearing completion, suffices.
		// Check the sea lane separately when scoring a real ship design.
		internal static bool WantsCarrier(Player player, City city, bool atWar) {
			if (!atWar || !city.location.NeighborsOcean() || CountOwnedOrInProduction(player, city, u => u.canCarryAircraft) > 0) {
				return false;
			}
			int reach = NavalWarAI.CarrierReach(city);
			return reach > 0 && NavalWarAI.KnownTargets(player).Any(t => player.cities.All(c => c.location.DistanceTo(t) > reach));
		}

		// Limit the fleet across all ports, including ships currently being built.
		internal static bool WantsShip(Player player, City city, UnitPrototype type) {
			int transports = CountOwnedOrInProduction(player, city, NavalWarAI.Transport);
			if (NavalWarAI.Transport(type)) {
				int troops = player.units.Count(u => u.CanDefendOnLand() && u.CanAttack() && u.IsLoadable()
					&& !u.IsLoaded() && !u.unitType.isKing && u.location.continent == city.location.continent);
				return transports < Math.Min(3, troops / 2)
					&& NavalWarAI.KnownTargets(player).Any(t => t.continent != city.location.continent);
			}
			if (!NavalWarAI.Warship(type) || type.immobile) {
				return false;
			}
			int threats = player.tileKnowledge.activeTiles.Count(t => Tile.IsTileValid(t) && t.IsWater()
				&& t.unitsOnTile.Any(u => u.IsWaterUnit() && !u.owner.isBarbarians && AtWar(player, u.owner) && u.IsVisibleTo(player)));
			// A charted coastal front needs ships even before we spot a
			// hostile fleet. Fund up to two blockade stations within the cap.
			var seas = NavalWarAI.Approaches(player, city.location).Select(t => t.continent).ToHashSet();
			threats += NavalWarAI.KnownTargets(player).SelectMany(t => NavalWarAI.Approaches(player, t))
				.Where(t => seas.Contains(t.continent)).Distinct().Take(2).Count();
			return CountOwnedOrInProduction(player, city, NavalWarAI.Warship)
				< Math.Min(5, transports + threats + CountOwnedOrInProduction(player, city, u => u.canCarryAircraft));
		}

		// If no dedicated warship can be built, allow a single spare
		// armed transport. Include orders at other ports in both limits.
		private static bool FirstEscort(Player player, City city, UnitPrototype unit, bool canBuildWarship) {
			if (unit.immobile || CountOwnedOrInProduction(player, city, NavalWarAI.Warship) > 0) return false;
			if (NavalWarAI.Warship(unit))
				return CountOwnedOrInProduction(player, city, u => NavalWarAI.Transport(u) || u.canCarryAircraft) > 0;
			return !canBuildWarship && NavalWarAI.Transport(unit) && unit.attack > 0
				&& CountOwnedOrInProduction(player, city, NavalWarAI.Transport) == 1;
		}

		private static int CountInProduction(Player player, City city, Func<UnitPrototype, bool> kind) {
			return player.cities.Count(c => c != city && c.itemBeingProduced is UnitPrototype p && kind(p));
		}

		private static int CountOwnedOrInProduction(Player player, City city, Func<UnitPrototype, bool> kind) {
			return player.units.Count(u => kind(u.unitType)) + CountInProduction(player, city, kind);
		}

		private static float ScoreUnit(ProducibleStats stats, City city, Player player, UnitPrototype unit) {
			bool isSettler = unit.actions.Contains(UnitAction.BuildCity);
			bool isWorker = unit.isWorker;
			bool atWar = IsInAnyWar(player, EngineStorage.gameData.players);
			bool cityGuarded = city.location.unitsOnTile.Any(u => u.owner == player && !u.IsLoaded() && u.CanDefendOnLand());
			var plan = player.campaign;
			bool preparing = !atWar && plan is { Launched: false } && plan.Muster == city.id;
			bool hasUnescortedSettler = HasUnescortedSettler(city);
			if (!unit.requiresSupport) {
				stats.projectedSupport = stats.budget.unitSupport;
				stats.crowdsOutResearch = false;
			}
			int unitSupportCost = stats.projectedSupport;

			float attackWeight = atWar ? 15 : 10;
			float defenseWeight = atWar ? 15 : 10;
			float populationWeight = 10;
			float populationCostPenalty = populationWeight * unit.populationCost;
			float noTradeAccessBoost = 10;
			float cruiseMissileBoost = 12;
			float nukeCarrierBoost = 10;

			float score = 0;

			////////////////////////////////////////////////////////////////////
			///
			/// Raw score adjustments based on unit stats.
			///

			// Weight the unit's attack and defense score by comparing it to the
			// best stat available.
			score += unit.attack / Math.Max(1, stats.bestAttack) * attackWeight;
			score += unit.defense / Math.Max(1, stats.bestDefense) * defenseWeight;

			if (!player.isHuman && unit.IsAirUnit() && !unit.nuclearWeapon && !unit.cruiseMissile) {
				// Air defense is a separate job from city defense. Dual-role
				// fighters fly interception missions, so never count them twice.
				if (!cityGuarded || hasUnescortedSettler)
					return int.MinValue;
				bool mobilizing = atWar || plan != null;
				if (ModernizationAI.Fighter(unit)) {
					int target = Math.Max(1, (player.cities.Count + (mobilizing ? 1 : 3)) / (mobilizing ? 2 : 4));
					if (mobilizing)
						target += CountOwnedOrInProduction(player, city, u => u.canCarryAircraft);
					if (CountOwnedOrInProduction(player, city, ModernizationAI.Fighter) >= target)
						return int.MinValue;
					score += (mobilizing ? 44 : 28) + Math.Min(8, unit.operationalRange);
				} else if (ModernizationAI.Bomber(unit)) {
					if (!mobilizing || CountOwnedOrInProduction(player, city, ModernizationAI.Bomber) >= Math.Min(12, player.cities.Count))
						return int.MinValue;
					score += 40 + Math.Min(20, unit.bombard + unit.operationalRange);
				} else if (unit.actions.Contains(UnitAction.Airdrop)) {
					// A helicopter carries raiders (see AirTransportAI).
					if (!atWar || CountOwnedOrInProduction(player, city, AirTransportAI.Raider) > player.cities.Count / 8)
						return int.MinValue;
					score += 30;
				}
			}

			if (!player.isHuman && atWar && cityGuarded && unit.IsLandUnit() && unit.airDefense > 0
					&& !city.location.unitsOnTile.Any(u => u.owner == player && !u.IsLoaded() && u.unitType.airDefense > 0)
					&& ModernizationAI.AirThreat(player, city.location) > 0)
				score += 40 + Math.Min(10, unit.airDefense);

			// A few paratroopers, where they can take off.
			if (!player.isHuman && atWar && cityGuarded && unit.IsLandUnit() && AirTransportAI.Raider(unit) && MapUnit.HasAirport(city)
					&& CountOwnedOrInProduction(player, city, AirTransportAI.Raider) <= player.cities.Count / 8)
				score += 14;

			if (!player.isHuman && player.EraIndex() >= 2 && unit.IsLandUnit() && unit.defense > 0) {
				if (unit.defense == stats.bestDefense && !cityGuarded)
					score += 45;
				if (cityGuarded && (atWar || preparing) && ModernizationAI.MobileAssault(unit)
						&& CountOwnedOrInProduction(player, city, ModernizationAI.MobileAssault) < 2 * player.cities.Count)
					score += 18 + Math.Min(6, unit.movement);
			}

			bool reinforce = atWar && cityGuarded && plan is { Launched: true, Overseas: true }
				&& plan.Muster == city.id && city.location.unitsOnTile.Count(u => u.owner == player
					&& !u.IsLoaded() && u.CanAttack() && u.IsLandUnit() && u.flagOrigin == null) < 4;
			if ((preparing || reinforce) && unit.IsLandUnit() && unit.attack > 0 && unit.attack >= unit.defense
				&& !unit.isWorker && !unit.isSettler && !unit.isKing && !unit.isLeader
				&& (!plan.Overseas || unit.actions.Contains(UnitAction.Load))) {
				score += 16;
			}

			if (cityGuarded && !isSettler && !isWorker && unit != stats.expeditionOrder && !hasUnescortedSettler) {
				if (stats.victory.Aim == VictoryAim.Military && unit.IsLandUnit()
						&& unit.attack == stats.bestAttack && unit.attack >= unit.defense)
					score += 14;
				if (stats.victory.ProtectLead && !atWar && !stats.needsReinforcements)
					score -= 20;
			}

			// Dedicated artillery has no melee stats. Budget one gun per four
			// land units up to eight, including orders in other cities.
			if (LandWarAI.IsArtillery(unit)) {
				int troops = player.units.Count(u => u.CanDefendOnLand() && !u.IsLoaded() && !u.unitType.isKing);
				int guns = CountOwnedOrInProduction(player, city, LandWarAI.IsArtillery);
				if (!cityGuarded || guns >= Math.Min(8, troops / 4)) {
					return int.MinValue;
				}
				// Build the first battery at the embarkation port while the
				// army gathers. Waiting for war can miss the only crossing.
				bool siege = guns == 0 && !player.isHuman && plan is { Overseas: true }
					&& plan.Muster == city.id && (preparing || atWar)
					&& EngineStorage.gameData.GetPlayer(plan.Enemy)?.cities.Find(c => c.id == plan.Objective) is City goal
					&& ScenarioAI.RelicObjective(player, goal.location)
					&& player.units.Any(s => s.Capacity() >= 4 && NavalWarAI.CanCarry(s.unitType, unit));
				if (!atWar && !siege) return int.MinValue;
				score += (siege ? 58 : 24) + Math.Min(6, unit.bombard);
			}

			// Penalize more expensive units.
			int turns = city.TurnsToProduce(unit);
			// A small island may have only one productive port. Keep a viable
			// crossing competitive with cheap defenders even there.
			score -= unit == stats.expeditionOrder && turns != int.MaxValue ? Math.Min(turns, 25) : turns;

			// Penalize units that consume population.
			score -= populationCostPenalty;

			// An army the civilization can't support would only wait in the
			// city with its shields.
			if (unit.isArmy && !MapUnit.CanSupportAnotherArmy(player)) {
				return int.MinValue;
			}

			////////////////////////////////////////////////////////////////////
			///
			/// Missiles (our own weights; the AI of Civ3 builds a nuke or two
			/// once it may).
			///

			if (unit.nuclearWeapon || unit.cruiseMissile) {
				if (!WantsMissile(player, city, unit, atWar)) {
					return int.MinValue;
				}
				if (unit.nuclearWeapon && !player.isHuman) {
					var game = EngineStorage.gameData;
					if (!cityGuarded || hasUnescortedSettler || stats.victory.ProtectLead
							|| turns >= (game.timeOptions?.turnLimit ?? 540) - game.turn)
						return int.MinValue;
					// Prefer a strategic reserve that does not require a separate submarine.
					bool first = CountOwnedOrInProduction(player, city, u => u.nuclearWeapon) == 0;
					score += (first ? 80 : 40) + (unit.icbm ? 18 : 0);
				} else {
					score += unit.nuclearWeapon ? 25 : cruiseMissileBoost;
				}
			}

			////////////////////////////////////////////////////////////////////
			///
			/// Naval units
			///

			if (unit.canCarryTacticalMissiles) {
				if (!WantsNukeCarrier(player, city, atWar)) {
					return int.MinValue;
				}
				score += nukeCarrierBoost;
			} else if (unit.canCarryAircraft) {
				// Don't let a slow outpost reserve the only hull for the whole war.
				var game = EngineStorage.gameData;
				if (!cityGuarded || hasUnescortedSettler || turns > 30 || turns >= (game.timeOptions?.turnLimit ?? 540) - game.turn
						|| !WantsCarrier(player, city, atWar) || !NavalWarAI.CanDeployCarrier(city, unit)) {
					return int.MinValue;
				}
				score += 85;
			} else if (unit.categories.Contains("Sea")) {
				// Don't bother building naval units unless we border the ocean.
				// This does mean that inland seas are excluded.
				if (!city.location.NeighborsOcean()) {
					return int.MinValue;
				}

				// Prefer a first detector when filling an existing fleet order.
				// This doesn't increase the fleet cap or require sight of an enemy sub.
				if (atWar && unit.detectInvisible && NavalWarAI.Warship(unit)
						&& CountOwnedOrInProduction(player, city, u => u.IsSeaUnit() && u.detectInvisible) == 0) {
					score += 12;
				}

				if (preparing && plan.Overseas && cityGuarded && NavalWarAI.Transport(unit)
					&& !city.location.unitsOnTile.Any(u => u.owner == player && NavalWarAI.Transport(u.unitType))
					&& EngineStorage.gameData.GetPlayer(plan.Enemy)?.cities.Find(c => c.id == plan.Objective) is City target
					&& NavalWarAI.CanInvade(city, target.location, unit)) {
					score += 38;
				} else if (cityGuarded && (atWar || (preparing && plan.Overseas))
						&& FirstEscort(player, city, unit, stats.canBuildWarship)) {
					score += CountOwnedOrInProduction(player, city, u => u.canCarryAircraft) > 0 ? 65 : 32;
				} else if (unit == stats.expeditionOrder) {
					score += 40;
				} else if (atWar && cityGuarded && WantsShip(player, city, unit)) {
					score += NavalWarAI.Transport(unit) ? 20 : 10;
				} else {
					// Chart the coast before an overseas target is known. Scoring a
					// candidate must not reserve an exploration destination.
					int ships = CountOwnedOrInProduction(player, city, u => u.IsSeaUnit());
					if (!cityGuarded || ships >= 2 || !unit.actions.Contains(UnitAction.Explore)) {
						return int.MinValue;
					}
					var scout = unit.GetInstance(ID.None(unit.name), unit, player, location: city.location);
					if (!player.tileKnowledge.borderTiles.Any(t => Tile.IsTileValid(t) && t.IsWater()
						&& !scout.RisksSinkingAt(t) && city.location.neighbors.Values.Any(n =>
							Tile.IsTileValid(n) && n.IsWater() && n.continent == t.continent))) {
						return int.MinValue;
					}
					if (ships == 0) {
						score += 23;
					}
				}
			}

			////////////////////////////////////////////////////////////////////
			///
			/// Adjustments based on the city situation.
			///

			// Prioritize defending the city if it is unguarded.
			if (!cityGuarded && unit.defense == 0) {
				return int.MinValue;
			}

			// Prioritize building settler escorts if we don't have one.
			if (hasUnescortedSettler && unit.defense == 0) {
				return int.MinValue;
			}

			// Slow routine recruitment before it consumes the research
			// budget. Preserve first defenders, escorts and overseas expansion.
			if (cityGuarded && !hasUnescortedSettler && !isSettler && !isWorker && unit != stats.expeditionOrder) {
				// War can justify a larger army, but don't keep training
				// ordinary reinforcements at the expense of half the budget.
				if (stats.Overextended(unitSupportCost) && plan?.Muster != city.id)
					score -= 35;
				else if (stats.HighSupport)
					score -= atWar || preparing ? 15 : 30;
				else if (!atWar && !stats.inExpansionPhase)
					score -= unitSupportCost / 2;
			}

			////////////////////////////////////////////////////////////////////
			///
			/// Adjustments for settlers and workers.
			///

			// Don't built a worker or settler if we don't have enough population.
			if (CityIsTooSmall(city, unit)) {
				return int.MinValue;
			}

			if (unit == stats.expeditionOrder && !unit.IsSeaUnit()) {
				return score + populationCostPenalty + 50;
			}

			if (!stats.needsReinforcements && !atWar && !hasUnescortedSettler && cityGuarded
					&& GarrisonAI.Redundant(city, unit))
				return -2000; // Behind wealth, but still legal in scenarios without it.

			if (isSettler) {
				// Don't build settlers if we don't have anywhere to go or if we
				// already have enough settlers under construction to fill all
				// the spots.
				if (!player.isHuman
						? !SettlementAI.CanExpand(city, unit, stats.numberOfReachableOpenCitySpots)
						: stats.numberOfReachableOpenCitySpots <= SettlersUnderConstruction(player)) {
					return int.MinValue;
				}

				// If there are more open spots than we have cities we are still
				// aggressively expanding. Negate the population penalty, and
				// weight settlers more heavily if there are way more open spots.
				if (stats.numberOfReachableOpenCitySpots > player.cities.Count) {
					score += populationCostPenalty * Math.Min(3.0f, stats.numberOfReachableOpenCitySpots / player.cities.Count);
				}

				if (stats.role == CityRole.Growth)
					score += city.HasGranary() ? 18 : 10;

				// Slightly penalize going over the optimal number of cities.
				if (player.cities.Count > EngineStorage.gameData.map.optimalNumberOfCities) {
					score *= 2.0f / 3.0f;
				}
			}

			bool? localShortage = null;
			if (isWorker) {
				if (!player.isHuman && unit.IsLandUnit() && !isSettler) {
					var demand = WorkerAI.LocalDemand(city, unit);
					if (!demand.needed) return -2000;
					localShortage = demand.essential;
				}
				// The planner already checked capacity on this continent.
				int numUnworkedTiles = NumUnworkedTiles(city);
				if (numUnworkedTiles > 0 && (localShortage.HasValue || player.units.Count(x => x.unitType.isWorker) < player.cities.Count * 1.5f)) {
					score += populationCostPenalty * Math.Min(3.0f, 1 + numUnworkedTiles);
				}

				// If we have a few cities but don't have trade access to the
				// capital, boost the odds of a worker.
				if (!EngineStorage.gameData.GetTradeNetwork().ConnectedToCapital(player, city) && player.cities.Count > 4) {
					score += noTradeAccessBoost;
				}
			}

			// The campaign and worker bonuses can outweigh the normal
			// upkeep penalty. Prefer wealth or a useful building to another
			// paid recruit, but keep the first garrison, relief and expansion.
			if (!player.isHuman && cityGuarded && stats.RecruitmentStrainsBudget && !isSettler
					&& unit != stats.expeditionOrder && !player.government.transitionType) {
				bool defender = unit.IsLandUnit() && unit.defense > 0;
				bool essentialWorker = localShortage ?? (isWorker && CountOwnedOrInProduction(player, city, u => u.isWorker) < player.cities.Count);
				if (!(defender && stats.needsReinforcements) && !essentialWorker && !(defender && hasUnescortedSettler))
					score = Math.Min(score, -1);
			}

			if (stats.needsReinforcements && unit.IsLandUnit() && unit.defense > 0
					&& !isSettler && !isWorker && !unit.isKing && !unit.isLeader && turns != int.MaxValue) {
				// For an exposed town a defender ready next turn matters
				// more than a stronger unit still several turns away.
				int urgency = cityGuarded ? 100 : 150 - 4 * Math.Min(10, turns);
				score = Math.Max(score, urgency + unit.defense);
			}
			return score;
		}

		// A town with at most one guard facing visible attackers should not be left
		// waiting for a long civilian project, even in a rich empire.
		internal static bool NeedsRelief(City city) {
			var player = city.owner;
			return city.location.unitsOnTile.Count(u => u.owner == player && !u.IsLoaded() && u.CanDefendOnLand()) <= 1
				&& city.location.GetTilesWithinRankDistance(2)
					.Where(t => player.tileKnowledge.isActiveTile(t))
					.Any(t => t.continent == city.location.continent && t.UnitsVisibleTo(player).Any(u => u.owner != player && AtWar(player, u.owner)
						&& u.IsLandUnit() && !u.IsLoaded() && u.CanAttack()));
		}

		// Infer competition from known advances, never a rival's queue or
		// shield box. A close race rewards speed, not a long speculative build.
		internal static int WonderBid(City city, Building wonder, GameData game, bool? needsRelief = null) {
			var player = city.owner;
			if (city.isInCivilDisorder || city.ResisterCount() > 0 || city.FoodGrowthPerTurn() < 0
					|| city.id == player.campaign?.Muster || HasUnescortedSettler(city)
					|| !city.location.unitsOnTile.Any(u => u.owner == player && !u.IsLoaded() && u.CanDefendOnLand())
					|| (needsRelief ?? NeedsRelief(city)) || !VictoryPlan.TimelyProject(city, wonder, game))
				return int.MinValue;

			int turns = city.TurnsToProduce(wonder);
			int committed = player.cities.Count(c => c != city && c.itemBeingProduced is Building b && b.IsGreatWonder());
			if (turns > 5 && committed >= Math.Max(1, player.cities.Count / 4))
				return int.MinValue;

			bool contested = game.GetKnownRivals(player).Any(r => r.isIncludedInGame && r.HasTech(wonder.requiredTech?.id));
			int urgency = !contested ? 0 : turns <= 15 ? 16 : turns <= 30 ? 6 : -15;
			int benefit = wonder.greatWonderProperties.buildingGainedInEveryCity != null
				? Math.Min(24, player.cities.Count * 3) : 0;
			return 12 + urgency + benefit;
		}

		private static float ScoreBuilding(ProducibleStats stats, City city, Player player, Building building) {
			// A routine local build choice must not move the empire's capital.
			if (building.isCenterOfEmpire && player.cities.Any(c => c.IsCapital()))
				return int.MinValue;
			if (Forbidden(player, building)) {
				return int.MinValue;
			}
			if (!player.isHuman && stats.victory.Aim == VictoryAim.Space) {
				if (VictoryPlan.Apollo(building) && !VictoryPlan.TimelyProject(city, building, EngineStorage.gameData))
					return int.MinValue;
				if (building.spaceshipPart != null && !VictoryPlan.CanFinishPart(city, building, EngineStorage.gameData))
					return int.MinValue;
			}
			bool atWar = IsInAnyWar(player, EngineStorage.gameData.players);
			float pollutionPointWeight = 10;

			float score = 0;

			if (!player.isHuman && building.allowsWaterTrade && !stats.needsReinforcements)
				score += NavalWarAI.HarborBonus(city, building, EngineStorage.gameData)
					+ NavalWarAI.HarborFoodBonus(city, building);

			if (!player.isHuman && building.IsGreatWonder() && !ModernizationAI.OpensNuclearProgram(building)
					&& !VictoryPlan.Apollo(building)) {
				int bid = WonderBid(city, building, EngineStorage.gameData, stats.needsReinforcements);
				if (bid == int.MinValue) return int.MinValue;
				score += bid;
			}

			if (!player.isHuman && ModernizationAI.OpensNuclearProgram(building)) {
				if (!atWar || stats.victory.ProtectLead || stats.RecruitmentStrainsBudget
						|| !city.location.unitsOnTile.Any(u => u.owner == player && !u.IsLoaded() && u.CanDefendOnLand())
						|| !ModernizationAI.CanUseNuclearProgram(city, building, EngineStorage.gameData))
					return int.MinValue;
				score += 85;
			}

			// Marketplaces should be prioritized in cities with high population
			// that have a decent number of luxuries. Otherwise they don't do
			// much.
			if (building.increasesLuxuryTrade) {
				int types = city.GetLuxuries(EngineStorage.gameData).Count;
				// Long-term trade preference. The emergency bonus below
				// separately checks the actual gain from this market.
				score += Math.Max(city.residents.Count - types, 0) * (types / 2);
			}

			// A capped town may have reassigned its surplus to shields.
			// Allow a balanced food budget to unlock further growth.
			if (building.allowsCitySize2 || building.allowsCitySize3 || building.doublesCityGrowthRate) {
				bool canGrow = city.CanGrowPopulationBy(1, EngineStorage.gameData);
				int surplus = city.FoodGrowthPerTurn();
				if (!canGrow && surplus >= 0) {
					if (building.allowsCitySize2 && city.residents.Count == player.rules.MaximumLevel1CitySize)
						score += 50;
					if (building.allowsCitySize3 && city.residents.Count == player.rules.MaximumLevel2CitySize)
						score += 70;
				}
				if (building.doublesCityGrowthRate && canGrow && surplus > 0 && !city.HasGranary()) {
					int room = city.residents.Count < player.rules.MaximumLevel1CitySize
						? player.rules.MaximumLevel1CitySize - city.residents.Count
						: player.rules.MaximumLevel2CitySize - city.residents.Count;
					score += Math.Clamp(room, 0, 4) * 7;
					if (stats.role == CityRole.Growth && stats.numberOfReachableOpenCitySpots > 0)
						score += 15;
				}
			}

			// Mass Transit and Recycling Centers are worth it where the city
			// pollutes (our weight).
			if (building.removesPopulationPollution || building.reducesBuildingPollution) {
				score += CityPollution.PointsSavedBy(city, building) * pollutionPointWeight;
			}

			// A town that is at war might consider building walls, otherwise it
			// probably shouldn't.
			if (building.providesWalls) {
				score += atWar ? 20 : 8;
			}

			// Boost buildings that help with happiness if we have some unhappy
			// citizens in the city or if we have a decently large value on the
			// luxury slider.
			if (building.contentFacesInCity > 0) {
				int unhappyCount = 0;
				int entertainerCount = 0;
				foreach (CityResident cr in city.residents) {
					if (cr.mood == CityResident.Mood.Unhappy) { ++unhappyCount; }
					if (cr.citizenType.Luxuries > 0) { ++entertainerCount; }
				}

				if (unhappyCount > 0 || (player.luxuryRate > 3 && city.residents.Count > 4)) {
					score += Math.Min(unhappyCount, building.contentFacesInCity) * 10;
					score += Math.Min(entertainerCount, building.contentFacesInCity) * 10;
				}
			}

			// Growth precedes construction. Only grant an emergency bonus
			// if the town can eat through the last turn of construction.
			if (!stats.needsReinforcements && !building.IsGreatWonder() && !building.isSmallWonder
					&& (building.contentFacesInCity > 0 || building.increasesLuxuryTrade)
					&& city.RecentlyConquered(EngineStorage.gameData)) {
				int deficit = -city.FoodGrowthPerTurn();
				if (deficit > 0 && city.TurnsToProduce(building) <= city.foodStored / deficit
						&& CityTileAssignmentAI.RestoresHarvest(city, EngineStorage.gameData, building))
					score += 40;
			}

			// Boost buildings that provide culture, especially if could claim
			// additional tiles by expanding our borders, or if we are next to
			// an enemy city.
			if (building.culturePerTurn > 0) {
				int unclaimedTilesInOuterRing = 0;
				int enemyTilesInOuterRing = 0;
				foreach (Tile t in city.location.GetTilesWithinRankDistance(2)) {
					if (t.OwningPlayer() == null) {
						++unclaimedTilesInOuterRing;
					} else if (t.OwningPlayer() != city.owner) {
						++enemyTilesInOuterRing;
					}
				}

				if (city.GetCulturePerTurn() == 0) {
					score += building.culturePerTurn * (unclaimedTilesInOuterRing + enemyTilesInOuterRing * 3);
				} else {
					score += building.culturePerTurn * (unclaimedTilesInOuterRing + enemyTilesInOuterRing * 3) / 2.0f;
				}
			}

			// Prioritize barracks in larger cities, and especially if we are at
			// war.
			if (building.providesVeteranGroundUnits) {
				score += (city.residents.Count / 5) * (atWar ? 3 : 1);
				if (stats.role == CityRole.Production && (atWar || player.campaign != null))
					score += Math.Min(30, 3 * city.CurrentProductionYield().useful);
			}

			if (!stats.needsReinforcements)
				score += ScenarioAI.BuildingBonus(EngineStorage.gameData, city, building);
			score += stats.victory.BuildingBonus(city, building);
			score += CultureScore(city, player, building);
			score += SpaceRaceScore(player, building);

			// Penalize more expensive buildings.
			score -= city.TurnsToProduce(building) / (stats.inExpansionPhase ? 1 : 2);

			// Value what this city actually gains at current tax and science
			// rates, after corruption and rounding, less the local upkeep.
			var (taxes, science, shields) = city.ExtraOutput(building);
			int upkeep = city.AdditionalMaintenance(building);
			score += ModernizationAI.Industry(city, building, shields, EngineStorage.gameData);
			if (!player.isHuman && atWar && building.airPower > 0 && ModernizationAI.AirThreat(player, city.location) > 0)
				score += city.IsCapital() ? 55 : 40;
			if (!player.isHuman && building.providesVeteranAirUnits && player.EraIndex() >= 2
					&& city.CurrentProductionYield().useful >= 6 && !stats.RecruitmentStrainsBudget)
				score += atWar ? 32 : 18;
			score += 9 * (taxes + science + shields) - 4 * upkeep;
			// Value savings in the rest of the empire once, without the
			// host's specialization bonus or an unlimited large-map bonus.
			if (building.AffectsEmpireCorruption() || building.GrantsProduction()) {
				const int maxSavings = 10;
				var gains = city.ExtraOutputElsewhere(building, maxSavings);
				score += 9 * Math.Min(maxSavings, gains.taxes + gains.science + gains.shields);
			}
			score += 5 * (stats.role switch {
				CityRole.Production => shields,
				CityRole.Trade => taxes,
				CityRole.Research => science,
				_ => 0
			});
			// Don't reward an idle courthouse just because we're at peace.
			if (building.reducesCorruption && taxes + science + shields == 0 && score <= 0)
				return score - 1;

			// Boost buildings a bit if we aren't at war and aren't expanding.
			if (!stats.inExpansionPhase && !atWar) {
				score += 20;
			}

			// Penalize buildings if economy is weak
			if (stats.budget.Netflows() < 0 || stats.Overextended(stats.budget.unitSupport)) {
				score -= 10 * Math.Max(0, upkeep - taxes);
			}

			return score;
		}

		// The civilization governor of the editor: "No Wonders: The AI will
		// never build Wonders in any of its cities", and the same for Small
		// Wonders.
		internal static bool Forbidden(Player player, Building building) {
			Civilization civ = player.civilization;
			if (civ == null) {
				return false;
			}
			return (civ.noWonders && building.greatWonderProperties != null)
				|| (civ.noSmallWonders && building.isSmallWonder);
		}

		// Culture for its own sake, besides the borders it pushes out (our
		// weights): it guards against culture flips and leads to the cultural
		// victory. A civilization the editor tells to build culture often
		// values it twice as much, one told never to build it not at all.
		// With the cultural victory in play, a side leading in culture or
		// halfway to the goal wants more of it, and its most cultured city
		// even more once it is a quarter of the way to the one-city win.
		public const float CulturePointWeight = 2;

		internal static float CultureScore(City city, Player player, Building building) {
			if (building.culturePerTurn <= 0 || player.civilization?.cultureNever == true) {
				return 0;
			}
			float weight = CulturePointWeight * (player.civilization?.cultureOften == true ? 2 : 1);

			GameData gameData = EngineStorage.gameData;
			CulturalVictory cultural = gameData.victories?.OfType<CulturalVictory>().FirstOrDefault();
			if (cultural != null) {
				VictoryStatus status = cultural.Evaluate(player, gameData);
				if (status.CivCulture > 0 && status.CivCulture >= status.StrongestRivalCulture) {
					weight *= 1.5f;
				}
				if (status.CivCultureNeeded > 0 && status.CivCulture * 2L >= status.CivCultureNeeded) {
					weight *= 1.5f;
				}
				bool mostCultured = player.cities.All(c => c.GetCulture() <= city.GetCulture());
				if (mostCultured && status.CityCultureNeeded > 0 && city.GetCulture() * 4L >= status.CityCultureNeeded) {
					weight *= 1.5f;
				}
			}
			return building.culturePerTurn * weight;
		}

		// The space race (our weights): the Apollo Program opens it, and each
		// part brings the launch closer, the more so the more parts are
		// already on the launch pad. The penalty for slow production steers
		// the parts to the most productive cities.
		internal static float SpaceRaceScore(Player player, Building building) {
			GameData gameData = EngineStorage.gameData;
			if (!SpaceRace.Enabled(gameData)) {
				return 0;
			}
			if (building.HasWonderFlag(SaveBuilding.WonderFlag.BuildSpaceshipParts)) {
				return 40;
			}
			if (building.spaceshipPart != null) {
				return 40 + 6 * SpaceRace.PartsBuilt(player, gameData);
			}
			return 0;
		}

		private static ProducibleStats CalculateStats(City city, List<IProducible> options, SettlerLocationAI.WaitingSettlers sites = null) {
			// Each city competes for the same free slots. Count active orders
			// elsewhere and one candidate here, never the order it replaces.
			var player = city.owner;
			int recruits = 1 + CountInProduction(player, city, u => u.requiresSupport);
			ProducibleStats stats = new() {
				role = DomesticAI.RoleFor(city),
				victory = VictoryPlan.Evaluate(player, EngineStorage.gameData),
				projectedSupport = player.TotalUnitsAllowedUnitsAndSupportCostRaw(player.government, recruits).Item3,
				numberOfReachableOpenCitySpots = NumberOfReachableOpenCitySpots(city, sites),
				budget = city.owner.AggregateFlows(),
			};
			// Beakers from libraries and scientists cannot pay for troops.
			// Check real tax receipts with a modest research allocation,
			// leaving more room for military spending in wartime.
			if (!player.isHuman && player.currentlyResearchedTech != null && !player.government.transitionType
					&& stats.projectedSupport > stats.budget.unitSupport) {
				var game = EngineStorage.gameData;
				bool emergency = IsInAnyWar(player, game.players) && !DomesticAI.ProlongedWar(player, game);
				int rate = Math.Min(Math.Min(player.maxScienceRate, 10 - player.luxuryRate), emergency ? 1 : 3);
				int taxes = player.cities.Sum(c => c.TaxesAtScienceRate(rate));
				stats.crowdsOutResearch = taxes + stats.budget.fromOtherCivs < stats.projectedSupport
					+ stats.budget.maintenance + stats.budget.toOtherCivs;
			}
			stats.needsReinforcements = !player.isHuman && NeedsRelief(city);
			if (ConsiderExpedition(city, stats.numberOfReachableOpenCitySpots)) {
				stats.expeditionOrder = NavalWarAI.ExpeditionOrder(city, options.OfType<UnitPrototype>());
			}
			stats.inExpansionPhase = city.owner.cities.Count < 5 || stats.numberOfReachableOpenCitySpots > city.owner.cities.Count * 2;

			foreach (IProducible option in options) {
				if (option is UnitPrototype unit) {
					stats.canBuildWarship |= NavalWarAI.Warship(unit) && !unit.immobile;
					stats.bestAttack = Math.Max(stats.bestAttack, unit.attack);
					stats.bestDefense = Math.Max(stats.bestDefense, unit.defense);
				}
			}

			return stats;
		}

		private static bool HasUnescortedSettler(City city) {
			foreach (MapUnit u in city.location.unitsOnTile) {
				if (u.currentAI is SettlerAI settlerAi && settlerAi.data.escort == null) {
					return true;
				}
			}
			return false;
		}

		// Do not let a few scattered sites on a crowded home island block expansion indefinitely.
		internal static bool ConsiderExpedition(City city, int? openSpots = null) =>
			(openSpots ?? NumberOfReachableOpenCitySpots(city)) <= 2 * city.owner.cities.Count;

		internal static int NumberOfReachableOpenCitySpots(City city, SettlerLocationAI.WaitingSettlers sites = null) {
			int result = 0;

			// Note: GetScoredSettlerCandidates already excludes tiles with
			// settlers moving towards them.
			Dictionary<Tile, float> scoredLocations = sites?.Available(city.location).ToDictionary()
				?? SettlerLocationAI.GetScoredSettlerCandidates(city.location, city.owner);
			bool useAiPlanning = sites != null || !city.owner.isHuman;
			List<KeyValuePair<Tile, float>> orderedScores = scoredLocations.OrderByDescending(t => t.Value).ToList();

			foreach ((Tile tile, float score) in orderedScores) {
				if (scoredLocations.ContainsKey(tile) && (!useAiPlanning || tile.OwningPlayer() == null || tile.OwningPlayer() == city.owner)) {
					++result;

					// Remove all the spots that would become invalid locations
					// if we built this city.
					foreach (Tile n in tile.neighbors.Values) {
						scoredLocations.Remove(n);
						// The site picker rejects both rings surrounding a city.
						if (useAiPlanning && Tile.IsTileValid(n))
							foreach (Tile outer in n.neighbors.Values)
								scoredLocations.Remove(outer);
					}
				}
			}

			return result;
		}

		private static int SettlersUnderConstruction(Player player) {
			int result = 0;
			foreach (City c in player.cities) {
				if (c.itemBeingProduced is UnitPrototype unit && unit.actions.Contains(UnitAction.BuildCity)) {
					++result;
				}
			}
			return result;
		}

		private static bool CityIsTooSmall(City city, UnitPrototype unit) {
			if (unit.populationCost < city.residents.Count) {
				return false;
			}

			// If we would grow before the city finishes producing the unit, we
			// can build the unit.
			if (unit.populationCost == city.residents.Count) {
				int growth = city.TurnsUntilGrowth();
				return growth <= 0 || growth == int.MaxValue || city.TurnsToProduce(unit) < growth;
			}

			return true;
		}

		private static int NumUnworkedTiles(City city) {
			int result = 0;
			foreach (CityResident cr in city.residents) {
				if (cr.tileWorked != Tile.NONE && !cr.tileWorked.overlays.HasBeenImproved()) {
					++result;
				}
			}
			return result;
		}
	}
}
