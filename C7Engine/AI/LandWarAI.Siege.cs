using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using C7GameData;

namespace C7Engine.AI;

internal sealed partial class LandWarAI {
	// Consider only surveyed, visible positions touching both the unit
	// and the city. Don't step into a second enemy stack's attack range.
	private static IEnumerable<Tile> Approaches(Player player, Tile city, Tile from) =>
		from.neighbors.Values.Where(t => Tile.IsTileValid(t) && t != city && t.DistanceTo(city) == 1
			&& player.tileKnowledge.isActiveTile(t) && t.IsLand() && !t.HasCity() && !t.HasBarbarianCamp()
			&& !t.HasGoodyHut() && (t.OwningPlayer() is not Player owner || !Trespass.WouldTrespass(player, owner))
			&& !t.neighbors.Values.Any(n => n != city && player.tileKnowledge.isActiveTile(n)
				&& n.unitsOnTile.Any(u => VisibleThreat(player, u))));

	private static bool MayOccupy(MapUnit unit, Tile tile) =>
		unit.CanEnterPeacefully(tile, out var intent) && intent == MapUnit.Intent.MoveFreely;

	private static double Cover(Tile tile) => tile.overlayTerrainType.defenseBonus.amount
		+ tile.overlays.GetDefenseBonuses().Sum(b => b.amount);

	// Change only the last approach, without delaying a same-turn attack.
	private static TilePath ChooseApproach(MapUnit unit, Tile city, TilePath path) {
		Tile from = unit.location;
		float Cost(Tile t) => TilePath.GetMovementCost(unit, from, from.DirectionTo(t), t);
		float budget = Cost(path.PeekNext());
		var via = Approaches(unit.owner, city, from).Where(t => MayOccupy(unit, t) && Cost(t) <= budget)
			.OrderBy(t => city.HasRiverCrossing(city.DirectionTo(t)))
			.ThenByDescending(t => t.HasRoad()).ThenByDescending(Cover)
			.ThenByDescending(t => t == path.PeekNext()).FirstOrDefault();
		return via == null || via == path.PeekNext() ? path : new TilePath(city, new([via, city]));
	}

	// A stalled siege can cover another approach without giving up the
	// original position. Move pairs, leave at least two behind, and never
	// take passengers off ships or expose a battery to a counterattack.
	private static async Task Surround(Player player, Tile city, List<MapUnit> ready) {
		if (ready.Count < 4) return;
		foreach (var stack in ready.Where(u => !u.IsLoaded()).GroupBy(u => u.location)) {
			Tile from = stack.Key;
			if (stack.Count() < 4 || from.HasCity()) continue;
			var column = stack.OrderByDescending(u => u.DefensiveValue(null)).ToList();
			var flanks = Approaches(player, city, from)
				.Where(t => !t.unitsOnTile.Any(u => u.owner == player))
				.OrderByDescending(t => t.HasRailroad()).ThenByDescending(t => t.HasRoad())
				.ThenBy(t => city.HasRiverCrossing(city.DirectionTo(t))).ThenByDescending(Cover).ToList();
			// Leave the strongest defender in place. Move the next best
			// defender first so the flank is covered even if movement stops.
			foreach (var flank in flanks) {
				if (column.Count < 4) break;
				var pair = column.Skip(1).Where(u => MayOccupy(u, flank)).Take(2).ToList();
				if (pair.Count < 2) continue;
				foreach (var unit in pair) {
					column.Remove(unit);
					if (!MayOccupy(unit, flank) || !await unit.Move(from.DirectionTo(flank)) || unit.location != flank)
						break;
				}
			}
		}
	}
}
