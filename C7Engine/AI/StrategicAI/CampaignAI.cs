using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using C7Engine.Pathing;
using C7Engine.AI.UnitAI;
using C7GameData;
using Serilog;
using static C7GameData.PlayerRelationship;

namespace C7Engine.AI.StrategicAI;

// A campaign names one enemy, one city and the friendly city from which to
// attack. Choices are periodic, but the decision to go to war is checked every turn.
internal static class CampaignAI {
	private const int PreparationLimit = 15;
	private const int ObjectiveLimit = 20;
	private const int RecruitRadius = 8;
	private const int ExpeditionRadius = 80;
	private const int ExpeditionPreparation = PreparationLimit * 2;

	private static bool HasRelic(Player us, GameData game) =>
		game.victoryConditions?.ReverseCaptureTheFlag == true
		&& us.units.Any(u => u.flagOrigin != null && !u.unitType.isFlag);

	// Roll once per peaceful turn. A mobilization already in progress,
	// a locked war or a relic mission keeps its own review schedule.
	internal static void OnTurn(Player us, GameData game) {
		if (us.campaign != null || HasRelic(us, game) || IsInAnyWar(us, game.players)) {
			Review(us, game);
			return;
		}
		if (!CanCampaign(us, game) || !game.GetKnownRivals(us).Any(p => CanTarget(us, p, game))) return;
		var ranks = PeaceTalks.PowerRanks(game);
		if (ranks.TryGetValue(us, out int rank) && WarPlanning.ConsidersWar(us, game, rank, GameData.rng))
			Review(us, game, ranks);
	}

	internal static void Review(Player us, GameData game, IReadOnlyDictionary<Player, int> ranks = null) {
		if (us.isHuman || us.isBarbarians || us.defeated || !us.isIncludedInGame) {
			return;
		}
		CampaignPlan plan = us.campaign;
		int aggression = Attitude.AggressionModifier(us, game);
		// New maps can open a short-lived opportunity well before the
		// next general review. Keep existing commitments intact.
		bool relicReview = plan == null && ranks == null && us.turnsUntilPriorityReevaluation > 0;
		// A normal priority cycle can be longer than the entire siege.
		bool checkAllies = plan == null && (!relicReview || game.turn % 4 == 0)
			&& us.playerRelationships.Values.Any(r => r.multiTurnDeals.Any(d => d.dealSubType == DealSubType.MilitaryAlliance));
		bool onlyAllies = relicReview && (game.turn % 5 != 0 || !HasRelic(us, game));
		if (onlyAllies && !checkAllies) return;
		var victory = VictoryPlan.Evaluate(us, game);
		// Avoid opening a new front near a launch or a cultural victory.
		// Existing wars continue to receive normal combat orders.
		if (victory.ProtectLead && plan?.Launched != true) {
			us.campaign = null;
			return;
		}
		if (plan != null) {
			Player enemy = game.GetPlayer(plan.Enemy);
			City target = enemy?.cities.Find(c => c.id == plan.Objective);
			City muster = us.cities.Find(c => c.id == plan.Muster);
			if (target == null && plan.Launched && muster != null && enemy != null
				&& AtWar(us, enemy) && us.cities.Find(c => c.id == plan.Objective) is City captured) {
				// Secure the shrine and free transports for the delivery before
				// looking for a second conquest.
				us.campaign = ScenarioAI.RelicObjective(us, captured.location)
					? null : AdvanceFrom(us, enemy, captured, plan, game.turn);
				return;
			}
			if (plan.ConsolidatingSince != null || target == null || muster == null || !us.tileKnowledge.isTileKnown(target.location)) {
				us.campaign = null;
				return;
			}
			if (plan.Launched) {
				// A stalled attack must eventually give way to nearer, weaker targets.
				// Releasing the objective leaves the ordinary wartime orders in charge.
				int deadline = ObjectiveLimit;
				if (ScenarioAI.RelicObjective(us, target.location) || ScenarioAI.ScoresForHolding(target.location)) {
					int distance = muster.location.DistanceTo(target.location);
					deadline += Math.Max(0, distance / (plan.Overseas ? 2 : 1) - LandWarAI.OffensiveRadius);
				}
				// Give a late landing time for a return trip. Additional
				// landings must not keep renewing the campaign indefinitely.
				bool reinforcing = plan.FirstLandingTurn is int landed && (game.turn - landed < ObjectiveLimit
					|| SupportingSiege(us, plan, target.location, game.turn));
				if (!TryGetRelationship(us, enemy, out var war) || !war.AtWar()
					|| (!reinforcing && game.turn - (plan.ObjectiveTurn ?? war.warStartTurn) >= deadline)) {
					game.scenarioTrace?.Invoke(us, $"campaign-end/{target.name}/{(war?.AtWar() == true ? "deadline" : "peace")}");
					us.campaign = null;
				} else if (plan.Overseas && (ScenarioAI.RelicObjective(us, target.location)
						|| ScenarioAI.ScoresForHolding(target.location))) {
					// Replace a lost lift only when there is another wave to send.
					// Loaded ships on their way out still count towards capacity.
					var guard = Guard(muster.location, us);
					if (guard != null && muster.location.unitsOnTile.Count(u => u != guard && u.owner == us
							&& AssaultUnit(u) && u.IsLoadable() && !u.IsArmy()) >= 2
							&& !NavalWarAI.HasLift(muster, target.location, deadline))
						OrderTransport(muster, target.location);
				}
				return;
			}
			bool expedition = ScenarioAI.RelicObjective(us, target.location);
			int limit = expedition ? ExpeditionPreparation : PreparationLimit;
			if (!CanCampaign(us, game) || !CanTarget(us, enemy, game) || game.turn - plan.Started > limit) {
				if (expedition) game.scenarioTrace?.Invoke(us, game.turn - plan.Started > limit
					? $"muster-timeout/{target.name}" : $"diplomacy-changed/{target.name}");
				us.campaign = null;
				return;
			}
			double odds = Odds(us, enemy, game);
			if (odds < 0.85) {
				if (expedition) game.scenarioTrace?.Invoke(us, $"outmatched/{target.name}");
				us.campaign = null;
				return;
			}
			if (game.turn - plan.Started < 5 - aggression) return;
			if (odds < RequiredOdds(us, game) || !Ready(us, muster, target, plan.Overseas)) {
				if (expedition && game.scenarioTrace != null) {
					int troops = muster.location.unitsOnTile.Count(u => u.owner == us && AssaultUnit(u));
					int seats = muster.location.unitsOnTile.Where(u => u.owner == us && NavalWarAI.Transport(u.unitType))
						.Sum(u => u.FreeCapacity());
					game.scenarioTrace(us, odds < RequiredOdds(us, game) ? $"outmatched/{target.name}"
						: $"gather/{muster.name}/{(plan.Overseas ? "sea" : "land")}/troops={troops}/seats={seats}/build={muster.itemBeingProduced?.name}");
				}
				return;
			}
			us.campaign = plan with { Launched = true };
			if (expedition) game.scenarioTrace?.Invoke(us, $"depart/{target.name}");
			us.DeclareWarOn(enemy, game.turn);
			new MsgWarDeclarationNotification(us, enemy).send();
			return;
		}

		if (game.scenarioTrace != null && HasRelic(us, game)) {
			foreach (var tile in ScenarioFlags.KnownGoals(game, us)) {
				if (tile.cityAtTile is not City goal || goal.owner == us || AtWar(us, goal.owner)) continue;
				string reason = !us.playerRelationships.ContainsKey(goal.owner.id) ? "no-contact"
					: !CanTarget(us, goal.owner, game) ? "diplomacy"
					: !CanCampaign(us, game) ? "unavailable"
					: Odds(us, goal.owner, game) < RequiredOdds(us, game) - 0.15 ? "outmatched" : null;
				if (reason != null) game.scenarioTrace(us, $"{reason}/{goal.name}");
			}
		}

		if (checkAllies && !HasRelic(us, game) && JoinAlly(us, game)) return;
		if (onlyAllies) return;

		// Locked wars can last the entire scenario. Use a force already in
		// position, without starting another war or resetting an existing one.
		if (VictoryPoints.On(game) && IsInAnyWar(us, game.players)) {
			if (!relicReview && !us.government.transitionType && us.cities.Count > 0)
				us.campaign = Choose(us, game, militaryVictory: false, wartime: true);
			return;
		}

		if (!CanCampaign(us, game) || game.turn < 45 - 5 * aggression) {
			return;
		}
		// Prefer settling open land early. Aggressive leaders switch sooner.
		bool settling = game.turn < 100 - 15 * aggression && UtilityCalculations.CalculateAvailableLandScore(us) > 0;
		// A known delivery site may be many turns away. Open land should
		// postpone ordinary conquests, not consume the expedition window.
		if (settling && !HasRelic(us, game)) return;
		us.campaign = Choose(us, game, victory.Aim == VictoryAim.Military, relicOnly: relicReview || settling, ranks: ranks);
		if (us.campaign != null) {
			Log.Information("{Player} prepares for war against {Enemy} from {Muster} to take {Objective}",
				us, us.campaign.Enemy, us.campaign.Muster, us.campaign.Objective);
		}
	}

	internal record JointOffensive(City Target, City First, City Second) {
		internal void Launch(int turn, int? objectiveTurn = null) {
			EngineStorage.gameData.scenarioTrace?.Invoke(First.owner,
				$"joint-target/{Second.owner.civilization.name}/{Target.owner.civilization.name}/{Target.name}");
			// Joining an existing offensive must not reset its deadline.
			foreach (City muster in new[] { First, Second }) {
				muster.owner.campaign ??= new CampaignPlan(Target.owner.id, Target.id, muster.id,
					turn, Overseas: false, Launched: true, ObjectiveTurn: objectiveTurn ?? turn);
			}
		}
	}

	// Both partners need an independent route on their own map.
	internal static JointOffensive JointTarget(Player a, Player b, Player enemy, bool capitalOnly = false) {
		if (a.isHuman || b.isHuman || a.cities.Count == 0 || b.cities.Count == 0
			|| (a.campaign != null && b.campaign != null)) {
			return null;
		}
		CampaignPlan active = a.campaign ?? b.campaign;
		if (active != null && (!active.Launched || active.Enemy != enemy.id)) {
			return null;
		}

		// A fleet already under way can request land support. Preserve its
		// original staging port and deadline. The joining army must have a
		// road on its own map and never inherits the fleet's passage rights.
		bool Relic(City t) => ScenarioAI.RelicObjective(a, t.location) || ScenarioAI.RelicObjective(b, t.location);
		IEnumerable<City> Bases(Player p, City target) {
			if (p.campaign is { Overseas: true } fleet)
				return p.cities.Where(c => c.id == fleet.Muster && Relic(target));
			int radius = Relic(target) && (ScenarioAI.ScoresForHolding(target.location)
				|| ScenarioAI.RelicObjective(p, target.location)) ? ExpeditionRadius : LandWarAI.OffensiveRadius;
			return p.cities.Where(c => (p.campaign == null || p.campaign.Muster == c.id)
					&& c.location.continent == target.location.continent
					&& c.location.DistanceTo(target.location) <= radius)
				.OrderBy(c => c.location.DistanceTo(target.location));
		}

		City Reachable(Player p, City target) => Bases(p, target).FirstOrDefault(c =>
			p.campaign?.Overseas == true || LandRoute(p, c.location, target));

		// Each partner estimates its own arrival. A nearby town with
		// only a garrison is a poor proxy for an army in the field.
		var firstArmy = active == null ? Column(a) : null;
		var secondArmy = active == null ? Column(b) : null;

		var options = enemy.cities.Where(c => (!capitalOnly || c.IsCapital()) && (active == null || active.Objective == c.id)
				&& a.tileKnowledge.isTileKnown(c.location) && b.tileKnowledge.isTileKnown(c.location))
			.Select(c => new JointOffensive(c, Bases(a, c).FirstOrDefault(), Bases(b, c).FirstOrDefault()))
			.Where(o => o.First != null && o.Second != null)
			.OrderByDescending(o => Relic(o.Target))
			.ThenBy(o => o.First.location.DistanceTo(o.Target.location) + o.Second.location.DistanceTo(o.Target.location)
				+ Math.Max(LandWarAI.AssessDefense(a, o.Target.location, null, enemy).strength,
					LandWarAI.AssessDefense(b, o.Target.location, null, enemy).strength) / 6);
		JointOffensive best = null;
		int bestTime = int.MaxValue;
		foreach (var option in options.Take(6)) {
			City target = option.Target;
			City first = Reachable(a, target);
			if (first == null) continue;
			City second = Reachable(b, target);
			if (second == null) continue;
			if (active != null || Relic(target)) return new(target, first, second);
			int left = Arrival(a, firstArmy, target);
			int right = Arrival(b, secondArmy, target);
			// A blocked approach today need not cancel the agreement.
			// Prefer a reachable target and keep the known route as fallback.
			int time = left > ObjectiveLimit || right > ObjectiveLimit ? 4 * ObjectiveLimit
				: 2 * Math.Max(left, right) + Math.Abs(left - right);
			if (time >= bestTime) continue;
			bestTime = time;
			best = new(target, first, second);
		}
		return best;
	}

	// Only search a few nearby stacks per city. Before intervention we
	// cannot path through a future enemy, so use the checked land route
	// and a distance estimate until war is actually declared.
	private static int Arrival(Player p, List<MapUnit> force, City target) {
		var goal = target.location;
		int best = int.MaxValue;
		foreach (var u in force.Where(u => u.location.continent == goal.continent
				&& u.location.DistanceTo(goal) <= LandWarAI.OffensiveRadius)
				.OrderBy(u => u.location.DistanceTo(goal)).ThenByDescending(u => u.MaxMovementPoints()).Take(4)) {
			int moves = Math.Max(1, u.MaxMovementPoints());
			if (!AtWar(p, target.owner)) {
				best = Math.Min(best, (u.location.DistanceTo(goal) + moves - 1) / moves);
				continue;
			}
			var search = PathingAlgorithmChooser.Choose(u, rally: false, useLandSearch: true, knownOnly: true);
			var path = search.PathFrom(u.location, goal, u);
			int turns = path.PathCost(p, u.location, moves, moves, u);
			if (turns > 0) best = Math.Min(best, turns);
			if (best == 1) break;
		}
		return best;
	}

	private static List<MapUnit> Column(Player p) {
		var guards = p.cities.Select(c => Guard(c.location, p)).ToHashSet();
		return p.units.Where(u => !guards.Contains(u) && AssaultUnit(u)
			&& u.CombatHitPoints() * 2 > u.CombatMaxHitPoints()).ToList();
	}

	// An alliance can outlast the first objective. Join a partner's
	// next land operation only while it still has time to reach the city.
	// Never renew the partner's deadline or issue orders on its behalf.
	private static bool JoinAlly(Player us, GameData game) {
		if (us.government.transitionType || us.cities.Count == 0) return false;
		foreach (var ally in game.GetKnownRivals(us)) {
			if (ally.isHuman || ally.defeated || !ally.isIncludedInGame
					|| ally.campaign is not { Launched: true, Overseas: false, ConsolidatingSince: null } plan
					|| game.GetPlayer(plan.Enemy) is not Player enemy || !AtWar(us, enemy) || !AtWar(ally, enemy)
					|| !Treaties.AlliedAgainst(us, ally, enemy)) continue;
			int start = plan.ObjectiveTurn ?? plan.Started;
			int remaining = ObjectiveLimit - (game.turn - start);
			if (remaining <= 0 || enemy.cities.Find(c => c.id == plan.Objective) is not City target
					|| !us.tileKnowledge.isTileKnown(target.location)) continue;
			if (Arrival(us, Column(us), target) > remaining
					|| JointTarget(us, ally, enemy) is not JointOffensive joint) continue;
			joint.Launch(game.turn, start);
			return true;
		}
		return false;
	}

	// A captured capital destroys the launch pad. Both sides must independently
	// see a near launch and have a viable route to that particular city.
	private static bool ContainLaunch(Player us, GameData game, List<Player> rivals) {
		foreach (var enemy in rivals.Where(p => VictoryPlan.LaunchThreat(us, p, game) >= 80 && CanTarget(us, p, game))) {
			foreach (var ally in rivals.Where(p => p != enemy && !p.isHuman && Reputation.TrustedWithCredit(p, us) && Reputation.TrustedWithCredit(us, p)
					&& p.cities.Count > 0 && !p.government.transitionType && p.gold + 3L * p.CalculateGoldPerTurn() >= 0
					&& VictoryPlan.LaunchThreat(p, enemy, game) >= 80 && !VictoryPlan.Evaluate(p, game).ProtectLead)) {
				bool fighting = AtWar(ally, enemy);
				if (fighting && !Treaties.NeedsAlly(game, ally, enemy)) continue;
				if (!fighting && (ally.campaign != null || !CanCampaign(ally, game) || !CanTarget(ally, enemy, game))) continue;
				if (!Treaties.Available(game, us, ally).allianceTargets.Contains(enemy)) continue;
				TradeOffer join = new() { allianceAgainst = enemy };
				if (Treaties.Price(us, ally, join, game) == null || Treaties.Price(ally, us, join, game) == null)
					continue;
				// Compare combined strength against the more cautious estimate,
				// including known defense pacts and deterrents.
				double strength = us.CalculateMilitaryStrength() + ally.CalculateMilitaryStrength();
				if (strength < Math.Max(Opposition(us, enemy, game), Opposition(ally, enemy, game))) continue;
				var offensive = JointTarget(us, ally, enemy, capitalOnly: true);
				if (offensive == null || !CanReachFront(us, offensive.First) || !CanReachFront(ally, offensive.Second)) continue;
				// Both volunteer for their own survival. No subsidy or human commitment.
				us.ExecuteDeal(game, ally, join, new TradeOffer { allianceAgainst = enemy });
				offensive.Launch(game.turn);
				return true;
			}
		}
		return false;

		static bool CanReachFront(Player player, City muster) => player.units.Where(AssaultUnit)
			.Where(u => u.location.continent == muster.location.continent && u.location.DistanceTo(muster.location) <= RecruitRadius
				&& u.CombatHitPoints() * 2 > u.CombatMaxHitPoints()).Take(3).Count() == 3;
	}

	// A defender losing cities may be unable to buy help.
	internal static void ConsiderIntervention(Player us, GameData game, List<Player> rivals) {
		if (us.isHuman || us.campaign != null || rivals.Count < 2 || !CanCampaign(us, game)
			|| us.units.Where(AssaultUnit).Take(3).Count() < 3 || VictoryPlan.Evaluate(us, game).ProtectLead) {
			return;
		}
		if (ContainLaunch(us, game, rivals)) return;
		foreach (var ally in rivals.Where(p => !p.isHuman && Reputation.TrustedWithCredit(p, us) && p.cities.Count > 0)) {
			foreach (var enemy in Treaties.Available(game, us, ally).allianceTargets) {
				if (!TryGetRelationship(ally, enemy, out var war) || !war.AtWar()
					|| war.startedCurrentWar || war.citiesLostThisWar == 0
					|| !Treaties.MilitaryLeader(game, us, enemy) || !Treaties.NeedsAlly(game, ally, enemy)) {
					continue;
				}
				TradeOffer join = new() { allianceAgainst = enemy };
				if (Treaties.Price(us, ally, join, game) == null || Treaties.Price(ally, us, join, game) != 0) {
					continue;
				}
				var offensive = JointTarget(us, ally, enemy);
				if (offensive == null) continue;
				us.ExecuteDeal(game, ally, join, new TradeOffer { allianceAgainst = enemy });
				offensive.Launch(game.turn);
				return;
			}
		}
	}

	// Continue the same war from a captured city. Only an actual capture
	// earns a fresh deadline; a razed city or third-party conquest does not.
	private static CampaignPlan AdvanceFrom(Player us, Player enemy, City captured, CampaignPlan plan, int turn) {
		Tile start = captured.location;
		// Land advances need a fresh column on the ground. Keep one
		// defender in town and do not count troops from other garrisons.
		var guard = Guard(start, us);
		var column = start.unitsOnTile.Where(u => u.owner == us && u != guard && AssaultUnit(u)
				&& u.CombatHitPoints() * 2 > u.CombatMaxHitPoints())
			.OrderByDescending(LandWarAI.Attack).Take(8).ToList();
		bool CanAdvance(City city) => captured.ResisterCount() == 0 && !captured.isInCivilDisorder
			&& guard != null && column.Count >= 2
			&& LandWarAI.CanPressAttack(us, city.location, null, column.Count, column.Sum(LandWarAI.Attack));
		var targets = enemy.cities.Where(c => c.location.continent == start.continent
				&& us.tileKnowledge.isTileKnown(c.location) && start.DistanceTo(c.location) <= LandWarAI.OffensiveRadius)
			.OrderByDescending(c => ScenarioAI.RelicObjective(us, c.location))
			.ThenByDescending(c => ScenarioAI.ScoresForHolding(c.location))
			.ThenBy(c => start.DistanceTo(c.location) + LandWarAI.Resistance(us, c.location, null) / 6)
			.Where(c => LandRoute(us, start, c));
		bool reachable = false;
		City next = null;
		foreach (var candidate in targets) {
			reachable = true;
			if (plan.Overseas || CanAdvance(candidate)) {
				next = candidate;
				break;
			}
		}
		if (next == null) {
			if (!reachable || turn - (plan.ConsolidatingSince ?? turn) >= 3) return null;
			return plan with { ConsolidatingSince = plan.ConsolidatingSince ?? turn };
		}
		EngineStorage.gameData.scenarioTrace?.Invoke(us, $"advance-from/{captured.name}/{next.name}");
		if (!plan.Overseas)
			return plan with { Objective = next.id, ObjectiveTurn = turn, Muster = captured.id, ConsolidatingSince = null };
		// Keep the supply port even when the army advances inland.
		var port = us.cities.Find(c => c.id == plan.Beachhead)
			?? (start.NeighborsOcean() ? captured : null);
		return plan with { Objective = next.id, ObjectiveTurn = turn, Beachhead = port?.id, LastRelicConvoyMove = null,
			FirstLandingTurn = null, Blockades = null, WaitingTransport = null, Relief = null };
	}

	private static bool CanCampaign(Player us, GameData game) =>
		us.cities.Count >= 2 && !us.government.transitionType && !IsInAnyWar(us, game.players)
		&& us.gold + 3L * us.CalculateGoldPerTurn() >= 0;

	private static bool CanTarget(Player us, Player enemy, GameData game) =>
		enemy.isIncludedInGame && Treaties.CanThreatenWar(game, us, enemy)
		&& us.playerRelationships[enemy.id].refuseContactUntilTurn <= game.turn
		&& Attitude.Of(us, enemy, game) != Attitude.Band.Gracious;

	// Use the military advisor's aggregate assessment, including known partners
	// that would intervene. Only visible defenders count towards local resistance.
	private static double Odds(Player us, Player enemy, GameData game) =>
		us.CalculateMilitaryStrength() / Opposition(us, enemy, game);

	private static double Opposition(Player us, Player enemy, GameData game) {
		double opposition = enemy.CalculateMilitaryStrength();
		if (MissileAI.KnownNuclearPower(us, enemy))
			opposition *= us.units.Any(u => u.unitType.nuclearWeapon) ? 1.25 : 1.75;
		foreach (Player partner in game.GetKnownRivals(us)) {
			if (Treaties.WouldDefend(partner, enemy, us, game)) {
				opposition += partner.CalculateMilitaryStrength();
			}
		}
		return opposition;
	}

	private static double RequiredOdds(Player us, GameData game) => 1.15 - 0.1 * Attitude.AggressionModifier(us, game);

	private static CampaignPlan Choose(Player us, GameData game, bool militaryVictory, bool wartime = false, bool relicOnly = false,
			IReadOnlyDictionary<Player, int> ranks = null) {
		if (!wartime && !relicOnly) ranks ??= PeaceTalks.PowerRanks(game);
		var priorities = new Dictionary<Player, int>();
		var options = new List<(City muster, City target, double score, bool overseas, bool special)>();
		foreach (Player enemy in game.GetKnownRivals(us).Where(p => wartime ? AtWar(us, p) : CanTarget(us, p, game))) {
			if (relicOnly && !enemy.cities.Any(c => ScenarioAI.RelicObjective(us, c.location))) continue;
			// For an existing war the local force matters more than the
			// global balance of power. Ready checks it before issuing orders.
			double odds = wartime ? 1 : Odds(us, enemy, game);
			if (!wartime && odds < RequiredOdds(us, game) - 0.15) {
				continue;
			}
			int priority = wartime || relicOnly ? 0 : WarPlanning.TargetScore(game, us, enemy, ranks);
			priorities[enemy] = priority;
			double appeal = 8 * Math.Log2(Math.Min(odds, 4));
			int launch = VictoryPlan.LaunchThreat(us, enemy, game);
			foreach (var target in enemy.cities.Where(c => us.tileKnowledge.isTileKnown(c.location))) {
				bool relic = ScenarioAI.RelicObjective(us, target.location);
				if (relicOnly && !relic) continue;
				bool scoring = ScenarioAI.ScoresForHolding(target.location);
				if (wartime && !relic && !scoring) continue;
				if (!wartime && !relic && !scoring && priority <= 0) continue;
				double value = appeal + (target.capital ? 3 : 0) - LandWarAI.AssessDefense(us, target.location, null, enemy).strength / 4;
				if (target.IsCapital()) value += launch / 5;
				if (target.GetTilesWithinBorders().Any(t => t.owningCity == target && us.tileKnowledge.isTileKnown(t)
						&& t.Resource is { Category: ResourceCategory.STRATEGIC } r && us.KnowsAboutResource(r)
						&& !game.GetTradeNetwork().CapitalHasAccess(us, r) && EconomicAI.UnlocksProduction(us, r, game)))
					value += 6;
				// A guarded relic should follow the army, not lead the assault.
				if (relic) value += 28;
				else if (scoring) value += 10;
				// Favor visible population centers and known capitals, while
				// retaining the diplomatic, strength and route checks.
				if (militaryVictory && us.tileKnowledge.isActiveTile(target.location))
					value += Math.Min(8, target.residents.Count) + (target.capital ? 4 : 0);
				foreach (City muster in us.cities) {
					bool overseas = target.location.continent != muster.location.continent;
					int distance = muster.location.DistanceTo(target.location);
					// A continent can wrap around a sea. Consider the port as
					// well as the road when borders block a march to a prize.
					double score = value - distance * (relic ? 0.35 : scoring ? 0.75 : 1);
					if (relic) {
						// Prefer a slightly more distant base with a field army
						// over an isolated outpost with no recruits.
						int local = us.units.Count(u => u.location.continent == muster.location.continent
							&& u.location.DistanceTo(muster.location) <= RecruitRadius && AssaultUnit(u));
						score += 2 * Math.Min(5, local);
					}
					if (!overseas && distance <= (relic ? ExpeditionRadius : scoring ? 20 : LandWarAI.OffensiveRadius) && score >= -15)
						options.Add((muster, target, score, false, relic || scoring));
					if ((overseas || relic || scoring) && distance <= (relic ? ExpeditionRadius : scoring ? 40 : 25)
							&& score - 4 >= -15 && muster.location.NeighborsOcean())
						// Ships usually cover several tiles per turn. A distant
						// march can outlast both passage agreements and the war.
						// CanStageExpedition still has to find a viable route and lift.
						options.Add((muster, target, score - 4 + (relic ? Math.Max(0, distance - LandWarAI.OffensiveRadius) * 0.2 : 0),
							true, relic || scoring));
				}
			}
		}

		// Unreachable inland bases must not crowd all ports out of the
		// shortlist (or leave no room for an ordinary, reachable target).
		// For a normal conquest, rank nations before comparing their cities.
		// Scenario rewards and existing fronts still compete on local merit.
		bool rankOpponents = !wartime && !options.Any(o => o.special);
		int Priority(City target) => rankOpponents ? priorities[target.owner] : 0;
		var shortlist = options.GroupBy(o => (o.overseas, o.special))
			.SelectMany(g => g.OrderByDescending(o => Priority(o.target)).ThenByDescending(o => o.score)
				.Take(g.Key.special ? 6 : 12));
		var blocked = new List<(City muster, City target)>();
		foreach (var (muster, target, _, overseas, _) in shortlist.OrderByDescending(c => Priority(c.target)).ThenByDescending(c => c.score)) {
			if (wartime) {
				if (!Ready(us, muster, target, overseas)) continue;
				return new(target.owner.id, target.id, muster.id, game.turn, overseas, Launched: true, ObjectiveTurn: game.turn);
			}
			if (overseas && ScenarioAI.RelicObjective(us, target.location)) {
				if (!NavalWarAI.CanStageExpedition(muster, target.location, game, ExpeditionPreparation)) continue;
			} else if (overseas) {
				var ships = us.units.Select(u => u.unitType).Concat(muster.ListProductionOptions(game).OfType<UnitPrototype>());
				if (!ships.Where(NavalWarAI.Transport).Distinct().Any(t => NavalWarAI.CanInvade(muster, target.location, t))) {
					continue;
				}
			} else if (!LandRoute(us, muster.location, target)) {
				if (ScenarioAI.RelicObjective(us, target.location)) blocked.Add((muster, target));
				continue;
			}
			if (!ScenarioAI.RelicObjective(us, target.location) && TryPassages() is CampaignPlan expedition)
				return expedition;
			return new(target.owner.id, target.id, muster.id, game.turn, overseas);
		}
		return TryPassages();

		CampaignPlan TryPassages() {
			foreach (var group in blocked.GroupBy(o => o.target)) {
				bool overBudget = false;
				foreach (var (muster, target) in group) {
					if (OpenPassage(us, muster, target, game, ref overBudget))
						return new(target.owner.id, target.id, muster.id, game.turn, false);
				}
				game.scenarioTrace?.Invoke(us, overBudget ? $"passage-budget/{group.Key.name}" : $"no-route/{group.Key.name}");
			}
			return null;
		}
	}

	// The road may cross multiple neutral states. Price the complete route
	// before buying the first embassy or signing a binding agreement.
	private static bool OpenPassage(Player us, City muster, City target, GameData game, ref bool overBudget) {
		if (us.isHuman || us.campaign != null || !ScenarioAI.RelicObjective(us, target.location)) return false;
		TradeOffer passage = new() { rightOfPassage = true };
		Dictionary<Player, (int embassy, int price)?> quotes = new();
		bool CanNegotiate(Player host) {
			if (quotes.TryGetValue(host, out var quote)) return quote.HasValue;
			quotes[host] = null;
			if (host.isHuman || host.defeated || host.isBarbarians || !host.isIncludedInGame
					|| !us.playerRelationships.ContainsKey(host.id) || host.campaign?.Enemy == us.id
					|| !Treaties.PassageUnlocked(game, us, host)
					|| Treaties.Price(us, host, passage, game) == null
					|| Treaties.Price(host, us, passage, game) is not int price) return false;
			int embassy = 0;
			if (!Treaties.EitherHasEmbassy(us, host)) {
				if (!Treaties.CanEstablishEmbassy(us, host, game)) return false;
				embassy = Treaties.EmbassyCost(us, host).Value;
			}
			quotes[host] = (embassy, price);
			return true;
		}

		List<Player> borders = new();
		if (!LandRoute(us, muster.location, target, CanNegotiate, borders)) return false;
		int budget = DomesticAI.SpendableGold(us, game) / 2;
		long Cost(Player host) => (long)quotes[host].Value.embassy + quotes[host].Value.price;
		if (borders.Sum(Cost) > budget) {
			// Shortest by distance need not be affordable. Try a bounded
			// detour around each expensive border before spending anything.
			List<Player> affordable = null;
			foreach (var avoid in borders.OrderByDescending(Cost).Take(3)) {
				List<Player> detour = new();
				if (!LandRoute(us, muster.location, target, p => p != avoid && CanNegotiate(p), detour)
						|| detour.Sum(Cost) > budget) continue;
				if (affordable == null || detour.Sum(Cost) < affordable.Sum(Cost)) affordable = detour;
			}
			if (affordable == null) {
				overBudget = true;
				return false;
			}
			borders = affordable;
		}
		foreach (Player host in borders) {
			var (embassy, price) = quotes[host].Value;
			if (embassy > 0) Treaties.EstablishEmbassy(us, host, game);
			if (!Treaties.Available(game, us, host).rightOfPassage) return false;
			us.ExecuteDeal(game, host, passage, new TradeOffer { rightOfPassage = true, gold = price });
			if (!HaveActiveRightOfPassage(us, host)) return false;
			game.scenarioTrace?.Invoke(us, $"passage/{host.civilization.name}/{embassy + price}");
		}
		return true;
	}

	// Check the known approach before declaring war. Standard movement correctly
	// disallows entering the future opponent's territory while still at peace.
	private static bool LandRoute(Player us, Tile from, City target, Func<Player, bool> canNegotiate = null,
			List<Player> borders = null) {
		Dictionary<Tile, Tile> previous = borders == null ? null : new();
		HashSet<Tile> seen = [from];
		Queue<Tile> open = new();
		open.Enqueue(from);
		while (open.TryDequeue(out Tile tile)) {
			foreach (Tile next in tile.neighbors.Values) {
				if (!Tile.IsTileValid(next) || !seen.Add(next) || !us.tileKnowledge.isTileKnown(next)
					|| !next.IsLand() || next.overlayTerrainType.impassable) {
					continue;
				}
				if (next == target.location) {
					if (previous != null) {
						for (Tile step = tile; step != from; step = previous[step]) {
							if (step.OwningPlayer() is Player host && host != target.owner
									&& Trespass.WouldTrespass(us, host) && !borders.Contains(host)) borders.Add(host);
						}
						borders.Reverse();
					}
					return true;
				}
				if (next.cityAtTile is City city && city.owner != us) {
					continue;
				}
				if (next.OwningPlayer() is Player owner && owner != target.owner && Trespass.WouldTrespass(us, owner)
						&& canNegotiate?.Invoke(owner) != true) {
					continue;
				}
				previous?.Add(next, tile);
				open.Enqueue(next);
			}
		}
		return false;
	}

	private static bool AssaultUnit(MapUnit u) => LandWarAI.CanMobilize(u) && u.CanDefendOnLand()
		&& !u.unitType.immobile && u.CanAttack() && (u.IsArmy() || u.unitType.attack >= u.unitType.defense);

	private static MapUnit Guard(Tile tile, Player us) => LandWarAI.GuardOrder(
		tile.unitsOnTile.Where(u => u.owner == us && LandWarAI.CanMobilize(u) && u.CanDefendOnLand()),
		tile.cityAtTile is City city && GarrisonAI.AtRisk(city)).FirstOrDefault();

	private static bool Ready(Player us, City muster, City target, bool overseas) {
		Tile start = muster.location;
		MapUnit guard = Guard(start, us);
		var force = start.unitsOnTile.Where(u => u.owner == us && u != guard && AssaultUnit(u)
			&& u.movementPoints.canMove && u.CombatHitPoints() * 2 > u.CombatMaxHitPoints())
			.OrderByDescending(LandWarAI.Attack).ToList();
		var defense = LandWarAI.AssessDefense(us, target.location, null, target.owner);
		double resistance = Math.Max(6, defense.strength);
		if (!overseas) {
			return force.Count >= 3 && force.Take(8).Sum(LandWarAI.Attack) >= resistance
				&& LandRoute(us, start, target);
		}

		// Give a second transport a short opportunity to join a larger
		// operation. A missing hull must not veto an otherwise ready force.
		int minimum = 2;
		if (us.campaign is { } plan) {
			int elapsed = EngineStorage.gameData.turn - plan.Started;
			if (LongCrossing(us, muster, target) && elapsed < PreparationLimit) {
				// Another round trip may take longer than the siege. Try to
				// bring reserves now, but release a smaller viable wave later.
				bool launchingSoon = muster.itemBeingProduced is UnitPrototype type && NavalWarAI.Transport(type)
					&& muster.TurnsUntilProductionFinished() is >= 0 and <= 2;
				minimum = elapsed < PreparationLimit / 3 || launchingSoon
					? Math.Clamp(force.Count(u => u.IsLoadable() && !u.IsArmy()), 4, 6)
					: 4;
			} else if (elapsed < PreparationLimit / 2 && HasMoreTargets(us, target))
				minimum = Math.Clamp(force.Count(u => u.IsLoadable() && !u.IsArmy()), 2, 4);
		}

		// Allocate each attacker once. Fill foot-only holds first, leaving
		// unrestricted space for mounted and mechanized troops.
		var invasion = new List<MapUnit>();
		foreach (var ship in start.unitsOnTile.Where(u => u.owner == us && NavalWarAI.Transport(u.unitType)
				&& u.IsEmpty() && u.movementPoints.canMove)
				.OrderByDescending(u => u.unitType.canCarryFootUnitsOnly)) {
			var wave = force.Where(u => !u.IsArmy() && u.GetTransportsToBoard(start).Contains(ship))
				.Take(ship.FreeCapacity()).ToList();
			if (wave.Count == 0) continue;
			if (!NavalWarAI.CanInvade(muster, target.location, ship.unitType, wave)) {
				// An island with no beach can still be stormed by marines.
				wave = force.Where(u => u.unitType.amphibious && !u.IsArmy() && u.GetTransportsToBoard(start).Contains(ship))
					.Take(ship.FreeCapacity()).ToList();
				if (wave.Count == 0 || !NavalWarAI.CanInvade(muster, target.location, ship.unitType, wave)) continue;
			}
			invasion.AddRange(wave);
			force.RemoveAll(wave.Contains);
			if (invasion.Count >= Math.Max(minimum, defense.count) && invasion.Sum(LandWarAI.Attack) >= resistance) {
				return true;
			}
		}
		return false;
	}

	// A return trip can exceed the normal siege window. Give a moving
	// reinforcement convoy or its deployed battery one bounded extension,
	// anchored to the original landing even if additional waves arrive.
	internal static bool SupportingSiege(Player us, CampaignPlan plan, Tile goal, int turn) {
		if (!plan.Overseas || plan.FirstLandingTurn is not int landed || turn - landed < 0
				|| turn - landed >= 2 * ObjectiveLimit || !ScenarioAI.RelicObjective(us, goal)) return false;
		// The first land order comes on the turn after unloading. Require
		// at least two of the landed soldiers to close one tile per turn.
		if (plan.Relief is { } column && column.LandingTurn > landed) {
			int elapsed = turn - column.LandingTurn;
			// A legal detour can temporarily increase straight-line distance.
			// Credit only the previous order and a still-guarded battery.
			if (column.LastAdvance == turn - 1 && elapsed > 0 && elapsed <= LandWarAI.OffensiveRadius
					&& us.units.Find(u => u.id == column.Battery && !u.IsLoaded() && LandWarAI.IsArtillery(u.unitType)) is MapUnit gun
					&& us.units.Count(u => column.Troops.Contains(u.id) && u.location == gun.location
						&& !u.IsLoaded() && u.flagOrigin == null && NavalWarAI.LandingTroop(u)) >= 2) return true;
			if (elapsed >= 0 && elapsed <= column.Distance) {
				int limit = column.Distance - Math.Max(0, elapsed - 1);
				if (us.units.Count(u => column.Troops.Contains(u.id) && !u.IsLoaded() && u.flagOrigin == null
						&& NavalWarAI.LandingTroop(u) && u.location.continent == goal.continent
						&& u.location.DistanceTo(goal) <= limit) >= 2) return true;
			}
		}
		bool besieging = us.units.Count(u => !u.IsLoaded() && u.IsLandUnit() && u.CanAttack()
			&& !u.unitType.immobile && u.flagOrigin == null && u.location.continent == goal.continent
			&& u.location.DistanceTo(goal) <= 2) >= 2;
		if (besieging && us.units.Any(u => !u.IsLoaded() && LandWarAI.IsArtillery(u.unitType)
				&& u.location.DistanceTo(goal) <= u.unitType.bombardRange)) return true;
		if (plan.LastRelicConvoyMove is not int move || move < landed || turn - move is < 0 or > 2) return false;
		// Only the ship that actually waited can justify one retry.
		// A sighting alone or a replacement hull must not extend the siege.
		if (turn - move == 2) {
			return plan.WaitingTransport != null && us.units.Count(u => u.loadedOnUnitId == plan.WaitingTransport
				&& u.location.IsWater() && u.flagOrigin == null && NavalWarAI.LandingTroop(u)) >= 3;
		}
		// A complete second wave can establish its own beach even if
		// the last members of the first wave fell during the crossing.
		return us.units.Where(u => u.IsLoaded() && u.location.IsWater() && u.flagOrigin == null)
			.GroupBy(u => u.loadedOnUnitId).Any(hold => hold.Count(NavalWarAI.LandingTroop) >= (besieging ? 1 : 3));
	}

	private static bool HasMoreTargets(Player us, City target) => target.owner.cities.Any(c => c != target
		&& c.location.continent == target.location.continent && us.tileKnowledge.isTileKnown(c.location)
		&& target.location.DistanceTo(c.location) <= LandWarAI.OffensiveRadius);

	private static bool LongCrossing(Player us, City muster, City target) =>
		muster.location.DistanceTo(target.location) > LandWarAI.OffensiveRadius
		&& ScenarioAI.RelicObjective(us, target.location);

	// Provide a reserve to hold the first city while the column moves on.
	private static int RequiredSeats(Player us, City muster, City target) {
		var defense = LandWarAI.AssessDefense(us, target.location, null, target.owner);
		MapUnit guard = Guard(muster.location, us);
		double strength = 0;
		int seats = 0;
		foreach (var unit in muster.location.unitsOnTile.Where(u => u.owner == us && u != guard && AssaultUnit(u)
				&& u.IsLoadable() && !u.IsArmy()).OrderByDescending(LandWarAI.Attack).Take(6)) {
			strength += LandWarAI.Attack(unit);
			seats++;
			if (seats >= defense.count && strength >= Math.Max(6, defense.strength)) break;
		}
		if (LongCrossing(us, muster, target)) return 6;
		return Math.Clamp(Math.Max(seats, defense.count), HasMoreTargets(us, target) ? 4 : 2, 6);
	}

	// Waiting for a long civilian project to finish can outlast preparation.
	// Keep wonders, queued projects and builds that are about to finish intact.
	private static void OrderTransport(City city, Tile target) {
		if (city.ProductionQueue.Count > 0 || Guard(city.location, city.owner) == null
			|| (city.itemBeingProduced is Building b && (b.IsGreatWonder() || b.isSmallWonder))
			|| (city.shieldsStored > 0 && city.TurnsUntilProductionFinished() <= 2)) {
			return;
		}
		var game = EngineStorage.gameData;
		var us = city.owner;
		if (city.itemBeingProduced is UnitPrototype hull && NavalWarAI.CanInvade(city, target, hull)
				&& hull.CanProduce(city, city.GetAccessibleResources(game))) {
			// Finance only the first usable lift. Keep the army reserve plus
			// ten turns of deficit. Never spend citizens on an expedition.
			if (!us.isHuman && us.government?.hurryingType == Government.HurryProductionType.PaidLabor
					&& city.shieldsStored > 0 && ScenarioAI.RelicObjective(us, target)
					&& !NavalWarAI.HasLift(city, target, city.TurnsUntilProductionFinished())) {
				long spare = DomesticAI.SpendableGold(us, game) + 10L * Math.Min(0, us.CalculateGoldPerTurn());
				int cost = city.GetHurryProductionDetails().goldCost;
				if (cost > 0 && cost <= spare / 2) city.HurryProduction();
			}
			return;
		}
		var ship = city.ListProductionOptions(game).OfType<UnitPrototype>()
			.Where(t => NavalWarAI.Transport(t) && NavalWarAI.CanInvade(city, target, t))
			.OrderBy(city.TurnsToProduce).ThenByDescending(t => t.capacity).FirstOrDefault();
		if (ship != null) {
			city.SetItemBeingProduced(ship);
		}
	}

	internal static async Task Muster(Player us, HashSet<MapUnit> assigned) {
		if (us.isHuman || us.campaign is not { Launched: false } plan || IsInAnyWar(us, EngineStorage.gameData.players)) {
			return;
		}
		City muster = us.cities.Find(c => c.id == plan.Muster);
		City target = EngineStorage.gameData.GetPlayer(plan.Enemy)?.cities.Find(c => c.id == plan.Objective);
		if (muster == null || target == null) {
			return;
		}
		int seats = plan.Overseas ? RequiredSeats(us, muster, target) : 0;
		if (plan.Overseas && !await NavalWarAI.GatherTransport(muster, target.location, assigned, seats)) {
			OrderTransport(muster, target.location);
		}
		Tile start = muster.location;
		var guards = us.cities.Select(c => Guard(c.location, us)).OfType<MapUnit>().ToHashSet();
		foreach (var guard in guards) {
			PlayerAI.AssignForTurn(guard, assigned);
			if (!guard.isFortified && guard.movementPoints.canMove) {
				guard.Fortify();
			}
		}
		int remaining = plan.Overseas ? Math.Max(4, seats) : 6;
		bool expedition = plan.Overseas && LongCrossing(us, muster, target);
		// Stage a late relic at the dock while the invasion force gathers.
		// Stay on friendly ground and never take a carrier away from a delivery.
		var game = EngineStorage.gameData;
		if (expedition && game.timeOptions.turnLimit - game.turn <= start.DistanceTo(target.location)
				&& !ScenarioFlags.KnownGoals(game, us).Any(t => t.OwningPlayer() == us)) {
			var carrier = us.units.Where(u => u.flagOrigin != null && !u.unitType.isFlag && !u.IsLoaded()
					&& u.CanDefendOnLand() && u.IsLoadable() && !assigned.Contains(u) && u.location.continent == start.continent)
				.OrderBy(u => u.location.DistanceTo(start)).FirstOrDefault();
			if (carrier != null && carrier.location != start) {
				var path = PathingAlgorithmChooser.Choose(carrier, rally: false, useLandSearch: true, knownOnly: true)
					.PathFrom(carrier.location, start, carrier);
				if (path.PathLength() > 0 && path.path.All(t => t.OwningPlayer() == us)) {
					await LandWarAI.March(carrier, path);
					PlayerAI.AssignForTurn(carrier, assigned);
				}
			}
		}
		foreach (var unit in us.units.Where(u => !assigned.Contains(u) && AssaultUnit(u)
			&& (!plan.Overseas || u.IsLoadable() && !u.IsArmy()) && u.location.continent == start.continent
			&& u.location.DistanceTo(start) <= RecruitRadius)
			.OrderByDescending(u => expedition ? LandWarAI.Attack(u) : 0)
			.ThenBy(u => u.location.DistanceTo(start)).ThenByDescending(LandWarAI.Attack)) {
			if (unit.location != start) {
				var path = PathingAlgorithmChooser.GetAlgorithm(unit).PathFrom(unit.location, start, unit);
				if (path.PathLength() <= 0) {
					continue;
				}
				await LandWarAI.March(unit, path);
			}
			PlayerAI.AssignForTurn(unit, assigned);
			if (--remaining == 0) {
				break;
			}
		}
	}
}
