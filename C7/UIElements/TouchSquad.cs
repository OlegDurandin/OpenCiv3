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
		UnitAction.Sentry or UnitAction.SentryEnemyOnly => unit.CanSentry(),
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
		foreach (var (unit, _) in members) Issue(unit, command);
		return true;
	}

	// A null action releases a fortification or sentry. It never interrupts
	// a route, worker project, patrol or automation.
	internal record Order(MapUnit Unit, Tile Origin, UnitPrototype Type, UnitAction? Action,
		bool Fortified, MapUnit.SentryMode Watch);

	internal static Order Plan(Player owner, MapUnit unit, UnitAction? action) {
		if (!TouchRoster.Listed(owner, unit) || unit.IsLoaded()) return null;
		if (action is UnitAction command) {
			if (!GroupMove.Eligible(unit) || !Supports(unit, command)) return null;
		} else if ((!unit.isFortified && !unit.IsOnSentry) || unit.onAirSuperiority || unit.isAutomated
				|| unit.WorkerJob != null || unit.path?.PathLength() > 0) return null;
		return new(unit, unit.location, unit.unitType, action, unit.isFortified, unit.sentry);
	}

	internal static bool Execute(GameData data, Player owner, int turn, Order[] orders) {
		if (data.turn != turn || orders.Length == 0) return false;
		var current = owner.units.ToHashSet();
		foreach (var order in orders) {
			if (order == null || order.Action != orders[0].Action || !current.Remove(order.Unit)
					|| !order.Origin.unitsOnTile.Contains(order.Unit) || Plan(owner, order.Unit, order.Action) != order)
				return false;
		}
		foreach (var order in orders) Issue(order.Unit, order.Action);
		return true;
	}

	private static void Issue(MapUnit unit, UnitAction? command) {
		switch (command) {
			case null: unit.Wake(); break;
			case UnitAction.SentryEnemyOnly: unit.Sentry(enemyOnly: true); break;
			case UnitAction.Fortify: unit.Fortify(); break;
			case UnitAction.Automate: unit.Automate(); break;
			case UnitAction.Hold: unit.SkipTurn(); break;
			case UnitAction.Sentry: unit.Sentry(); break;
		}
	}
}
