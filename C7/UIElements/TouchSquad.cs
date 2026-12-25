using C7Engine.Pathing;
using C7GameData;
using System.Linq;

// Shared by both iPad pickers. The engine executes the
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
		UnitAction.Automate => unit.unitType.isWorker && unit.canAutomate(),
		_ => false,
	};

	internal static bool Apply(Player owner, Tile origin, MapUnit[] members, UnitAction command) {
		if (members.Any(u => u.IsWaterUnit() != members[0].IsWaterUnit())) return false;
		return ApplyArea(owner, members.Select(u => (u, origin)).ToArray(), command);
	}

	internal static bool InRange(float value, float min, float max, float period) {
		if (period > 0) value += System.MathF.Ceiling((min - value) / period) * period;
		return value >= min && value <= max;
	}

	internal static bool ApplyArea(Player owner, (MapUnit unit, Tile origin)[] members, UnitAction command) {
		if (members.Length < 2 || members.Select(m => m.unit).Distinct().Count() != members.Length ||
				members.Any(m => m.unit.owner != owner || m.unit.location != m.origin || !m.origin.unitsOnTile.Contains(m.unit)
					|| !GroupMove.Eligible(m.unit) || !Supports(m.unit, command)))
			return false;
		foreach (var (unit, _) in members) {
			switch (command) {
				case UnitAction.Fortify: unit.Fortify(); break;
				case UnitAction.Automate: unit.Automate(); break;
				case UnitAction.Hold: unit.SkipTurn(); break;
				case UnitAction.Sentry: unit.Sentry(); break;
			}
		}
		return true;
	}
}
