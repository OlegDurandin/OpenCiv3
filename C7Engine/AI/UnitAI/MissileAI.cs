using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using C7GameData;
using Serilog;

namespace C7Engine.AI.UnitAI {
	// Missiles of an AI (our own simple plan; Civ3's AI is unknown). They wait
	// in their city until there is a war. A cruise missile then strikes the
	// enemy units nearest our cities, else an enemy city, in reach. A nuclear
	// weapon strikes the biggest enemy city in reach, but never where the
	// blast would hit our own units or a civ we are at peace with, and rather
	// a city without missile defense.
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

		// The enemy cities worth a nuke, best first, wherever they are: never
		// where the blast would hit our own units or a civ we are not at war
		// with, and rather a big city without missile defense.
		public static IEnumerable<Tile> SafeNuclearTargets(Player player, List<Player> enemies) {
			return enemies.SelectMany(e => e.cities)
				.Select(c => c.location)
				.Where(t => !NuclearStrike.BlastArea(t).Any(a => a.unitsOnTile.Any(u => u.owner == player)))
				.Where(t => NuclearStrike.Victims(player, t).All(enemies.Contains))
				.OrderBy(t => NuclearStrike.IsDefended(player, t) ? 1 : 0)
				.ThenByDescending(t => t.cityAtTile.residents.Count);
		}
	}
}
