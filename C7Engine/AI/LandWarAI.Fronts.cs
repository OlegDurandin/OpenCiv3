using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using C7Engine.Pathing;
using C7GameData;

namespace C7Engine.AI;

internal sealed partial class LandWarAI {
	private record Front(Tile City, int Radius, int Distance, int Defenders, double Strength, bool CanBreak);

	private IEnumerable<Front> ScoutFronts(List<MapUnit> attackers) {
		foreach (Tile city in player.tileKnowledge.knownTiles.Where(t => Enemy(player, t.cityAtTile?.owner))) {
			// Extend only a launched land expedition. Troops waiting at a
			// naval muster must remain available for boarding.
			int radius = OffensiveRadius;
			if (player.campaign is { Launched: true, Overseas: false } plan
					&& plan.Objective == city.cityAtTile.id && plan.Enemy == city.cityAtTile.owner.id
					&& (ScenarioAI.RelicObjective(player, city) || ScenarioAI.ScoresForHolding(city))
					&& player.cities.Find(c => c.id == plan.Muster) is City muster)
				radius = Math.Max(radius, muster.location.DistanceTo(city) + 2);
			var local = attackers.Where(u => u.location.continent == city.continent
				&& u.location.DistanceTo(city) <= radius).ToList();
			if (local.Count == 0) continue;
			var defense = AssessDefense(player, city, null);
			// A big stack on another continent cannot help this attack.
			// Count blitz orders separately from the strength of the tanks.
			var strongest = local.OrderByDescending(Attack).Take(MaxGroupSize).ToList();
			bool canBreak = strongest.Sum(AttackOrders) >= Math.Min(defense.count, MaxGroupSize)
				&& strongest.Sum(Attack) >= defense.strength;
			yield return new(city, radius, local.Min(u => u.location.DistanceTo(city)),
				defense.count, defense.strength, canBreak);
		}
	}

	private async Task Advance() {
		var attackers = troops.Where(Available).Where(u => u.CanAttack()
			&& (u.IsArmy() || u.unitType.attack >= u.unitType.defense)).ToList();
		if (attackers.Count == 0) return;

		var fronts = ScoutFronts(attackers)
			.OrderByDescending(f => f.City.cityAtTile.id == player.campaign?.Objective)
			.ThenByDescending(f => f.CanBreak)
			.ThenByDescending(f => ScenarioAI.RelicObjective(player, f.City))
			.ThenByDescending(f => ScenarioAI.ScoresForHolding(f.City))
			.ThenBy(f => f.Distance + f.Strength / 6 - (AlliedSiege(f.City) ? 2 : 0))
			.ThenBy(f => f.City.XCoordinate).ThenBy(f => f.City.YCoordinate).ToList();

		for (int i = 0; i < fronts.Count; i++) {
			var front = fronts[i];
			var target = front.City;
			var group = new List<MapUnit>();
			var candidates = attackers.Where(Available)
				.Where(u => u.location.continent == target.continent && u.location.DistanceTo(target) <= front.Radius)
				.OrderBy(u => u.location.DistanceTo(target)).ThenByDescending(Attack).Take(12).ToList();
			foreach (MapUnit unit in candidates) {
				// Don't siphon off units from another front once the first
				// column has the orders and strength to win with a reserve.
				if (EnoughForSiege(front, group) && fronts.Skip(i + 1).Any(f =>
					f.City.continent == target.continent && unit.location.DistanceTo(f.City) <= OffensiveRadius))
					continue;
				if (unit.location.DistanceTo(target) == 1) {
					if (!unit.CanEnter(target)) continue;
				} else {
					// CoverArtillery cannot recall an escort after it marches.
					if (guns.Any(g => g.location == unit.location) && Exposed(unit.location)
						&& !unit.location.unitsOnTile.Any(u => u != unit && troops.Contains(u) && !Wounded(u))) {
						Hold(unit);
						continue;
					}
					var search = PathingAlgorithmChooser.Choose(unit, rally: false, useLandSearch: true,
						knownOnly: front.Radius > OffensiveRadius);
					TilePath path = search.PathFrom(unit.location, target, unit);
					if (path.PathLength() <= 0) continue;
					if (path.PathLength() == 2 && player.tileKnowledge.isActiveTile(target))
						path = ChooseApproach(unit, target, path);
					await March(unit, path, stopBefore: target);
				}
				Assign(unit);
				group.Add(unit);
				if (group.Count == MaxGroupSize) break;
			}
			if (group.Count > 0) assaults.Add((target, group));
		}
	}

	private bool EnoughForSiege(Front front, List<MapUnit> group) {
		if (group.Count == 0) return false;
		if (front.Defenders == 0 && player.tileKnowledge.isActiveTile(front.City))
			return group.Count >= 2 || CityInteractions.IsDestroyedOnCapture(front.City.cityAtTile, player);
		// Moving units may have spent their movement. Allow one attack
		// next turn, but don't count their unused blitz attacks in advance.
		return group.Sum(u => Math.Max(1, AttackOrders(u))) > front.Defenders
			&& group.Sum(Attack) >= 1.5 * front.Strength;
	}
}
