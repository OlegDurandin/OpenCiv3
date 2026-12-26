using C7GameData;
using C7Engine;
using System.Collections.Generic;
using System.Linq;

// A formation is represented by its commander. Passengers remain visible,
// but inspecting one must never give an implicit disembark order.
internal static class TouchRoster {
	internal enum Filter { All, Ready, Assigned, Wounded, Workers, Fleet }

	internal static bool Listed(Player player, MapUnit unit) =>
		MapUnit.IsMapUnitValid(unit) && unit.owner == player && unit.hitPointsRemaining > 0
		&& Tile.IsTileValid(unit.location) && !unit.IsInArmy();

	internal static bool Ready(MapUnit unit) => !unit.IsLoaded() && TouchSquad.Matches(unit, TouchSquad.Filter.Ready);

	internal static MapUnit Cycle(Player player, MapUnit selected, int step) {
		int start = player.units.IndexOf(selected);
		if (start < 0 || step is not (1 or -1)) return null;
		for (int i = 1; i < player.units.Count; i++) {
			var other = player.units[(start + i * step + player.units.Count) % player.units.Count];
			if (Listed(player, other) && Ready(other)) return other;
		}
		return null;
	}

	internal static bool Exploring(Player player, MapUnit unit) => Listed(player, unit) && unit.isAutomated
		&& unit.automation == MapUnit.AutomationMode.Explore && unit.WorkerJob == null && !unit.IsLoaded();

	internal static bool Matches(MapUnit unit, Filter filter) => filter switch {
		Filter.Ready => Ready(unit),
		Filter.Assigned => unit.IsBusy() || unit.IsOnSentry,
		Filter.Wounded => unit.CombatHitPoints() < unit.CombatMaxHitPoints(),
		Filter.Workers => unit.unitType.isWorker,
		Filter.Fleet => unit.IsWaterUnit(),
		_ => true,
	};
}

internal static class TouchShortcuts {
	internal const int Limit = 3;
	internal static bool CanPin(string key) => key is not (C7Action.UnitGoto or C7Action.UnitExplore
		or C7Action.UnitDisband or C7Action.UnitSacrifice or C7Action.UnitPillage or C7Action.UnitJoinCity or C7Action.UnitHurryBuilding
		or C7Action.UnitBuildArmy or C7Action.UnitBuildColony or C7Action.UnitBuildOutpost
		or C7Action.UnitBuildAirfield or C7Action.UnitBuildRadarTower);

	internal static List<string> MainRow(IEnumerable<string> available, IEnumerable<string> pins, IEnumerable<string> defaults) {
		var choices = available.ToHashSet();
		return new[] { C7Action.UnitGoto, C7Action.UnitExplore }
			.Concat(pins.Where(CanPin).Distinct().Take(Limit)).Concat(defaults)
			.Where(choices.Remove).Take(5).ToList();
	}
}
