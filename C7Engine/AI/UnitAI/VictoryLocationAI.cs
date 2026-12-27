using System.Linq;
using C7GameData;
using C7Engine.Pathing;
using Serilog;

namespace C7Engine.AI.UnitAI {
	// With victory point scoring, a victory location scores each turn for the
	// side whose military unit holds it (see VictoryPoints). Our model of an
	// AI that plays for them: a unit on a location nobody else of ours holds
	// stays there fortified; a free unit goes to take the nearest location
	// nobody holds, or one an enemy at war holds with a defender it can beat.
	// Locations in cities are left to the defence and the conquest of cities.
	class VictoryLocationAI : C7GameData.UnitAI {
		private static ILogger log = Log.ForContext<VictoryLocationAI>();

		// How far a unit goes for a location, so as not to leave home for
		// the other end of the world.
		public const int MaxDistance = 10;

		public readonly Tile destination;
		private TilePath path;

		private VictoryLocationAI(Tile destination, TilePath path) {
			this.destination = destination;
			this.path = path;
		}

		// Returning an objective is useful even when its destination is
		// already garrisoned. Do not send escorts to undiscovered sites.
		internal static VictoryLocationAI Deliver(MapUnit unit, GameData game) {
			if (unit.flagOrigin == null || unit.unitType.isFlag || unit.IsLoaded()) return null;
			var player = unit.owner;
			var goals = ScenarioFlags.KnownGoals(game, player);
			var algorithm = PathingAlgorithmChooser.GetAlgorithm(unit);
			foreach (var target in goals.OrderBy(t => t.DistanceTo(unit.location))) {
				if (target == unit.location || !unit.CanEnterPeacefully(target) || HeldByFriend(player, target)) continue;
				var route = algorithm.PathFrom(unit.location, target, unit);
				if (route?.PathLength() > 0 && route.path.All(t => unit.CanEnterPeacefully(t))) return new VictoryLocationAI(target, route);
			}
			return null;
		}

		// Whether the unit should stay where it is to hold a victory location.
		public static bool ShouldHold(MapUnit unit, Player player) {
			Tile here = unit.location;
			if (!VictoryPoints.On(EngineStorage.gameData) || !VictoryPoints.IsLocation(here)
					|| unit.IsLoaded() || !unit.CanDefendOnLand() || unit.flagOrigin != null) return false;
			if (!ScenarioAI.ScoresForHolding(here) && !ScenarioAI.RelicObjective(player, here)) return false;
			// Pick the same guard on every call, even if two fortified units
			// are present. Otherwise each can assume the other will stay.
			return here.unitsOnTile.Where(u => u.owner == player && !u.IsLoaded()
				&& u.flagOrigin == null && u.CanDefendOnLand())
				.OrderByDescending(u => u.DefensiveValue(null)).ThenBy(u => u.unitType.attack)
				.FirstOrDefault() == unit;
		}

		public static VictoryLocationAI Hold(MapUnit unit) {
			log.Information($"{unit} holds the victory location at {unit.location}");
			return new VictoryLocationAI(unit.location, null);
		}

		// A plan to take a victory location, if there is one worth it.
		public static VictoryLocationAI MaybeTake(MapUnit unit, Player player) {
			GameData gameData = EngineStorage.gameData;
			if (!VictoryPoints.On(gameData) || gameData.rules.VictoryLocationPoints <= 0
					|| unit.IsLoaded() || unit.flagOrigin != null || !unit.CanDefendOnLand() || !unit.IsLandUnit() || player.isBarbarians) {
				return null;
			}

			PathingAlgorithm algorithm = PathingAlgorithmChooser.GetAlgorithm(unit);
			// Only the squares around, not the whole map for every unit.
			var candidates = unit.location.GetTilesWithinRankDistance(MaxDistance)
				.Where(t => Tile.IsTileValid(t) && t.DistanceTo(unit.location) <= MaxDistance
					&& VictoryPoints.IsLocation(t) && Worth(unit, player, t))
				.OrderBy(t => t.DistanceTo(unit.location));
			foreach (Tile target in candidates) {
				TilePath path = algorithm.PathFrom(unit.location, target, unit);
				if ((path?.PathLength() ?? -1) == -1) {
					continue;
				}
				log.Information($"{unit} goes to take the victory location at {target}");
				return new VictoryLocationAI(target, path);
			}
			return null;
		}

		// Whether the unit should go for this location.
		private static bool Worth(MapUnit unit, Player player, Tile location) {
			if (!location.IsLand() || location.cityAtTile != null || !player.tileKnowledge.knownTiles.Contains(location)) {
				return false;
			}
			// Somebody of ours holds it already, or is on the way.
			if (location.unitsOnTile.Any(u => u.owner == player && u.CanDefendOnLand())) {
				return false;
			}
			if (player.units.Any(u => u != unit && u.currentAI is VictoryLocationAI other && other.destination == location)) {
				return false;
			}
			// Never into a war: only free squares or enemies we are at war with.
			if (!unit.CanEnter(location) || HeldByFriend(player, location)) {
				return false;
			}
			MapUnit defender = location.unitsOnTile.Count > 0 ? location.FindTopDefender(unit) : null;
			if (defender != null) {
				// An enemy holds it: attack only with the better unit.
				return unit.unitType.attack > 0 && unit.unitType.attack >= defender.unitType.defense;
			}
			return true;
		}

		// Held by a civilization we are not at war with, such as an ally.
		private static bool HeldByFriend(Player player, Tile location) {
			return location.unitsOnTile.Any(u => u.owner != player && player.IsAtPeaceWith(u.owner));
		}

		C7GameData.UnitAI.MoveResult C7GameData.UnitAI.PlayTurnImpl(Player player, MapUnit unit) {
			if (unit.location == destination) {
				unit.Fortify();
				return C7GameData.UnitAI.Result.Done;
			}
			// Taken by somebody else of ours meanwhile, or no longer ours to take.
			if ((unit.flagOrigin == null && destination.unitsOnTile.Any(u => u.owner == player && u.CanDefendOnLand())) || !unit.CanEnter(destination)
				|| HeldByFriend(player, destination)) {
				return C7GameData.UnitAI.Result.Error;
			}
			if (path == null || path.PathLength() <= 0) {
				return C7GameData.UnitAI.Result.Error;
			}
			return this.TryToMoveAlongPath(unit, ref path);
		}

		public string SummarizePlan() {
			return $"VictoryLocationAI: holding {destination}";
		}

		public void UpdateOnDeath() { }
	}
}
