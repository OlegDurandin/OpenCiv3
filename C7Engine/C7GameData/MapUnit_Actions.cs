using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using C7Engine;
using C7Engine.Pathing;
using C7GameData.AIData;

namespace C7GameData;

public partial class MapUnit {
	public void OnBeginTurn(bool skipTurn = false) {
		int maxMP = MaxMovementPoints();
		if (movementPoints.remaining >= maxMP && !skipTurn) {
			int maxHP = maxHitPoints;
			if (hitPointsRemaining < maxHP)
				hitPointsRemaining += HealRateAt(location);
			if (hitPointsRemaining > maxHP)
				hitPointsRemaining = maxHP;
		}

		if (skipTurn) {
			movementPoints.skipTurn();
		} else {
			movementPoints.reset(maxMP);
		}

		defensiveBombardsRemaining = 1;
		hasAttackedThisTurn = false;
		wonWithoutPromotion = false;
		hasInterceptedThisTurn = false;
	}

	public void OnEnterTile(Tile tile) {
		ScenarioFlags.Visit(EngineStorage.gameData, this);
		WakeSentriesAround(tile);

		//Add to player knowledge of tiles
		owner.tileKnowledge.AddTileToKnown(tile, recomputeActiveTiles: true);

		// Disperse barb camp
		EngineStorage.ReadGameData((gameData) => {
			if (tile.personWorkingTile is CityResident worker)
				worker.city.RelocateBlockedWorker(worker, gameData);

			if (tile.HasBarbarianCamp() && !owner.isBarbarians) {
				gameData.map.barbarianCamps.Remove(tile);
				animate(MapUnit.AnimatedAction.VICTORY);

				int gold = owner.rules.BarbarianCampGold;
				owner.gold += gold;
				if (owner.isHuman) {
					new MsgBarbarianCampDispersed(owner.id, gold) {
						tribe = tile.barbarianTribe == BarbarianTribes.Nameless ? null : BarbarianTribes.Name(gameData, tile.barbarianTribe)
					}.send();
				}

				tile.overlays.Remove(gameData.terrainImprovements.First(t => t.layer == TerrainImprovement.Layer.BarbarianCamp));
				foreach (var p in gameData.players) {
					p.tileKnowledge.MaybeRemoveTerrainImprovement(tile.Id, Tile.TileOverlays.BARBARIAN_CAMP);
				}
			}

			SeizeHolding(tile, gameData);
		});

		// Pop a goody hut. Barbarians never pop huts.
		if (tile.HasGoodyHut() && !owner.isBarbarians) {
			GoodyHutInteractions.PopHut(EngineStorage.gameData, this, tile);
		}

		// Capture or destroy the enemy city on the tile unless we're the
		// barbarians, who ransack it and leave.
		City city = tile.cityAtTile;
		if (tile.HasCity() && !owner.IsAtPeaceWith(city.owner)) {
			Treaties.OnAttack(owner, city.owner, tile, EngineStorage.gameData);
			if (owner.isBarbarians) {
				BarbarianInteractions.Ransack(this, city, BarbarianInteractions.ChooseLoss(city), () => RansackGold(city));
				this.RemoveFromPlay();
			} else if (CityInteractions.IsDestroyedOnCapture(city, owner)) {
				CityInteractions.RazeCity(owner, city, tellAttacker: true);
			} else if (owner.isHuman) {
				new MsgCityCaptureOrDestroy(
					owner.id, city.owner.id, city, true,
					onCapture: () => new MsgDoCaptureCity(owner, city).send(),
					onDestroy: () => new MsgDoRazeCity(owner, city).send()
				).send();
			} else {
				CityInteractions.AICapturesCity(owner, city);
			}
		}

		// Check to see if we've discovered a new civ.
		//
		// TODO: this should really be based on interactions with our "visible"
		// tiles. Also civ3 only counts border-based discovery from rank 1
		// tiles, not rank 2+.
		foreach (Tile t in tile.neighbors.Values) {
			if (t.unitsOnTile.Count > 0 && owner != t.unitsOnTile[0].owner) {
				owner.EnsureRelationshipExists(t.unitsOnTile[0].owner);
			}
			if (t.owningCity != null && owner != t.owningCity.owner) {
				owner.EnsureRelationshipExists(t.owningCity.owner);
			}
		}
	}

	// How much gold this barbarian unit carries away from the city it ransacks.
	private int RansackGold(City city) {
		Func<MapUnit, City, int> ransackGold = EngineStorage.gameData.luaBehaviorEngine.ImportFunc<Func<MapUnit, City, int>>("gameplay.barbarians.ransack_gold");
		return Math.Clamp(ransackGold.Invoke(this, city), 0, Math.Max(city.owner.gold, 0));
	}

	public void Fortify() {
		automationTarget = null;
		ResetFacingDirection();
		sentry = SentryMode.None;
		isFortified = true;
		animate(MapUnit.AnimatedAction.FORTIFY);
	}

	public void Wake() {
		isFortified = false;
		onAirSuperiority = false;
		sentry = SentryMode.None;
	}

	// A route may be stopped even after the last movement point was spent.
	// Worker jobs have their own confirmation and progress handling.
	public void CancelStandingOrders() {
		if (WorkerJob != null) return;
		Wake();
		if (path?.PathLength() > 0) path = TilePath.NONE;
		if (isAutomated) StopAutomation();
	}

	// A worker drops the job it was given too, as the player didn't choose it.
	internal void StopAutomation() {
		automationTarget = null;
		isAutomated = false;
		automation = AutomationMode.None;
		currentAI = null;
		if (path?.PathLength() > 0) path = TilePath.NONE;
		WorkerJob = null;
		WorkerProgressTowardsJob = 0;
	}

	// Which automation the unit is under, so that a loaded game can give it
	// its unit AI back (the AI itself isn't saved).
	public enum AutomationMode {
		None,
		Worker,
		PollutionCleanup,
		Explore,
		GoTo,
		RoadTo,
		RailroadTo,
	}

	public AutomationMode automation = AutomationMode.None;
	internal bool BuildingRoute => automation is AutomationMode.RoadTo or AutomationMode.RailroadTo;

	public void Automate() {
		automationTarget = null;
		Wake();
		isAutomated = true;
		automation = AutomationMode.Worker;
		WorkerAIData? maybeAiData = WorkerAI.MakeAiData(this, owner);
		if (maybeAiData == null) {
			log.Information($"Could not find anything to automate for {this} owned by {owner}");
			isAutomated = false;
			currentAI = null;
			return;
		}
		currentAI = new WorkerAI(maybeAiData);
		_ = PlayAutomatedTurn();
	}

	// Civ3's "Automate Worker (Pollution Only)": goes from one polluted
	// square of ours to the next, cleaning each.
	public void AutomatePollutionCleanup() {
		if (!CanAutomatePollutionCleanup()) {
			return;
		}
		Wake();
		isAutomated = true;
		automation = AutomationMode.PollutionCleanup;
		automationTarget = null;
		WorkerAIData? maybeAiData = WorkerAI.MakeAiData(this, owner, pollutionOnly: true);
		if (maybeAiData == null) {
			log.Information($"No pollution for {this} owned by {owner} to clean up");
			isAutomated = false;
			currentAI = null;
			return;
		}
		currentAI = new WorkerAI(maybeAiData);
		_ = PlayAutomatedTurn();
	}

	public void Explore() {
		automationTarget = null;
		Wake();
		isAutomated = true;
		automation = AutomationMode.Explore;
		ExplorerAIData? maybeAiData = ExplorerAI.MaybeMakeAiData(this, owner);
		if (maybeAiData == null) {
			log.Information($"Could not find anything to explore for {this} owned by {owner}");
			isAutomated = false;
			return;
		}
		currentAI = new ExplorerAI(maybeAiData);
		_ = PlayAutomatedTurn();
	}

	public void SkipTurn() {
		movementPoints.skipTurn();
	}

	public async Task Disband() {
		await EngineStorage.gameData.DisbandUnit(this);
	}

	public void RemoveFromPlay() {
		EngineStorage.gameData.RemoveUnit(this);
	}

	public async Task MoveAlongPath() {
		if (path?.GroupId is Guid group && path.PathLength() > 0) {
			await GroupMove.Continue(owner, group);
			return;
		}
		while (movementPoints.canMove && path?.PathLength() > 0) {
			// A group move must not become an attack or board a transport if
			// the next square changes after the player confirmed the route.
			if (path.PeacefulOnly && (!location.neighbors.ContainsValue(path.PeekNext())
					|| !CanEnterPeacefully(path.PeekNext(), out var intent) || intent != Intent.MoveFreely)) {
				path = TilePath.NONE;
				break;
			}
			TileDirection dir = location.DirectionTo(path.Next());
			if (!await Move(dir, true)) {
				path = TilePath.NONE;
				break;
			}
		}
	}

	public async Task SetUnitPath(TilePath path) {
		automationTarget = null;
		this.path = path;
		await MoveAlongPath();
	}

	// Build the missing link before moving on. A railroad also needs a road.
	private bool WorkOnRoute() {
		if (location.HasCity() || (automation == AutomationMode.RailroadTo ? location.HasRailroad() : location.HasRoad()))
			return false;
		string key = location.HasRoad() ? Tile.TileOverlays.RAILROAD : Tile.TileOverlays.ROAD;
		var job = unitType.terraformActions.FirstOrDefault(t => t.Improvement?.key == key);
		if (job == null || !CanPerformTerraformAction(job))
			StopAutomation();
		else
			PerformTerraformAction(job);
		return true;
	}

	// Continue an imported trip before asking the ordinary automation to
	// pick another destination. True means this unit is done for the turn.
	internal async Task<bool> ContinueAutomationTarget() {
		var target = automationTarget;
		if (!isAutomated || target == null || currentAI != null) return false;
		if (WorkerJob != null) return true;
		bool directed = BuildingRoute || automation == AutomationMode.GoTo;
		bool done = await FollowTarget(target, directed);
		if (directed && automationTarget == null) {
			StopAutomation();
			return owner.isHuman || !movementPoints.canMove;
		}
		return done;
	}

	private async Task<bool> FollowTarget(Tile target, bool directed) {
		// No route search or change of orders between the last step and
		// the next turn, even if the player saves again here.
		if (!movementPoints.canMove) return true;
		automationTarget = null;
		if (WorkerJob != null || isFortified || IsOnSentry || IsLoaded()) return true;
		bool worker = unitType.isWorker && automation != AutomationMode.Explore;
		if (automation == AutomationMode.PollutionCleanup || (!worker && !directed && !canExplore())) return false;

		bool SafeStep(Tile tile) {
			bool known = owner.tileKnowledge.isTileKnown(tile);
			if (worker && !known) return false;
			if (known && tile.OwningPlayer() is Player host && host != owner) {
				if (PlayerRelationship.AtWar(owner, host)) return false;
				// A civilian scout can explore across a peaceful border.
				// Workers and armed units require a passage agreement.
				if ((worker || IsCombatUnit()) && !PlayerRelationship.HaveActiveRightOfPassage(owner, host))
					return false;
			}
			if (!CanEnterPeacefully(tile, out var intent) || RisksSinkingAt(tile)) return false;
			// A ship at our port offers Load, but entering the city on foot
			// leaves the unit ashore. Do not discard a road order to the port.
			return intent == Intent.MoveFreely || (intent == Intent.Load && tile.cityAtTile?.owner == owner);
		}

		bool destinationOnly = directed || (owner.isHuman && automation == AutomationMode.None);
		if (BuildingRoute) {
			if (!worker || !owner.tileKnowledge.isTileKnown(target) || !target.IsLand()
					|| target.continent != location.continent || !SafeStep(target)) return false;
			automationTarget = target;
			if (WorkOnRoute()) return true;
			automationTarget = null;
		} else if (worker && !directed) {
			if (unitType.workerStrength <= 0 || !owner.tileKnowledge.isTileKnown(target) || target.OwningPlayer() != owner
					|| !target.IsLand() || target.continent != location.continent) return false;
		} else if (target == location || (!destinationOnly && owner.tileKnowledge.isTileKnown(target)
				&& (target.HasCity() || target.neighbors.Values.All(t => owner.tileKnowledge.isTileKnown(t))))) {
			return false;
		}

		if (target != location) {
			if (!SafeStep(target)) return false;
			var finder = new AStarAlgorithm(new UnitWalker(this), (a, b) => a.DistanceTo(b) / 100.0,
				(step, _) => SafeStep(step));
			var route = finder.PathFrom(location, target, this);
			if (route.PathLength() <= 0) return false;
			automationTarget = target;
			while (movementPoints.canMove && route.PathLength() > 0) {
				var next = route.Next();
				// The previous step can reveal water or a blocking unit.
				if (!location.neighbors.ContainsValue(next) || !SafeStep(next)
						|| (IsLandUnit() && !next.IsLand()) || next.unitsOnTile.Any(u => u.owner != owner)) {
					automationTarget = null;
					return false;
				}
				if (!await Move(location.DirectionTo(next)) || automationTarget != target || location != next) {
					automationTarget = null;
					return true;
				}
				if (BuildingRoute && (!movementPoints.canMove || WorkOnRoute())) return true;
			}
			if (location != target) return true;
			automationTarget = null;
		}

		if (destinationOnly) {
			if (!directed) StopAutomation();
			return true;
		}
		if (!worker) return !movementPoints.canMove;
		// Arriving can cost the last move. Retain the square until work
		// can begin, including across another checkpoint.
		if (!movementPoints.canMove) {
			automationTarget = target;
			return true;
		}
		var job = WorkerAI.BestAiImprovement(target, this, relieveShortage: false);
		if (job == null) return false;
		PerformTerraformAction(job);
		return true;
	}

	public async Task PlayAutomatedTurn() {
		if (automationTarget != null && await ContinueAutomationTarget()) return;
		if (currentAI == null) {
			// A unit automated in a loaded game: start its automation again.
			ResumeAutomation();
			return;
		}
		UnitAI.Result result = await currentAI.PlayTurn(owner, this);
		if (result == UnitAI.Result.Done) {
			if (currentAI is WorkerAI { PollutionOnly: true }) {
				AutomatePollutionCleanup();
			} else if (currentAI is WorkerAI) {
				Automate();
			} else if (currentAI is ExplorerAI) {
				Explore();
			}
		}

		// Do nothing after an error so control returns to the player, and
		// nothing after an progress result, so that next turn continues the
		// AI action.
	}

	// Saves from before the mode was saved, and Civ3 saves, only say the
	// unit is automated: a worker works, anything else explores.
	private void ResumeAutomation() {
		AutomationMode mode = automation != AutomationMode.None ? automation
			: unitType.isWorker ? AutomationMode.Worker
			: canExplore() ? AutomationMode.Explore
			: AutomationMode.None;
		switch (mode) {
			case AutomationMode.Worker: Automate(); break;
			case AutomationMode.PollutionCleanup: AutomatePollutionCleanup(); break;
			case AutomationMode.Explore: Explore(); break;
			default: isAutomated = false; break;
		}
	}

	public async Task PerformBusyAction() {
		if (isFortified) {
			return;
		}

		if (path != null && path.PathLength() > 0) {
			await MoveAlongPath();
			return;
		}

		if (isAutomated) {
			// workers contribute their work at the end of the turn, not when assigned
			if (this.unitType.isWorker && WorkerJob != null) {
				return;
			}
			await PlayAutomatedTurn();
			return;
		}
	}

	public async Task PerformEndOfTurnAction() {
		// Busy Worker
		if (WorkerJob != null) {
			WorkerProgressTowardsJob += workerSpeed();
			movementPoints.onConsumeAll();

			// See if this worker finished the job.
			if (SumWorkerProgress(location, WorkerJob) >= GetWorkerJobCost(location, WorkerJob)) {
				location.FinishWorkerJob(WorkerJob);
			}
		}
	}

	/// <summary>
	/// Moves the unit in the given direction
	/// </summary>
	/// <param name="unit"></param>
	/// <param name="dir">Which direction to move, e.g. northeast, west, etc.</param>
	/// <param name="wait">Whether the method should wait to return until animations complete</param>
	/// <returns>True if the unit is alive after the movement, false otherwise</returns>
	/// <exception cref="Exception"></exception>
	public Task<bool> Move(TileDirection dir, bool wait = false) => Move(dir, wait, null);

	private async Task<bool> Move(TileDirection dir, bool wait, MapUnit selected) {
		(int dx, int dy) = dir.ToCoordDiff();

		Tile newLoc = EngineStorage.gameData.map.tileAt(dx + location.XCoordinate, dy + location.YCoordinate);

		var canMove = (newLoc != Tile.NONE) && this.CanEnter(newLoc) && (movementPoints.canMove);
		if (!canMove) return false;

		// A path through fog may have been planned before the landing
		// square was visible. Recheck passengers before combat or capture.
		if (IsLandUnit() && IsLoaded() && location.IsWater() && newLoc.IsLand()
				&& !unitType.amphibious && (HasForeignCity(newLoc, owner) || HasForeignUnits(newLoc, owner) || ForeignHolder(newLoc) != null))
			return false;

		// Taking a city, a holding or civilians counts as an attack even when
		// nobody defends them, so a unit without Blitz can't do it after
		// fighting this turn. Advancing after beating the last defender is
		// still part of the same attack.
		if (HasSpentAttackOn(newLoc)) {
			this.path = TilePath.NONE;
			return true;
		}

		facingDirection = dir;
		Wake();

		// Trigger combat if the tile we're moving into has an enemy  Or if this unit can't fight, do nothing.
		// We can only attack units we can see.
		MapUnit defender = selected ?? newLoc.FindTopDefender(this, newLoc.UnitsVisibleTo(owner));
		bool advancingAfterCombat = false;
		if (defender != MapUnit.NONE && (!owner.IsAtPeaceWith(defender.owner) || CanFightWithoutWar(defender))) {
			if (!CanAttack()) {
				return true;
			}

			// Units without Blitz can attack only once per turn. They may
			// still move normally after the attack, but can't attack again.
			if (!CanAttackThisTurn()) {
				this.path = TilePath.NONE;
				return true;
			}

			if (!owner.isHuman && unitType.stealthAttack) {
				// Prefer a vulnerable transport or carrier without inspecting its cargo.
				defender = EligibleStealthTargets(newLoc, null)
					.OrderByDescending(u => u.CanTransport())
					.ThenBy(u => u.unitType.defense * u.CombatHitPoints())
					.ThenByDescending(u => u.unitType.shieldCost)
					.FirstOrDefault() ?? defender;
			}
			CombatResult combatResult = await Fight(defender);
			this.path = TilePath.NONE;
			// If we were killed then of course there's nothing more to do. If the combat couldn't happen for whatever
			// reason, just give up on trying to move.
			if (combatResult == CombatResult.AttackerKilled) {
				return false;
			}
			if (combatResult == CombatResult.Impossible) {
				return true;
			}

			// If the enemy was defeated, check if there is another enemy on the tile. If so we can't complete the move
			// but still pay one movement point for the combat.
			if (combatResult.AttackerWon()) {
				// Only hostile defenders block the move. Units we just captured (or spawned from a captured settler) are ours now.
				if (HasHostileCombatDefender(newLoc)) {
					movementPoints.onUnitMove(1);
					this.facingDirection = this.facingDirection.Reversed();
					return true;
				}
				advancingAfterCombat = true;

				// Similarly if we retreated, pay one MP for the combat but don't move.
			} else if (combatResult == CombatResult.AttackerRetreated) {
				this.movementPoints.onUnitMove(1);
				this.facingDirection = this.facingDirection.Reversed();
				return true;
			}
		}

		await EnterTile(newLoc, dir, wait, advancingAfterCombat);
		return true;
	}

	// A forced retreat uses normal tile entry, even for defenders who have
	// already spent their movement. It cannot initiate a second battle.
	private async Task EnterTile(Tile newLoc, TileDirection dir, bool wait, bool advancingAfterCombat = false) {
		facingDirection = dir;
		float movementCost = TilePath.GetMovementCost(this, location, dir, newLoc, entering: true);
		// The advance pays for the attack. Roads and rails cannot make an
		// attack cheaper than one move, and rough terrain is charged only once.
		if (advancingAfterCombat)
			movementCost = Math.Max(1f, movementCost);
		Tile previousTile = location;

		ScenarioFlags.Visit(EngineStorage.gameData, this);
		// Leave old tile
		if (!location.unitsOnTile.Remove(this))
			throw new System.Exception("Failed to remove unit from tile it's supposed to be on");

		// Choose a ship before moving an army's members. Otherwise it
		// appears empty and can board a different, undersized ship.
		TryBoardingTransportOnTile(newLoc);
		TryUnboardingTransportToTile(newLoc);

		if (CanTransport()) {
			var transported = location.unitsOnTile.Where(u => u.IsLoadedIn(this)).ToList();
			var members = transported.Where(u => u.IsArmy()).SelectMany(u => u.ArmyMembers()).ToList();
			transported.AddRange(members);

			foreach (var tu in transported) {
				if (!location.unitsOnTile.Remove(tu))
					throw new System.Exception("Failed to remove unit from tile during transport move");
				newLoc.unitsOnTile.Add(tu);
				tu.location = newLoc;
			}
		}
		if (IsArmy())
			SpendArmyMembersMoves();

		// Enter new tile
		// Make sure the unit is on the new location before claiming we have entered the tile
		newLoc.unitsOnTile.Add(this);
		location = newLoc;
		EngineStorage.gameData.CheckBlockadeChange(this, previousTile, newLoc);
		if (EngineStorage.gameData.scenarioTrace is { } trace && newLoc.OwningPlayer() is Player host
				&& host != owner && host != previousTile.OwningPlayer()
				&& PlayerRelationship.HaveActiveRightOfPassage(owner, host))
			trace(owner, $"transit/{host.civilization.name}/{owner.campaign?.Objective}");

		if (wait)
			await animateAsync(MapUnit.AnimatedAction.RUN);
		else
			animate(MapUnit.AnimatedAction.RUN);

		OnEnterTile(newLoc);

		movementPoints.onUnitMove(movementCost);

		// Enemy units with a zone of control may take a free shot at us.
		if (loadedOnUnitId == null) {
			SufferZoneOfControlAttacks(previousTile);
		}

		// We moved into a transport: assume transport pose after run animation
		if (loadedOnUnitId != null)
			ResetFacingDirection();
	}

	// An invisible unit shows itself to the side it attacks for the fight,
	// and hides again after it (see MapUnit_Invisibility).
	public async Task<CombatResult> Fight(MapUnit defender) {
		Player victim = defender.owner;
		bool reveals = unitType.invisible && !IsVisibleTo(victim);
		if (reveals) {
			RevealTo(victim);
		}
		try {
			return await FightInTheOpen(defender);
		} finally {
			if (reveals) {
				HideFrom(victim);
			}
		}
	}

	private async Task<CombatResult> FightInTheOpen(MapUnit defender) {
		var attacker = this;
		Tile battlefield = defender.location;

		// Each tribe's first attack on a player is announced (Civ3Conquests.exe
		// 0x5b5f4c).
		if (owner.isBarbarians && defender.owner.isHuman && defender.owner.barbarianFoes.Add(barbarianTribe)) {
			new MsgShowTemporaryPopup(defender.owner.id, Translation.TrFormat("Ambushed! Attackers: {0}.",
				Translation.Tr(BarbarianTribes.Name(EngineStorage.gameData, barbarianTribe))), battlefield).send();
		}

		// Set combat animation facing. We'll restore the defender's original facing direction at the end of the battle.
		TileDirection attackerAttackDirection = attacker.location.DirectionTo(defender.location);
		TileDirection defenderDefenseDirection = attackerAttackDirection.Reversed();
		var defenderOriginalDirection = defender.facingDirection;
		attacker.facingDirection = attacker.GetAttackAnimationDirection(attackerAttackDirection);
		defender.facingDirection = defender.GetAttackAnimationDirection(defenderDefenseDirection);

		// An army fights through its members, one combat round at a time: see
		// MapUnit_Army. Other units fight themselves.
		MapUnit attackerFighter = attacker.Combatant(defender, CombatRole.Attack);
		MapUnit defenderFighter = defender.Combatant(attackerFighter, CombatRole.Defense);
		attackerFighter = attacker.Combatant(defenderFighter, CombatRole.Attack);

		double OddsOfAttackerWinningRound(MapUnit a, MapUnit d, bool writeLog) {
			IEnumerable<StrengthBonus> attackBonuses  = a.ListStrengthBonusesVersus(d, CombatRole.Attack , attackerAttackDirection),
									   defenseBonuses = d.ListStrengthBonusesVersus(a, CombatRole.Defense, attackerAttackDirection);

			double attackerStrength = a.BaseCombatStrength(CombatRole.Attack) * StrengthBonus.ListToMultiplier(attackBonuses),
				   defenderStrength = d.BaseCombatStrength(CombatRole.Defense) * StrengthBonus.ListToMultiplier(defenseBonuses);

			if (writeLog) {
				log.Information($"Combat log: {a} ({attackerStrength}) attacking {d} ({defenderStrength})");
				log.Information($"\tAttacker: {a.unitType.name}, base strength {a.BaseCombatStrength(CombatRole.Attack)}");
				foreach (StrengthBonus bonus in attackBonuses)
					log.Information($"\t\t+{100.0 * bonus.amount}%\t{bonus.description}");
				log.Information($"\tDefender: {d.unitType.name}, base strength {d.BaseCombatStrength(CombatRole.Defense)}");
				foreach (StrengthBonus bonus in defenseBonuses)
					log.Information($"\t\t+{100.0 * bonus.amount}%\t{bonus.description}");
			}

			return RoundWinChance(attackerStrength, defenderStrength);
		}

		CombatResult result = CombatResult.Impossible;

		// If defending unit is not a combat unit, play the surrender animation and do not proceed to battle
		if (defender.location.unitsOnTile.All(u => !u.IsCombatUnit())) {
			await attacker.CaptureOrDestroyNonCombatUnits(defender.location);
			// TODO: Make defender surrendered in enum?
			result = CombatResult.DefenderKilled;
			return result;
		}

		double attackerOdds = OddsOfAttackerWinningRound(attackerFighter, defenderFighter, writeLog: true);
		if (Double.IsNaN(attackerOdds))
			return result;

		Treaties.OnAttack(attacker.owner, defender.owner, defender.location, EngineStorage.gameData);
		attacker.hasAttackedThisTurn = true;
		if (attacker.IsArmy())
			attacker.SpendArmyMembersMoves();

		if (DefensiveFire(defender, attackerFighter, defenderDefenseDirection,
				defender.location.unitsOnTile) is DefensiveShot shot) {
			var facing = shot.Shooter.facingDirection;
			shot.Shooter.facingDirection = shot.Shooter.GetAttackAnimationDirection(defenderDefenseDirection);
			await shot.Shooter.animateAsync(MapUnit.AnimatedAction.ATTACK1);
			shot.Shooter.facingDirection = facing;
			shot.Shooter.defensiveBombardsRemaining--;
			if (RollHit(shot.HitChance))
				shot.Target.hitPointsRemaining--;
		}

		double defenderRetreat = defender.DefenderRetreatChance(attacker, battlefield.unitsOnTile);
		double attackerRetreat = attacker.RetreatChance(defender, true);

		// Defensive fire can replace the initial fighter before the first round.
		// Only members who fight a round get a promotion roll, once per battle.
		HashSet<MapUnit> attackerFighters = attacker.IsArmy() ? [] : null;
		HashSet<MapUnit> defenderFighters = defender.IsArmy() ? [] : null;
		while (true) {
			// The healthiest member of an army fights each round.
			MapUnit nextAttackerFighter = attacker.Combatant(defenderFighter, CombatRole.Attack);
			MapUnit nextDefenderFighter = defender.Combatant(nextAttackerFighter, CombatRole.Defense);
			if (nextAttackerFighter != attackerFighter || nextDefenderFighter != defenderFighter) {
				(attackerFighter, defenderFighter) = (nextAttackerFighter, nextDefenderFighter);
				attackerOdds = OddsOfAttackerWinningRound(attackerFighter, defenderFighter, writeLog: false);
			}
			attackerFighters?.Add(attackerFighter);
			defenderFighters?.Add(defenderFighter);

			defender.animate(MapUnit.AnimatedAction.DEFEND);
			await attacker.animateAsync(MapUnit.AnimatedAction.ATTACK1);
			if (RollHit(attackerOdds)) {
				defenderFighter.hitPointsRemaining--;
				if (defender.CombatHitPoints() <= 0) {
					result = CombatResult.DefenderKilled;
					break;
				}
				if (defenderRetreat > 0 &&
					defender.hitPointsRemaining == 1 &&
					attacker.CombatHitPoints() > 1 &&
					GameData.rng.NextDouble() < defenderRetreat) {
					TileDirection? away = defender.RetreatDirection(attackerAttackDirection);
					if (away is TileDirection direction) {
						// A forced move invalidates routes and jobs on the old square.
						if (defender.WorkerJob != null)
							defender.resetWorkerJob();
						defender.CancelStandingOrders();
						await defender.EnterTile(battlefield.neighbors[direction], direction, wait: true);
						result = CombatResult.DefenderRetreated;
						break;
					}
				}
			} else {
				attackerFighter.hitPointsRemaining--;
				if (attacker.CombatHitPoints() <= 0) {
					result = CombatResult.AttackerKilled;
					break;
				}
				if (attackerRetreat > 0 &&
					attacker.hitPointsRemaining == 1 &&
					defender.CombatHitPoints() > 1 &&
					GameData.rng.NextDouble() < attackerRetreat) {
					result = CombatResult.AttackerRetreated;
					break;
				}
			}
		}

		// Battles with a privateer are fought without a war, so they don't tire anyone of war.
		if (result != CombatResult.Impossible && !attacker.owner.IsAtPeaceWith(defender.owner)) {
			WarWeariness.OnBattle(attacker.owner, defender.owner, result == CombatResult.AttackerKilled);
		}

		// Only kills count; retreats don't. The unit that fought last counts
		// for an army.
		if (result == CombatResult.DefenderKilled) {
			StartGoldenAgeIfEarned(attackerFighter, defenderFighter);
		} else if (result == CombatResult.AttackerKilled) {
			StartGoldenAgeIfEarned(defenderFighter, attackerFighter);
		}

		if ((result == CombatResult.AttackerKilled) || (result == CombatResult.DefenderKilled)) {
			var (dead, alive) = (result == CombatResult.AttackerKilled) ? (attacker, defender) : (defender, attacker);
			var aliveFighters = (result == CombatResult.AttackerKilled) ? defenderFighters : attackerFighters;
			Attitude.OnUnitKilled(dead.owner, alive.owner);
			VictoryPoints.OnUnitDefeated(EngineStorage.gameData, alive.owner, dead);
			if (alive.IsArmy()) {
				// Every member that fought may be promoted, and the civilization
				// now has a victorious army.
				alive.owner.hasVictoriousArmy = true;
				foreach (MapUnit fighter in aliveFighters.Where(f => f != alive))
					fighter.RollToPromote(dead);
			} else {
				// A leader can only come from a unit that was elite before the battle.
				alive.RollForLeader(dead, defending: alive == defender);
				alive.RollToPromote(dead);
			}
			await dead.animateAsync(MapUnit.AnimatedAction.DEATH);
			dead.RemoveFromPlay();
			alive.RollToEnslave(dead);
		}

		if (result.DefenderWon())
			defender.facingDirection = defenderOriginalDirection;

		// Surrender happens on the battlefield even if the defender has retreated.
		if (result.AttackerWon() && !attacker.HasHostileCombatDefender(battlefield))
			await attacker.CaptureOrDestroyNonCombatUnits(battlefield);

		return result;
	}

	private double DefenderRetreatChance(MapUnit attacker, IEnumerable<MapUnit> stack) {
		double chance = RetreatChance(attacker, false);
		if (chance == 0 || !IsCombatUnit() || location.HasCity() || location.IsWater()) return 0;
		// Only another defender of the same nation can cover its civilians.
		bool leavesCivilians = stack.Any(u => u.owner == owner && !u.IsLoaded() && !u.IsCombatUnit())
			&& !stack.Any(u => u != this && u.owner == owner && !u.IsLoaded() && u.IsCombatUnit() && u.CanDefendAgainst(attacker));
		return leavesCivilians ? 0 : chance;
	}

	private static TileDirection[] RetreatDirections(TileDirection attackDirection) => [
		attackDirection,
		attackDirection.RotatedClockwise45Degrees(),
		attackDirection.RotatedCounterClockwise45Degrees(),
	];

	// Where a defender that gets away from a battle goes: the square right
	// behind it or one of the two beside that one, the attacker coming from
	// the other side (Flintlock, C7 issue #274). It must be able to go there
	// without a fight, so not onto water, enemies or a foreign city. Ours:
	// the square straight back first, then the side square with fewer
	// enemies around it, so as not to retreat into another enemy's reach.
	internal TileDirection? RetreatDirection(TileDirection attackDirection) {
		return RetreatDirections(attackDirection)
			.Select((d, i) => (direction: d, order: i, tile: location.neighbors[d]))
			.Where(c => Tile.IsTileValid(c.tile) && !c.tile.IsWater() && CanEnterPeacefully(c.tile)
				// Checked here too, as a human may move freely into squares
				// it hasn't explored.
				&& c.tile.unitsOnTile.All(u => u.owner == owner)
				&& (!c.tile.HasCity() || c.tile.cityAtTile.owner == owner))
			.OrderBy(c => c.order == 0 ? 0 : 1)
			.ThenBy(c => c.tile.neighbors.Values.Count(n => n.unitsOnTile.Any(u => u.IsCombatUnit() && u.owner != owner && !u.owner.IsAtPeaceWith(owner))))
			.Select(c => (TileDirection?)c.direction)
			.FirstOrDefault();
	}

	// A unit that starts golden ages starts one for its owner by killing another civ's combat unit.
	// Barbarians and non-combat units (e.g. settlers, workers) don't count as the loser.
	internal static void StartGoldenAgeIfEarned(MapUnit winner, MapUnit loser) {
		if (winner.unitType.startsGoldenAge && loser.IsCombatUnit() && !loser.owner.isBarbarians) {
			winner.owner.TryStartGoldenAge();
		}
	}

	// Whether the tile still holds a combat unit hostile to this unit that is able to defend against it.
	private bool HasHostileCombatDefender(Tile tile) {
		return tile.unitsOnTile.Any(u => !u.IsLoaded() && u.IsCombatUnit() && u.CanDefendAgainst(this)
			&& (!u.owner.IsAtPeaceWith(owner) || CanFightWithoutWar(u)));
	}

	/// <summary>
	/// Handles the hostile non-combat units on a tile after this unit has taken control of it, one after the other:
	/// settlers become workers for this unit's owner, other units are captured if the owner knows their technology and
	/// can produce them, and everything else is destroyed. Barbarians never capture, they destroy everything.
	/// </summary>
	private async Task CaptureOrDestroyNonCombatUnits(Tile tile) {
		var attacker = this;
		bool canCapture = !attacker.owner.isBarbarians;

		// Iterate over a copy: RemoveFromPlay mutates tile.unitsOnTile, which would otherwise break the enumeration.
		foreach (MapUnit mu in tile.unitsOnTile.Where(u => !u.IsCombatUnit() && !u.owner.IsAtPeaceWith(attacker.owner)).ToList()) {
			Treaties.OnAttack(attacker.owner, mu.owner, tile, EngineStorage.gameData);
			// Await so each animation plays out, in order, before the unit is removed or changes hands.
			await mu.animateAsync(canCapture ? MapUnit.AnimatedAction.CAPTURE : MapUnit.AnimatedAction.DEATH);

			WarWeariness.OnLoss(mu.owner, attacker.owner);

			if (canCapture && mu.unitType.isFlag && ScenarioFlags.Enabled(EngineStorage.gameData)) {
				ScenarioFlags.Surrender(mu, attacker.owner);
				continue;
			}

			// Settler case, make workers equal to population cost
			if (canCapture && mu.unitType.isSettler) {
				GameData gameData = EngineStorage.gameData;
				// Use the cheapest worker the attacker is able to build.
				UnitPrototype workerProto = gameData.unitPrototypes
					.Where(p => p.isWorker && !p.unproducible && attacker.owner.HasRequiredTechnology(p))
					.OrderBy(p => p.shieldCost)
					.FirstOrDefault();
				if (workerProto != null) {
					for (int _ = 0; _ < Math.Max(mu.unitType.populationCost, 1); ++_) {
						MapUnit worker = gameData.SpawnUnit(attacker.owner, workerProto, mu.location);
						worker.nationality = mu.nationality;
					}
				} else {
					log.Warning("No worker prototype available to create from captured settler");
				}
				mu.RemoveFromPlay();
			}
			// If the attacker knows the tech to build this unit (not necessarily has the resources)
			// and its civ can produce it, we can capture. This includes workers. Leaders and
			// (empty) armies are never captured.
			else if (canCapture &&
				!mu.unitType.isLeader && !mu.IsArmy() &&
				attacker.owner.HasRequiredTechnology(mu.unitType) &&
				mu.unitType.producibleBy.Contains(attacker.owner.civilization)) {
				mu.ChangeOwner(attacker.owner);
			}
			// Otherwise, destroy the unit
			else mu.RemoveFromPlay();
		}
	}

	public async Task<City?> BuildCity(string cityName) {
		if (!canBuildCity()) {
			log.Warning($"can't build city at {location}");
			return null;
		}

		await animateAsync(MapUnit.AnimatedAction.BUILD);

		// TODO: Need to check somewhere that this unit is allowed to build a city on its current tile. Either do that here or in every caller
		// (probably best to just do it here).
		City city = CityInteractions.BuildCity(location, owner, cityName);
		this.RemoveFromPlay();

		return city;
	}

	// entry point for "manual" job assignment
	public void PerformTerraformAction(Terraform terraform) {
		if (!CanPerformTerraformAction(terraform)) {
			log.Warning($"can't perform {terraform.Name} by {this}");
			return;
		}
		WorkerJob = terraform;
		if (!BuildingRoute) automationTarget = null;

		if (terraform.Animation is AnimatedAction animation)
			animate(animation, AnimationEnding.Repeat);

		movementPoints.onConsumeAll();

		// See if this worker finished the job.
		var terraformProgress = this.SumWorkerProgress(this.location, this.WorkerJob);
		var turnProgress = this.location.GetCurrentUnaccountedJobProgress(terraform);
		var totalCost = (float)GetWorkerJobCost(this.location, this.WorkerJob);

		if (terraformProgress + turnProgress >= totalCost) {
			location.FinishWorkerJob(WorkerJob);
		}

		Wake();
		_ = PerformBusyAction();
	}

	public void BoardTransport(MapUnit t) {
		automationTarget = null;
		if (t == null) {
			// TODO: throw new System.Exception("Failed to find a transport to move to");
			log.Warning("Failed to find a transport to board");
			return;
		}
		t.Board(this);
		isFortified = true;

		if (this.owner.isHuman)
			new MsgUnitMoved(this).send();
	}

	public void UnboardTransport(MapUnit t) {
		if (t == null) {
			// TODO: throw new System.Exception("Failed to find the transport to unboard from");
			log.Warning("Failed to find a transport to unboard");
			return;
		}
		t.Unboard(this);
		Wake();
		if (this.owner.isHuman)
			new MsgUnitMoved(this).send();
	}

	public void TryBoardingTransportOnTile(Tile newLoc) {
		var enteringCity = newLoc.HasCity() && newLoc != location;
		if (enteringCity || !CanBoardTransportOnTile(newLoc))
			return;

		var t = SelectTransportToBoard(newLoc);
		BoardTransport(t);
	}

	public void TryUnboardingTransportToTile(Tile newLoc) {
		if (!CanUnboardTransportToTile(newLoc))
			return;

		var t = FindTransportToUnboard(this.location, this.loadedOnUnitId);
		UnboardTransport(t);
	}

	/// <summary>
	/// Boards unit into this transport
	/// </summary>
	/// <param name="mapUnit">The unit to load on a transport</param>
	private void Board(MapUnit mapUnit) {
		mapUnit.loadedOnUnitId = this.id;
		// Adding a slower member must not leave the formation above its new limit.
		if (IsArmy())
			movementPoints.reset(Math.Min(movementPoints.remaining, MaxMovementPoints()));
	}

	/// <summary>
	/// Unloads a unit from this transport
	/// </summary>
	/// <param name="mapUnit">The unit to unload from a transport</param>
	private void Unboard(MapUnit mapUnit) {
		mapUnit.loadedOnUnitId = null;
		// TODO: consume moves?
	}
}
