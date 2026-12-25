using C7GameData;

// A formation is represented by its commander. Passengers remain visible,
// but inspecting one must never give an implicit disembark order.
internal static class TouchRoster {
	internal enum Filter { All, Ready, Assigned, Wounded, Workers, Fleet }

	internal static bool Listed(Player player, MapUnit unit) =>
		MapUnit.IsMapUnitValid(unit) && unit.owner == player && unit.hitPointsRemaining > 0
		&& Tile.IsTileValid(unit.location) && !unit.IsInArmy();

	internal static bool Ready(MapUnit unit) => !unit.IsLoaded() && TouchSquad.Matches(unit, TouchSquad.Filter.Ready);

	internal static bool Matches(MapUnit unit, Filter filter) => filter switch {
		Filter.Ready => Ready(unit),
		Filter.Assigned => unit.IsBusy() || unit.IsOnSentry,
		Filter.Wounded => unit.CombatHitPoints() < unit.CombatMaxHitPoints(),
		Filter.Workers => unit.unitType.isWorker,
		Filter.Fleet => unit.IsWaterUnit(),
		_ => true,
	};
}
