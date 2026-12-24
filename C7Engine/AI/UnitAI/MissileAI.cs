using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using C7GameData;
using Serilog;

namespace C7Engine.AI.UnitAI {
	// Conventional missiles support the front. Nuclear weapons are held
	// in reserve until a specific war authorizes their use.
	class MissileAI : C7GameData.UnitAI {
		private static ILogger log = Log.ForContext<MissileAI>();

		public string SummarizePlan() => "Wait to strike";

		public void UpdateOnDeath() { }

		C7GameData.UnitAI.MoveResult C7GameData.UnitAI.PlayTurnImpl(Player player, MapUnit unit) {
			GameData gameData = EngineStorage.gameData;
			List<Player> enemies = gameData.players.Where(p => p != player && PlayerRelationship.AtWar(player, p)).ToList();

			Tile target = enemies.Count == 0 ? null
				: unit.unitType.nuclearWeapon ? NuclearTarget(player, unit, enemies)
				: CruiseMissileTarget(gameData, player, unit, enemies);
			if (target == null) {
				unit.SkipTurn();
				return C7GameData.UnitAI.Result.InProgress;
			}

			log.Information($"{player}'s {unit} strikes {target}");
			return C7GameData.UnitAI.MoveResult.MoveRequested(Strike(unit, target));
		}

		private static async Task<bool> Strike(MapUnit unit, Tile target) {
			await unit.Bombard(target);
			// A missile that struck is spent.
			return EngineStorage.gameData.mapUnits.Contains(unit);
		}

		public static Tile CruiseMissileTarget(GameData gameData, Player player, MapUnit unit, List<Player> enemies) {
			IEnumerable<Tile> unitTiles = gameData.mapUnits
				.Where(u => enemies.Contains(u.owner) && u.IsCombatUnit() && Tile.IsTileValid(u.location) && u.IsVisibleTo(player))
				.Select(u => u.location);
			IEnumerable<Tile> cityTiles = enemies.SelectMany(e => e.cities).Select(c => c.location);
			return unitTiles.Concat(cityTiles).Distinct()
				.Where(t => player.tileKnowledge.isActiveTile(t) && unit.CanBombardTile(t))
				.OrderBy(t => t.HasCity() ? 1 : 0)
				.ThenBy(t => player.cities.Count == 0 ? 0 : player.cities.Min(c => c.location.DistanceTo(t)))
				.FirstOrDefault();
		}

		public static Tile NuclearTarget(Player player, MapUnit unit, List<Player> enemies) {
			return SafeNuclearTargets(player, enemies).FirstOrDefault(unit.CanNukeTile);
		}

		// Public use or sight of an exposed weapon is evidence. Do not
		// inspect missiles hidden in a submarine or behind the fog.
		internal static bool KnownNuclearPower(Player observer, Player rival) =>
			rival.usedNuclearWeapons || rival.units.Any(u => u.unitType.nuclearWeapon && !u.IsLoaded()
				&& observer.tileKnowledge.isActiveTile(u.location) && u.IsVisibleTo(observer));

		internal static bool MayEscalate(Player player, Player rival) {
			if (rival.isBarbarians || rival.defeated || !rival.isIncludedInGame
				|| !PlayerRelationship.TryGetRelationship(player, rival, out var ours) || !ours.AtWar()
				|| ours.launchedNukeThisWar
				|| !PlayerRelationship.TryGetRelationship(rival, player, out var theirs)) return false;
			if (theirs.launchedNukeThisWar) return true;

			// A defender facing collapse may break the taboo only after a
			// prolonged war and only against a power without a known deterrent.
			var game = EngineStorage.gameData;
			return !ours.startedCurrentWar && ours.citiesLostThisWar >= 2
				&& game.turn - ours.warStartTurn >= Trade.DealDuration(game)
				&& PeaceTalks.Standing(player, rival) <= -2 && !KnownNuclearPower(player, rival);
		}

		// Authorization against one enemy cannot spill over to another
		// front. Even an ally's empty territory rules out the entire area.
		public static IEnumerable<Tile> SafeNuclearTargets(Player player, List<Player> enemies) {
			return enemies.Where(e => MayEscalate(player, e)).SelectMany(e => e.cities)
				.Where(c => player.tileKnowledge.isTileKnown(c.location))
				.Where(c => NuclearStrike.BlastArea(c.location).All(t =>
					(t.OwningPlayer() == null || t.OwningPlayer() == c.owner)
					&& (!t.HasCity() || t.cityAtTile.owner == c.owner)
					&& t.unitsOnTile.All(u => u.owner == c.owner)))
				.OrderByDescending(c => c.owner.playerRelationships[player.id].launchedNukeThisWar)
				.ThenBy(c => NuclearStrike.IsDefended(player, c.location))
				.ThenByDescending(c => player.tileKnowledge.isActiveTile(c.location) ? c.residents.Count : 0)
				.Select(c => c.location);
		}
	}
}
