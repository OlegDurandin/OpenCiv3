using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json.Serialization;
using System.Threading.Tasks;
using C7Engine;
using C7GameData.Save;
using Serilog;
using static C7GameData.PlayerRelationship;

namespace C7GameData {
	/**
	 * A unit on the map.  Not to be confused with a unit prototype.
	 **/
	public partial class MapUnit {
		private static ILogger log = Log.ForContext<MapUnit>();
		public ID id { get; internal set; }
		public string name { get; internal set; }
		public Civilization nationality { get; set; }
		public UnitPrototype unitType { get; set; }
		public Player owner { get; set; }
		public Tile previousLocation { get; internal set; }
		private Tile currentLocation;

		public Tile location {
			get => currentLocation;
			set {
				previousLocation = location;
				currentLocation = value;
			}
		}
		public TilePath path { get; set; }

		public string experienceLevelKey;
		[JsonIgnore]
		public ExperienceLevel experienceLevel { get; set; }

		public MovementPoints movementPoints = new MovementPoints();
		public int hitPointsRemaining { get; set; }
		public int maxHitPoints {
			get {
				return this.experienceLevel.baseHitPoints + this.unitType.hpBonus;
			}
		}
		public bool isFortified { get; set; }

		public bool isAutomated { get; set; }
		internal Tile automationTarget;

		//sentry, etc. will come later.  For now, let's just have a couple things so we can cycle through units that aren't fortified.
		public int defensiveBombardsRemaining = 1;

		// Civ3 allows one attack (including bombardment) per turn, unless the
		// unit has the Blitz ability.
		public bool hasAttackedThisTurn;

		// A victory without a promotion guarantees one on the next win
		// in the same turn (CivFanatics Civ3 FAQ, "unit promotions").
		internal bool wonWithoutPromotion;

		public bool CanAttackThisTurn() {
			return !hasAttackedThisTurn || unitType.blitz;
		}

		public TileDirection facingDirection = TileDirection.SOUTHEAST;

		public float WorkerProgressTowardsJob { get; set; }
		public Terraform WorkerJob { get; set; }

		public FlagOrigin flagOrigin;
		public int barbarianTribe = BarbarianTribes.Nameless; // matters only for the barbarians' units
		public ID loadedOnUnitId { get; set; }

		public UnitAI currentAI;
		// A settler keeps its reserved landing site through a crossing and the turn ashore.
		internal Tile settlementTarget;

		public MapUnit(ID id) {
			this.id = id;
		}

		internal MapUnit() { }

		public static MapUnit NONE = new MapUnit(ID.None("unit"));

		public static bool IsMapUnitValid(MapUnit mapUnit) {
			return mapUnit != null && mapUnit != NONE;
		}

		public bool IsBusy() {
			return isFortified || onAirSuperiority || (path != null && path.PathLength() > 0) || WorkerJob != null || isAutomated;
		}

		public bool IsLandUnit() {
			return this.unitType.categories.Contains("Land");
		}
		public bool IsWaterUnit() {
			return this.unitType.categories.Contains("Sea");
		}

		// The movement points this unit gets each turn. Ships of Seafaring
		// civilizations "move faster": one extra point. Ships also gain the
		// bonus of their owner's wonders (see ShipMovementBonus). An army moves
		// one move faster than its slowest member.
		public int MaxMovementPoints() {
			if (IsArmy()) {
				return ArmyMovementPoints();
			}
			int movement = unitType.movement;
			if (IsWaterUnit() && owner != null) {
				if (owner.IsSeafaring()) {
					movement += 1;
				}
				movement += owner.ShipMovementBonus();
			}
			return movement;
		}
		public bool IsAirUnit() {
			return this.unitType.categories.Contains("Air");
		}

		public bool CanDefendOnLand() {
			if (IsArmy()) {
				return IsLandUnit() && IsCombatUnit();
			}
			return IsLandUnit() && unitType.defense > 0;
		}

		// An army is a combat unit as long as it has units in it.
		public bool IsCombatUnit() {
			if (IsArmy()) {
				return ArmyMembers().Count > 0;
			}
			return this.unitType.attack > 0 || this.unitType.defense > 0;
		}

		// Units in an army only move and fight with it.
		public bool CanBeActive() {
			return !this.IsBusy() && this.movementPoints.canMove && !this.IsInArmy();
		}

		// Hands the unit to another player, keeping its nationality.
		public void ChangeOwner(Player newOwner) {
			Player previousOwner = owner;
			// Detach the unit from its previous owner's AI and unit list.
			if (currentAI != null) {
				currentAI.UpdateOnDeath();
				currentAI = null;
			}
			settlementTarget = null;
			automationTarget = null;
			previousOwner.units.Remove(this);
			owner = newOwner;
			newOwner.AddUnit(this);

			previousOwner.tileKnowledge.RecomputeActiveTiles();
			newOwner.tileKnowledge.RecomputeActiveTiles();
		}

		internal bool RequiresSupport() => unitType.requiresSupport && !IsCaptive();

		public bool IsCaptive() {
			return !string.Equals(this.nationality.name, this.owner.civilization.name, StringComparison.CurrentCultureIgnoreCase);
		}

		// Armies carry units too, even though their units can't unload, and
		// carriers carry planes.
		public bool CanTransport() {
			return this.unitType.capacity > 0
				&& (this.unitType.actions.Contains(UnitAction.Unload) || this.IsArmy() || this.unitType.canCarryAircraft);
		}

		public bool IsLoadable() {
			return this.unitType.actions.Contains(UnitAction.Load);
		}

		public bool IsLoaded() {
			return this.loadedOnUnitId != null;
		}

		public bool IsLoadedIn(MapUnit transport) {
			return transport.id == this.loadedOnUnitId;
		}

		public override string ToString() {
			if (this != NONE) {
				return $"{this.owner} {this.GetDisplayName()} at [{this.location.XCoordinate}, {this.location.YCoordinate}] " +
					   $"with {this.movementPoints.getMixedNumber()} MP and {this.hitPointsRemaining} HP, id = {id}";
			} else {
				return "This is the NONE unit";
			}
		}

		public string GetDisplayName() {
			return this.IsCaptive()
				? $"{Translation.Tr(this.name)} ({Translation.Tr(this.nationality.name)})"
				: Translation.Tr(this.name);
		}

		// TODO: best move this to lua at some point
		public string GetArtName() {
			if (this.unitType.art.mainArt.variations != null) {
				if (this.unitType.isWorker && this.IsCaptive()) {
					if (this.unitType.art.mainArt.variations.FirstOrDefault(s => s.Key.EndsWith("SLAVE")).Value != null)
						return this.unitType.art.mainArt.variations.First(s => s.Key.EndsWith("SLAVE")).Value;
				}

				// Scientific leaders have their own art.
				if (this.IsScientificLeader() && this.unitType.art.mainArt.variations.TryGetValue("SCI", out var scientistArt))
					return scientistArt;

				if (this.unitType.art.mainArt.variations.TryGetValue($"{this.owner.eraCivilopediaName}", out var value))
					return value;
			}

			return this.unitType.art.mainArt.defaultName;
		}

		public string Describe() {
			UnitPrototype type = this.unitType;
			if (IsArmy()) {
				// "Army 2/3 (7/9) (1)": units in it, hit points, movement.
				string moves = (EngineStorage.uiControllerID == this.owner.id ? $"{this.movementPoints.getMixedNumber()}/" : "") + MaxMovementPoints();
				string hp = IsCombatUnit() ? $" ({CombatHitPoints()}/{CombatMaxHitPoints()})" : "";
				return $"{Translation.Tr(this.name)} {ArmyMembers().Count}/{Capacity()}{hp} ({moves})";
			}
			string exp = this.IsCombatUnit() ? Translation.Tr(this.experienceLevel.displayName) : "";
			string hPDesc = ((type.attack > 0) || (type.defense > 0)) ? $" ({this.hitPointsRemaining}/{this.maxHitPoints})" : "";
			string name = Translation.Tr(this.name);
			string displayName = this.IsCaptive() ? $" ({Translation.Tr(this.nationality.adjective, Translation.AdjectiveContext)}) {name}" : $" {name}";
			string attackDesc = (type.bombard > 0) ? $"{type.attack}({type.bombard})" : type.attack.ToString();
			string stats = $" ({attackDesc}.{type.defense}.{(EngineStorage.uiControllerID == this.owner.id ? $"{this.movementPoints.getMixedNumber()}/" : "")}{MaxMovementPoints()})";
			return $"{exp}{hPDesc}{displayName}{stats}".Trim();
		}

		// TODO: The contents of this enum are copy-pasted from UnitAction in Civ3UnitSprite.cs. We should unify these so we don't have two different
		// but virtually identical enums.
		public enum AnimatedAction {
			BLANK,
			DEFAULT,
			WALK,
			RUN,
			ATTACK1,
			ATTACK2,
			ATTACK3,
			DEFEND,
			DEATH,
			DEAD,
			FORTIFY,
			FORTIFYHOLD,
			FIDGET,
			VICTORY,
			TURNLEFT,
			TURNRIGHT,
			BUILD,
			ROAD,
			MINE,
			IRRIGATE,
			FORTRESS,
			CAPTURE,
			JUNGLE,
			FOREST,
			PLANT
		}

		public struct Appearance {
			public AnimatedAction action;
			public TileDirection direction;
			public float progress; // Varies 0 to 1
			public float offsetX, offsetY; // Offset is in grid cells from the unit's location
			public AnimationEnding ending;

			// When true, indicates that the animation is still playing (f.e. a unit is still running between tiles) so the UI shouldn't yet
			// autoselect another unit.
			public bool DeservesPlayerAttention() {
				// TODO: Special rules for different animations. We don't need to see workers do their thing but we do want to watch units
				// move. IMO we should also not show units fortifying even though I know the original game does.
				// This may also be the culprit behind why we can fortify a unit that is in motion.
				if (ending == AnimationEnding.Repeat) {
					return false;
				}
				return progress < 1.0;
			}
		}

		private const int JOB_PROGRESS_WORKER = 2;
		private const int JOB_PROGRESS_SLAVE = 1;

		private static int GetWorkerJobCost(Tile tile, Terraform workerJob) {
			// For the movement cost multiplier, see note 7
			// (https://apolyton.net/forum/civilization-series/civilization-iii/59815-civilization-iii-bic-file-format-2nd-thread?p=1362768#post1362768)
			// For example, clearing a forest has a cost of 4, but with a normal
			// worker that would take 2 turns. In order for the job to take the
			// expected 4 turns we need to multiply by the movement cost of the
			// terrain. This also makes roading hills/mountains more expensive.
			return tile.overlayTerrainType.movementCost * workerJob.TurnsToComplete;
		}

		public async Task animateAsync(AnimatedAction action, AnimationEnding ending = AnimationEnding.Stop) {
			var animationsEnabled = EngineStorage.animationsEnabled && !EngineStorage.gameData.observerMode;
			var skipAnimations = SkipAnimations(action);

			if (animationsEnabled && !skipAnimations) {
				var msg = new MsgStartUnitAnimation(this, action, ending);
				msg.send();

				await EngineStorage.WaitForAnimationFinished(msg.animationId);
			}
			if (this.owner.isHuman)
				new MsgUnitMoved(this).send();
		}

		public void animate(AnimatedAction action, AnimationEnding ending = AnimationEnding.Stop) {
			_ = animateAsync(action, ending);
		}

		private bool SkipAnimations(AnimatedAction action) {
			if (action != AnimatedAction.RUN) return false;

			// as soon as we move, the tile we were just on becomes the previous tile
			var isOnRailroad = Tile.IsTileValid(this.previousLocation) && this.previousLocation.HasRailroad();
			if (!isOnRailroad) return false;

			// and the tile we are moving towards, becomes the current tile
			var movingOnRailroad = Tile.IsTileValid(this.location) && this.location.HasRailroad();
			if (!movingOnRailroad) return false;

			var canMoveFreely = Player.CanMoveFreely(this.owner, this.previousLocation, this.location);
			if (!canMoveFreely) return false;

			return true;
		}

		public void ResetFacingDirection() {
			facingDirection = TileDirection.SOUTHEAST;
		}

		public IEnumerable<StrengthBonus> ListStrengthBonusesVersus(MapUnit opponent, CombatRole role, TileDirection? attackDirection) {
			GameData gD = EngineStorage.gameData;

			if (opponent?.owner?.civilization is { isBarbarian: true } && !owner.isBarbarians) {
				int percent = owner.PersonalDifficulty(gD).AttackBonusAgainstBarbarians;
				if (percent != 0)
					yield return new StrengthBonus("Difficulty vs barbarians", percent / 100.0);
				if (WonderEffects.DoublesCombatVersusBarbarians(owner))
					yield return WonderEffects.VersusBarbariansBonus;
			}

			// An actual attack checks radar coverage at the target. A unit
			// inspection without a direction reports its current square.
			Tile battlefield = role.Attacking() && attackDirection != null && opponent?.unitType != null
				? opponent.location : location;
			if (role is not (CombatRole.DefensiveBombardDefense or CombatRole.BombardDefense)
					&& Installations.UnderRadar(owner, battlefield)) {
				yield return Installations.RadarTowerBonus;
			}

			if (role == CombatRole.Attack && unitType.amphibious && IsLandUnit()
					&& location.IsWater() && opponent?.location?.IsLand() == true)
				yield return new StrengthBonus("Amphibious assault", 0.25);

			// A supporting shot ignores the attacker's terrain and fortifications.
			if (role == CombatRole.DefensiveBombardDefense) yield break;

			if (role.Defending()) {
				// Units in an army are fortified when the army is.
				if (IsInArmy() ? Carrier().isFortified : isFortified)
					yield return gD.fortificationBonus;

				yield return location.overlayTerrainType.defenseBonus;

				foreach (StrengthBonus sb in location.overlays.GetDefenseBonuses()) {
					yield return sb;
				}

				if (role == CombatRole.Defense && (attackDirection is TileDirection dir) && location.HasRiverCrossing(dir.Reversed()))
					yield return gD.riverCrossingBonus;

				if (location.cityAtTile != null) {
					// Inspection without a selected attacker passes MapUnit.NONE.
					bool navalAttack = opponent?.unitType != null && opponent.IsWaterUnit();
					foreach (StrengthBonus sb in location.cityAtTile.GetDefenseBonuses(navalAttack)) {
						yield return sb;
					}
				}
			}
		}

		public double StrengthVersus(MapUnit opponent, CombatRole role, TileDirection? attackDirection) {
			return BaseCombatStrength(role) * StrengthBonus.ListToMultiplier(ListStrengthBonusesVersus(opponent, role, attackDirection));
		}

		public bool CanDefendAgainst(MapUnit attacker) {
			// Units in an army defend through the army.
			if (IsInArmy()) {
				return false;
			}
			//Basically, unit type must match.  Sea/air units in a city/airfield can't defend against land units.
			//Land units on a boat or planes on a carrier can't defend against boats.  Anti-air is another category that should be checked before the direct combat.
			//Potential future hybrid units that have multiple categories (e.g. amphibious vehicles) may contain more than one category.
			if (attacker.unitType.categories.Contains("Land") && !unitType.categories.Contains("Land")) {
				return false;
			}
			if (attacker.unitType.categories.Contains("Sea") && !unitType.categories.Contains("Sea")) {
				return false;
			}
			if (attacker.unitType.categories.Contains("Air") && !unitType.categories.Contains("Air")) {
				return false;
			}
			return true;
		}

		// Answers the question: if "opponent" is attacking the tile that this unit is standing on, does this unit defend instead of "otherDefender"?
		// Note that otherDefender does not necessarily belong to the same civ as this  Under standard Civ 3 rules you can't have units belonging
		// to two different civs on the same tile, but we don't want to assume that. In that case, whoever is an enemy of "opponent" should get
		// priority. Otherwise it's just whoever is stronger on defense.
		public bool HasPriorityAsDefender(MapUnit otherDefender, MapUnit opponent) {
			Player opponentPlayer = opponent.owner;
			bool weAreEnemy           = !opponentPlayer?.IsAtPeaceWith(owner) ?? false;
			bool otherDefenderIsEnemy = !opponentPlayer?.IsAtPeaceWith(otherDefender.owner) ?? false;

			if (weAreEnemy && !otherDefenderIsEnemy)
				return true;
			if (otherDefenderIsEnemy && !weAreEnemy)
				return false;

			double ourTotalStrength = DefensiveValue(opponent);
			double theirTotalStrength = otherDefender.DefensiveValue(opponent);
			return ourTotalStrength > theirTotalStrength;
		}


		public void RollToPromote(MapUnit opponent) => RollToPromote(opponent, GameData.rng);

		internal void RollToPromote(MapUnit opponent, Random random) {
			// Barbarians can't promote.
			if (owner.isBarbarians) {
				return;
			}

			double promotionChance = experienceLevel.promotionChance;
			if (opponent.owner.isBarbarians)
				promotionChance /= 2.0;
			if (owner.IsMilitaristic())
				promotionChance *= 2;
			if (EngineStorage.gameData.GetExperienceLevelAfter(experienceLevel) == null)
				return;

			// Army members roll normally even after consecutive victories.
			bool inArmy = IsInArmy();
			if ((inArmy || !wonWithoutPromotion) && random.NextDouble() >= promotionChance) {
				wonWithoutPromotion = !inArmy;
				return;
			}
			string previousRank = Translation.Tr(experienceLevel.displayName);
			if (Promote()) {
				string message = Translation.TrFormat("Our {0} {1} is now a {2}!", previousRank, Translation.Tr(this.name), Translation.Tr(this.experienceLevel.displayName));
				new MsgShowTemporaryPopup(this.owner.id, message, this.location).send();
				animate(AnimatedAction.VICTORY);
			}
		}

		public bool Promote() {
			ExperienceLevel nextLevel = EngineStorage.gameData.GetExperienceLevelAfter(experienceLevel);
			if (nextLevel != null) {
				int damage = maxHitPoints - hitPointsRemaining;
				experienceLevelKey = nextLevel.key;
				experienceLevel = nextLevel;
				hitPointsRemaining = Math.Max(1, maxHitPoints - damage);
				wonWithoutPromotion = false;
				return true;
			}

			return false;
		}

		// A fast unit fighting a slow one can withdraw on reaching one HP.
		// Fast against fast nobody does. The chance is its experience
		// level's retreat bonus over 50 plus the opponent's (Flintlock, from
		// the game's code: C7 issue #274 and the C3X thread on CivFanatics;
		// it matches the players' measurements): 50% between two regulars,
		// 79% for an elite against a conscript.
		public double RetreatChance(MapUnit opponent, bool isAttacking) {
			if (owner.isBarbarians || IsArmy() || MaxMovementPoints() <= 1 || opponent.MaxMovementPoints() > 1) {
				return 0.0;
			}
			double own = experienceLevel.retreatChance;
			double theirs = opponent.experienceLevel?.retreatChance ?? 0;
			return Math.Min(1.0, own / (0.5 + theirs));
		}

		internal TileDirection GetAttackAnimationDirection(TileDirection attackDirection) {
			return unitType.rotateBeforeAttack ? attackDirection.RotatedCounterClockwise90Degrees() : attackDirection;
		}

		internal TileDirection GetDefenseAnimationDirection(TileDirection attackDirection) {
			return GetAttackAnimationDirection(attackDirection.Reversed());
		}

		// How many hit points this unit regains when it rests a turn on the
		// given tile. Per the Civ3 manual:
		// - Units heal faster in cities, and in one of our cities a Barracks
		//   (ground), Harbor (sea) or Airport (air) restores them to full
		//   strength in a single turn.
		// - Units don't heal inside the borders of a foreign civilization,
		//   except army members or with a wonder allowing it (Battlefield Medicine).
		// - Ships only heal in cities.
		public int HealRateAt(Tile location) {
			GameData gD = EngineStorage.gameData;
			// An airfield is to planes what a city with an airport is (ours).
			if (IsAirUnit() && location.IsAirfieldOf(owner)) {
				return maxHitPoints;
			}
			City city = location.cityAtTile;
			bool inFriendlyCity = (city != null) && (city != City.NONE) && owner.IsAtPeaceWith(city.owner);
			if (inFriendlyCity) {
				if (city.owner == owner && city.HasTrainingFacility(this)) {
					return maxHitPoints;
				}
				return gD.healRateInCity;
			}
			if (IsWaterUnit())
				return 0;

			Player territoryOwner = location.OwningPlayer();
			if (territoryOwner == null) {
				return gD.healRateInNeutralField;
			}
			if (territoryOwner == owner) {
				return gD.healRateInFriendlyField;
			}
			if (owner.OwnsBuilding(b => b.HasWonderFlag(SaveBuilding.WonderFlag.AllowsEnemyTerritoryHealing))) {
				return IsInArmy() ? 2 * gD.healRateInNeutralField : gD.healRateInNeutralField;
			}
			if (IsInArmy()) {
				return gD.healRateInNeutralField;
			}
			return gD.healRateInHostileField;
		}

		public enum Intent {
			Disabled,         // do nothing, don't move
			MoveFreely,       // enter tile
			Fight,            // move and fight an enemy unit, capture city/unit, pillage freely, etc
			Load,             // load a unit on a friendly transport on this tile
			Unload,           // unload a unit from a transport on this tile
			NoticeUnit,       // a unit that can't attack tries to move on another owner's unit tile
			NoticeCity,       // a unit that can't attack tries to move on another owner's city tile
			NoticeAlliance,   // a combat unit tries to move on an ally's city/unit tile
			WarDeclaration,   // a combat unit tries to move on another owner's city/unit tile (TODO: pillage non-enemy road/colony etc for example)
		}

		/// <summary>
		/// Returns a unit's intent trying to move in on a tile.
		/// </summary>
		/// <param name="tile"></param>
		/// <returns></returns>
		// private Intent ResolveIntent(Tile tile, bool tset = false) {
		private Intent ResolveIntent(Tile tile) {
			if (!Tile.IsTileValid(tile))
				return Intent.Disabled;

			// Units in an army only move with it.
			if (IsInArmy())
				return Intent.Disabled;

			// Terrain can be impassable to every unit (e.g. some mods'
			// deserts) or only to some of them (mountains, jungle, marsh and
			// volcano are impassable to wheeled units, unless the tile is
			// roaded). A barbarian camp tile stays enterable either way, like a
			// city, so the camp's garrison can move out and back in.
			if (TerrainBlocksEntry(tile))
				return Intent.Disabled;

			var unitOwner = this.owner;

			// TODO: Perhaps this is not sufficient, but it is for now,
			// since otherwise we can move air units on land and sea
			if (this.IsAirUnit())
				return Intent.Disabled;

			// An ICBM stays in the city that built it.
			if (this.unitType.immobile)
				return Intent.Disabled;

			if (unitOwner.isHuman && !unitOwner.HasExploredTile(tile))
				return Intent.MoveFreely;

			var hasOwnCity = HasOwnCity(tile, unitOwner);

			// Keep land units on land and sea units on water
			if (this.IsWaterUnit() && tile.IsLand()) {
				if (hasOwnCity) return Intent.MoveFreely;

				return Intent.Disabled;
			}

			if (this.CanBoardTransportOnTile(tile))
				return Intent.Load;

			if (this.CanUnloadToTile(tile))
				return Intent.Unload;

			if (this.IsLandUnit() && !tile.IsLand())
				return Intent.Disabled;

			var hasForeignCity = HasForeignCity(tile, unitOwner);
			var isHumanOwner = this.owner.isHuman;
			var isActiveTile = this.owner.tileKnowledge.isActiveTile(tile);

			// A* probes many empty squares. Terrain and transport rules have
			// already run, and there is nothing here to fight or negotiate with.
			if (!isHumanOwner && tile.unitsOnTile.Count == 0
					&& tile.cityAtTile == null && !tile.HasBarbarianCamp() && ForeignHolder(tile) == null)
				return Intent.MoveFreely;

			if (isHumanOwner && !isActiveTile && hasForeignCity) {
				return Intent.Disabled;
			}

			if (isHumanOwner && !isActiveTile) {
				return Intent.MoveFreely;
			}

			// A unit can't enter a square holding foreign units it can't see,
			// such as a submarine; the move is blocked.
			if (tile.unitsOnTile.Any(u => u.owner != unitOwner && !u.IsVisibleTo(unitOwner))) {
				return Intent.Disabled;
			}

			var hasHostileUnits = HasHostileUnits(tile, unitOwner);
			var hasForeignUnits = HasForeignUnits(tile, unitOwner);
			var foreignOwner = ForeignOwner(tile, unitOwner);
			var hasHostileCity = HasHostileCity(tile, unitOwner);
			var cityOwner = tile.cityAtTile?.owner;
			var hasBarbCamp = tile.HasBarbarianCamp();
			var holder = ForeignHolder(tile);
			// Conquests lets only units with an attack value enter another
			// civilization's city or holding, a camp or a square with its units,
			// even when nobody defends it. A defense value alone isn't enough.
			var canAttack = this.CanAttack();
			var distanceToTile = this.location.DistanceTo(tile);

			if (isHumanOwner && (hasForeignCity || hasHostileCity || hasForeignUnits || hasHostileUnits || holder != null) && distanceToTile > 1) {
				return Intent.Disabled;
			}

			if (!canAttack) {
				if (hasForeignUnits || hasHostileUnits) {
					return Intent.NoticeUnit;
				}
				if (hasForeignCity || hasHostileCity || hasBarbCamp || holder != null) {
					return Intent.NoticeCity;
				}
			}

			// TODO: add check for when we want to pillage something

			// Civilopedia: marines (amphibious units) are trained to land from a
			// transport onto enemy cities and enemy-occupied squares. Other units
			// can't attack from a ship.
			bool attackingFromShip = IsLoaded() && !location.IsLand();
			if (attackingFromShip && !unitType.amphibious
				&& (hasHostileUnits || hasHostileCity || hasForeignUnits || hasForeignCity || holder != null
					|| (hasBarbCamp && !unitOwner.isBarbarians))) {
				return Intent.Disabled;
			}

			if (canAttack) {
				// Even an enemy's units on someone else's colony can't be attacked
				// without a war over the colony.
				if (holder != null && !AtWar(unitOwner, holder) && !unitType.hiddenNationality) {
					if (distanceToTile != 1) {
						return Intent.Disabled;
					}
					return EngineStorage.gameData.AreInLockedPeace(unitOwner, holder)
						? Intent.NoticeAlliance : Intent.WarDeclaration;
				}
				if (hasHostileUnits || hasHostileCity) {
					return Intent.Fight;
				}
				if (hasForeignUnits) {
					if (distanceToTile == 1) {
						if (CanAttackWithoutWar(tile)) {
							return Intent.Fight;
						}
						if (EngineStorage.gameData.AreInLockedPeace(unitOwner, foreignOwner)) {
							return Intent.NoticeAlliance;
						}
						return Intent.WarDeclaration;
					}

					if (isActiveTile) {
						return Intent.Disabled;
					}
				}
				if (hasForeignCity) {
					if (distanceToTile == 1) {
						if (EngineStorage.gameData.AreInLockedPeace(unitOwner, cityOwner)) {
							return Intent.NoticeAlliance;
						}
						return Intent.WarDeclaration;
					}
					return Intent.Disabled;
				}
				if (holder != null) {
					return Intent.Fight;
				}
			}

			return Intent.MoveFreely;
		}

		private bool TerrainBlocksEntry(Tile tile) => tile.IsImpassableTo(unitType) && !tile.HasBarbarianCamp();

		public bool CanEnterPeacefully(Tile tile) {
			return CanEnterPeacefully(tile, out _);
		}
		public bool CanEnterPeacefully(Tile tile, out Intent intent) {
			intent = this.ResolveIntent(tile);
			return intent == Intent.MoveFreely || intent == Intent.Load || intent == Intent.Unload;
		}

		public bool CanEnter(Tile tile) {
			return CanEnter(tile, out _);
		}
		public bool CanEnter(Tile tile, out Intent intent) {
			var canEnterPeacefully = CanEnterPeacefully(tile, out var it);
			intent = it;
			return canEnterPeacefully || it == Intent.Fight;
		}

		public bool CanEnterForcefully(Tile tile) {
			return CanEnterForcefully(tile, out _);
		}
		public bool CanEnterForcefully(Tile tile, out Intent intent) {
			var canEnter = CanEnter(tile, out var it);
			intent = it;
			return canEnter || it == Intent.WarDeclaration;
		}

		private bool CanBoardTransportOnTile(Tile tile) {
			if (!IsLoadable() || tile.unitsOnTile.Count == 0)
				return false;

			var availableTransports = tile.unitsOnTile.Where(u => u.CanTransport());
			foreach (var transport in availableTransports) {
				if (CanBoard(transport, tile))
					return true;
			}

			return false;
		}

		// Whether this unit can board the transport on the tile. Units only
		// join an army on purpose, never by walking onto its tile, and only in
		// one of their owner's cities.
		private bool CanBoard(MapUnit transport, Tile tile) {
			if (!transport.CanLoad(this))
				return false;
			if (transport.IsArmy())
				return tile == location && HasOwnCity(tile, owner);
			return true;
		}

		private bool CanUnboardTransportToTile(Tile tile) {
			return IsLoadable() && IsLoaded() && tile.IsLand();
		}

		/// <summary>
		/// The transports on the tile that this unit can board, best candidate first.
		/// </summary>
		public List<MapUnit> GetTransportsToBoard(Tile tile) {
			// Sort candidates by free capacity, but prefer transports that already have units
			return tile.unitsOnTile
				.Where(u => u.owner == this.owner)
				.Where(u => u.CanTransport() && CanBoard(u, tile))
				.OrderBy(t => t.IsEmpty())                             // 1. fill non-empty first
				.ThenByDescending(t => t.Capacity())                   // 2. then by overall capacity
				.ThenBy(t => t.FreeCapacity() - t.Capacity())          // 3. then by #loaded
				.ToList();
		}

		private MapUnit SelectTransportToBoard(Tile tile) {
			// TODO: Let the human player choose when moving onto a tile with several transports
			return GetTransportsToBoard(tile).FirstOrDefault();
		}

		private MapUnit FindTransportToUnboard(Tile tile, ID transport) {
			return tile.unitsOnTile.FirstOrDefault(t => t.id == transport);
		}

		private bool CanLoad(MapUnit mapUnit) {
			if (owner != mapUnit.owner)
				return false;

			if (!mapUnit.IsLoadable())
				return false;

			if (mapUnit == this || mapUnit.IsInArmy() || (IsArmy() && IsLoaded()))
				return false;
			var hasRoom = FreeCapacity() >= mapUnit.TransportSlots();

			if (IsArmy())
				return hasRoom && mapUnit.CanJoinArmy() && !mapUnit.IsLoaded();

			// Carriers take planes, submarines that carry tactical missiles
			// take only those (manual p.102), and other transports land units.
			var suitableUnit = unitType.canCarryAircraft ? mapUnit.IsAirUnit()
				: unitType.canCarryTacticalMissiles ? mapUnit.unitType.tacticalMissile
				: mapUnit.IsLandUnit();
			if (unitType.canCarryFootUnitsOnly && !mapUnit.unitType.footSoldier)
				suitableUnit = false;
			return hasRoom && suitableUnit;
		}

		// TODO: Transport chaining
		// TODO: Amphibious assault

		private bool CanUnloadToTile(Tile tile) {
			if (!CanTransport())
				return false;

			// Armies only let their units go if their unit type can unload.
			if (IsArmy() && !unitType.actions.Contains(UnitAction.Unload))
				return false;

			var isValidLanding = tile.IsLand();
			return !IsEmpty() && isValidLanding;
		}

		// An embarked army occupies one berth for the formation and one
		// for each member. Its members stay attached to the army.
		public int TransportSlots() => IsArmy() ? 1 + ArmyMembers().Count : 1;

		public int FreeCapacity() =>
			Capacity() - location.unitsOnTile.Where(u => u.IsLoadedIn(this)).Sum(u => u.TransportSlots());

		public bool CanUnloadHere() => !IsLoaded() && location.cityAtTile?.owner == owner && CanUnloadToTile(location);

		public bool IsEmpty() => unitType.capacity > 0 && FreeCapacity() == Capacity();
		public bool IsFull() => unitType.capacity > 0 && FreeCapacity() <= 0;

		internal static bool HasHostileUnits(Tile tile, Player player) {
			foreach (MapUnit other in tile.unitsOnTile) {
				if (player != other.owner && AtWar(player, other.owner) && other.IsVisibleTo(player))
					return true;
			}
			return false;
		}
		private static bool HasForeignUnits(Tile tile, Player player) {
			foreach (MapUnit other in tile.unitsOnTile) {
				if (player != other.owner && other.IsVisibleTo(player))
					return true;
			}
			return false;
		}

		private static Player ForeignOwner(Tile tile, Player player) {
			return tile.unitsOnTile.FirstOrDefault(u => u.IsVisibleTo(player))?.owner;
		}

		private static bool HasHostileCity(Tile tile, Player player) {
			return tile.HasCity() && AtWar(player, tile.cityAtTile.owner);
		}
		private static bool HasForeignCity(Tile tile, Player player) {
			return tile.HasCity() && tile.cityAtTile.owner != player;
		}
		private static bool HasOwnCity(Tile tile, Player player) {
			return tile.HasCity() && tile.cityAtTile.owner == player;
		}

		private float SumWorkerProgress(Tile tile, Terraform workerJob) {
			float result = 0;
			foreach (MapUnit unit in tile.unitsOnTile) {
				if (unit.WorkerJob == workerJob) {
					result += unit.WorkerProgressTowardsJob;
				}
			}
			return result;
		}

		public int TurnsToCompleteTerraform(Terraform t) => TurnsToCompleteTerraform(t, 0);

		internal int TurnsToCompleteTerraform(Terraform t, float extraSpeed) {
			// Figure out how much work remains to do on this particular job.
			float remainingTerraformCost = GetWorkerJobCost(location, t) - SumWorkerProgress(location, t);

			// Figure out how fast all of the workers doing this particular
			// terraform will work.
			float combinedWorkerSpeed = this.workerSpeed() + extraSpeed;
			foreach (MapUnit unit in location.unitsOnTile.Where(u => u.id != this.id)) {
				if (unit.WorkerJob == t) {
					combinedWorkerSpeed += unit.workerSpeed();
				}
			}

			// Divide the two, rounding up.
			return combinedWorkerSpeed > 0 ? (int)Math.Ceiling(remainingTerraformCost / combinedWorkerSpeed) : 0;
		}

		public bool canBuildCity() {
			if (!unitType.actions.Contains(UnitAction.BuildCity)) {
				return false;
			}
			if (location.HasCity() || !location.IsAllowCities()) {
				return false;
			}
			return location.neighbors.Values.All(tile => !tile.HasCity());
		}

		public bool CanPerformTerraformAction(Terraform terraform) {
			return CanPerformTerraformAction(terraform, location);
		}

		public bool CanPerformTerraformAction(Terraform terraform, Tile tile) {
			if (unitType.workerStrength <= 0) return false;
			var containsTerraform = unitType.terraformActions.Contains(terraform);
			var meetsRequirements = terraform.MeetsRequirements(owner, tile);
			// Pollution can fall on a city's own square; it's the only work
			// done there.
			var hasCity = tile.HasCity() && !terraform.CleansPollution();
			return containsTerraform && meetsRequirements && !hasCity;
		}

		public float workerSpeed() {
			float progressPerTurn = this.IsCaptive() ? JOB_PROGRESS_SLAVE : JOB_PROGRESS_WORKER;
			progressPerTurn *= unitType?.workerStrength ?? 1f;
			if (owner.IsIndustrious()) {
				progressPerTurn *= 1.5f;
			}
			if (owner.government != null) {
				progressPerTurn *= owner.government.WorkerSpeedMultiplier();
			}
			return owner.KnowsAdvance(t => t.DoublesWorkerRate) ? progressPerTurn * 2 : progressPerTurn;
		}

		public void resetWorkerJob() {
			WorkerJob = null;
			WorkerProgressTowardsJob = 0;
			animate(AnimatedAction.BLANK, AnimationEnding.Repeat);
		}

		public bool canAutomate() {
			return unitType.actions.Contains(UnitAction.Automate);
		}

		// Civ3's Shift-D: the worker cleans up pollution and nothing else.
		public bool CanAutomatePollutionCleanup() {
			return canAutomate() && unitType.terraformActions.Any(t => t.CleansPollution());
		}

		public bool canExplore() {
			return unitType.actions.Contains(UnitAction.Explore);
		}

		public List<Terraform> GetAvailableTerraforms() {
			return EngineStorage.gameData.Terraforms.Where(CanPerformTerraformAction).ToList();
		}

		/**
		 * Helper function to get the available actions for a unit
		 * based on what terrain it is on.
		 **/
		public List<UnitAction> GetAvailableActions() {
			List<UnitAction> result = new();

			// Eventually, we should look this up somewhere to see what all actions we have (and mods might add more)
			// For now, this is still an improvement over the last iteration.
			UnitAction[] implementedActions = { UnitAction.Hold, UnitAction.Wait, UnitAction.Fortify, UnitAction.Disband, UnitAction.Goto, UnitAction.Bombard };
			foreach (UnitAction action in implementedActions) {
				if (unitType.actions.Contains(action)) {
					result.Add(action);
				}
			}

			if (canBuildCity()) {
				result.Add(UnitAction.BuildCity);
			}
			if (Colonies.CanBuildColony(this)) {
				result.Add(UnitAction.BuildColony);
			}
			if (Sacrifice.Culture(this) > 0) result.Add(UnitAction.Sacrifice);
			if (Colonies.CanJoinCity(this)) {
				result.Add(UnitAction.JoinCity);
			}
			if (canExplore()) {
				result.Add(UnitAction.Explore);
			}
			if (canAutomate()) {
				result.Add(UnitAction.Automate);
			}
			if (CanSentry()) {
				result.Add(UnitAction.Sentry);
				result.Add(UnitAction.SentryEnemyOnly);
			}
			if (CanAutomatePollutionCleanup()) {
				result.Add(UnitAction.AutomatePollution);
			}
			if (CanPillage()) {
				result.Add(UnitAction.Pillage);
			}
			if (UnitUpgrade.Target(EngineStorage.gameData, this) != null) {
				result.Add(UnitAction.Upgrade);
			}
			if (AirliftDestinations().Any()) {
				result.Add(UnitAction.Airlift);
			}
			if (!IsAirUnit() && CanAirdrop()) {
				result.Add(UnitAction.Airdrop);
			}

			if (CanBoardTransportOnTile(this.location) && this.loadedOnUnitId == null) {
				result.Add(UnitAction.Load);
			}
			if (CanUnloadHere()) {
				result.Add(UnitAction.Unload);
			}
			if (CanBuildArmy()) {
				result.Add(UnitAction.BuildArmy);
			}
			if (CanHurryBuilding()) {
				result.Add(UnitAction.HurryBuilding);
			}
			if (CanStartScienceAge()) {
				result.Add(UnitAction.ScienceAge);
			}
			result.AddRange(AvailableAirMissions());

			return result;
		}
	}
}
