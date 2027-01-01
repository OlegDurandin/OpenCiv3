using System.Collections.Generic;
using System.Linq;
using System.Text.Json.Serialization;

namespace C7GameData.Save {

	public class SaveUnit : IHasID {
		public ID id { get; set; }
		public string name;
		public string nationality;
		public string prototype;
		public ID owner;
		public TileLocation previousLocation = new TileLocation();
		public TileLocation currentLocation;
		public List<TileLocation> path;
		public bool peacefulPath;
		public System.Guid? moveGroup;
		public int hitPointsRemaining;
		public float movePointsRemaining;
		// Only for Civ3 imports awaiting the owner's wonders or army members.
		// Native saves record the actual remaining movement instead.
		public float? civ3MovementSpent;
		public string action; // "fortified", "airSuperiority", "sentry" or "sentryEnemyOnly"
		public TileDirection facingDirection = TileDirection.SOUTHEAST;
		public string experience;
		public float WorkerProgressTowardsJob;
		public ID WorkerJob;
		public FlagOrigin flagOrigin;
		[JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
		public int? barbarianTribe;
		public ID loadedOnUnitId;
		public TileLocation? settlementTarget;

		// True for multiple types of automation, including worker automation
		// and automated exploring.
		public bool isAutomated;
		// Which automation, to restart it after loading.
		public MapUnit.AutomationMode automation;
		public TileLocation? automationTarget;

		// Civ3 allows one attack per turn for units without Blitz.
		public bool hasAttackedThisTurn;
		public bool wonWithoutPromotion;

		// A fighter intercepts at most once between two of its turns.
		public bool hasInterceptedThisTurn;
		public bool hasUsedDefensiveBombard;

		// A unit can produce another military leader after upgrading.
		public bool hasProducedLeader;

		// Leaders are military leaders unless this is set.
		public bool isScientificLeader;

		public SaveUnit() { }

		public SaveUnit(MapUnit unit) {
			id = unit.id;
			name = unit.name;
			nationality = unit.nationality.name;
			prototype = unit.unitType.name;
			owner = unit.owner.id;
			if (unit.previousLocation is not null) {
				previousLocation = new TileLocation(unit.previousLocation);
			}
			currentLocation = new TileLocation(unit.location);
			flagOrigin = unit.flagOrigin;
			if (unit.owner.isBarbarians) barbarianTribe = unit.barbarianTribe;
			loadedOnUnitId = unit.loadedOnUnitId;
			if (unit.settlementTarget != null)
				settlementTarget = new TileLocation(unit.settlementTarget);
			if (unit.path?.PathLength() > 0) {
				path = unit.path.path.ToList().ConvertAll(tile => new TileLocation(tile));
				peacefulPath = unit.path.PeacefulOnly;
				moveGroup = unit.path.GroupId;
			}
			hitPointsRemaining = unit.hitPointsRemaining;
			action = unit.isFortified ? "fortified" : unit.onAirSuperiority ? "airSuperiority"
				: unit.sentry == MapUnit.SentryMode.Any ? "sentry"
				: unit.sentry == MapUnit.SentryMode.EnemyOnly ? "sentryEnemyOnly" : "";
			hasInterceptedThisTurn = unit.hasInterceptedThisTurn;
			hasUsedDefensiveBombard = unit.defensiveBombardsRemaining <= 0;
			isAutomated = unit.isAutomated;
			automation = unit.automation;
			if (unit.isAutomated && unit.automationTarget != null)
				automationTarget = new TileLocation(unit.automationTarget);
			hasAttackedThisTurn = unit.hasAttackedThisTurn;
			wonWithoutPromotion = unit.wonWithoutPromotion;
			hasProducedLeader = unit.hasProducedLeader;
			isScientificLeader = unit.isScientificLeader;
			facingDirection = unit.facingDirection;
			experience = unit.experienceLevelKey;
			movePointsRemaining = unit.movementPoints.remaining;
			WorkerProgressTowardsJob = unit.WorkerProgressTowardsJob;
			WorkerJob = unit.WorkerJob?.Id;
		}


		public MapUnit ToMapUnit(List<UnitPrototype> prototypes, List<ExperienceLevel> experienceLevels, List<Player> players, List<Terraform> terraforms, GameMap map) {
			MapUnit unit = new MapUnit{
				id = id,
				unitType = prototypes.Find(p => p.name == prototype),
				experienceLevelKey = experience,
				experienceLevel = experienceLevels.Find(el => el.key == experience),
				owner = players.Find(player => player.id == owner),
				location = map.tileAt(currentLocation.X, currentLocation.Y),
				flagOrigin = flagOrigin,
				barbarianTribe = barbarianTribe ?? BarbarianTribes.Nameless,
				loadedOnUnitId = loadedOnUnitId,
				settlementTarget = settlementTarget is TileLocation site ? map.tileAt(site.X, site.Y) : null,
				previousLocation = currentLocation.X == - 1 ? Tile.NONE : map.tileAt(previousLocation.X, previousLocation.Y),
				hitPointsRemaining = hitPointsRemaining,
				movementPoints = new MovementPoints(),
				isFortified = action == "fortified",
				onAirSuperiority = action == "airSuperiority",
				sentry = action == "sentry" ? MapUnit.SentryMode.Any
					: action == "sentryEnemyOnly" ? MapUnit.SentryMode.EnemyOnly : MapUnit.SentryMode.None,
				hasInterceptedThisTurn = hasInterceptedThisTurn,
				defensiveBombardsRemaining = hasUsedDefensiveBombard ? 0 : 1,
				isAutomated = isAutomated,
				automation = automation,
				hasAttackedThisTurn = hasAttackedThisTurn,
				wonWithoutPromotion = wonWithoutPromotion,
				hasProducedLeader = hasProducedLeader,
				isScientificLeader = isScientificLeader,
				facingDirection = facingDirection,
				WorkerProgressTowardsJob = WorkerProgressTowardsJob,
				WorkerJob = WorkerJob == null ? null:terraforms.Find(tf => tf.Id == WorkerJob)
			};
			unit.location.unitsOnTile.Add(unit);
			unit.movementPoints.reset(movePointsRemaining);
			// tileAt wraps coordinates, but a stored destination must be an
			// actual map square. Resolve it without moving or planning on load.
			if (isAutomated && !unit.isFortified && !unit.IsOnSentry && !unit.IsLoaded()
					&& (unit.WorkerJob == null || unit.BuildingRoute) && automationTarget is TileLocation goal
					&& (uint)goal.X < map.numTilesWide && (uint)goal.Y < map.numTilesTall && map.isTileAt(goal.X, goal.Y))
				unit.automationTarget = map.tileAt(goal.X, goal.Y);
			if (unit.automationTarget == null && (unit.BuildingRoute || automation == MapUnit.AutomationMode.GoTo)) {
				unit.automation = MapUnit.AutomationMode.None;
				unit.isAutomated = false;
			}
			// Restore only continuous player routes on the new map. A stale
			// coordinate must never produce an unrelated directional order.
			if (unit.owner.isHuman && path?.Count > 0 && !unit.IsBusy() && !unit.IsOnSentry) {
				var steps = new Queue<Tile>();
				Tile from = unit.location;
				foreach (var point in path) {
					var next = map.tileAt(point.X, point.Y);
					if (!Tile.IsTileValid(next) || !from.neighbors.ContainsValue(next)) break;
					steps.Enqueue(next);
					from = next;
				}
				if (steps.Count == path.Count)
					unit.path = new TilePath(from, steps) { PeacefulOnly = peacefulPath, GroupId = peacefulPath ? moveGroup : null };
			}
			unit.name = string.IsNullOrEmpty(name) ? unit.unitType.name : name;

			Player originalNationality = players.Find(player => player.civilization.name == nationality);
			if (originalNationality != null) {
				unit.nationality = originalNationality.civilization;
			} else {
				unit.nationality = unit.owner.civilization;
			}

			return unit;
		}
	}
}
