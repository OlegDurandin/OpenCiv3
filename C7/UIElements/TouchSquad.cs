using C7Engine.Pathing;
using C7GameData;
using System.Linq;

// Only the iPad stack picker issues these orders. The engine executes the
// existing single-unit commands together, after validating the whole group.
internal static class TouchSquad {
	internal enum Filter { All, Ready, Military, Workers }

	internal static bool Matches(MapUnit unit, Filter filter) => filter switch {
		Filter.Ready => unit.CanBeActive() && !unit.IsOnSentry,
		Filter.Military => unit.IsCombatUnit() || unit.unitType.bombard > 0,
		Filter.Workers => unit.unitType.isWorker,
		_ => true,
	};

	internal static bool Supports(MapUnit unit, UnitAction command) => command switch {
		UnitAction.Fortify or UnitAction.Hold => unit.unitType.actions.Contains(command),
		UnitAction.Sentry => unit.CanSentry(),
		_ => false,
	};

	internal static bool Apply(Player owner, Tile origin, MapUnit[] members, UnitAction command) {
		if (members.Length < 2 || members.Distinct().Count() != members.Length ||
				members.Any(u => u.owner != owner || u.location != origin || !origin.unitsOnTile.Contains(u)
					|| !GroupMove.Eligible(u) || u.IsWaterUnit() != members[0].IsWaterUnit() || !Supports(u, command)))
			return false;
		foreach (var unit in members) {
			switch (command) {
				case UnitAction.Fortify: unit.Fortify(); break;
				case UnitAction.Hold: unit.SkipTurn(); break;
				case UnitAction.Sentry: unit.Sentry(); break;
			}
		}
		return true;
	}
}
