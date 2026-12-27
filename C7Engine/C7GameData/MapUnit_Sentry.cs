using System.Linq;
using C7Engine;

namespace C7GameData;

// Civ3's Sentry ([Y]): "This order tells a unit to remain in place until a
// barbarian unit or a unit of an other nationality moves adjacent to the
// unit, at which point the unit will reactivate itself to request new
// orders" (the manual). [Shift]-[Y], "Патрулирование (до контакта с врагом)"
// in the Civilopedia's hotkeys, waits for an enemy only.
//
// Ours: only units their owner can see wake a sentry (an invisible
// submarine slips by), and a unit already next to the sentry when the order
// is given doesn't wake it until it moves again. Units that can't fight
// (workers, settlers, explorers, leaders) don't stand sentry, though the
// BIQ gives every unit the order.
public partial class MapUnit {
	public enum SentryMode {
		None,
		Any,
		EnemyOnly,
	}

	public SentryMode sentry = SentryMode.None;

	public bool IsOnSentry => sentry != SentryMode.None;

	public bool CanSentry() => unitType.actions.Contains(UnitAction.Sentry)
		&& (IsCombatUnit() || unitType.bombard > 0);

	public void Sentry(bool enemyOnly = false) {
		if (!CanSentry()) {
			return;
		}
		Wake();
		sentry = enemyOnly ? SentryMode.EnemyOnly : SentryMode.Any;
	}

	// Whether this unit, arriving next to the sentry, wakes it up.
	public bool WakesSentry(MapUnit sentryUnit) {
		if (!sentryUnit.IsOnSentry || sentryUnit.owner == owner || !IsVisibleTo(sentryUnit.owner)) {
			return false;
		}
		return sentryUnit.sentry == SentryMode.Any || PlayerRelationship.AtWar(sentryUnit.owner, owner);
	}

	// Called when the unit enters a square.
	private void WakeSentriesAround(Tile tile) {
		foreach (Tile t in tile.neighbors.Values.Append(tile)) {
			foreach (MapUnit u in t.unitsOnTile.Where(WakesSentry).ToList()) {
				u.Wake();
			}
			foreach (MapUnit u in t.unitsOnTile.Where(StopsAutomationOf).ToList()) {
				u.StopAutomation();
			}
		}
	}

	// Civ3's preferences "Cancel automation when an ally / an enemy
	// approaches": the player's automated unit asks for orders again. Any
	// nation we aren't at war with counts as the first (ours).
	private bool StopsAutomationOf(MapUnit unit) {
		if (!unit.isAutomated || !unit.owner.isHuman || unit.owner == owner || !IsVisibleTo(unit.owner)) {
			return false;
		}
		return C7Settings.GetBoolOrDefault(C7Settings.Orders.SectionName,
			PlayerRelationship.AtWar(unit.owner, owner) ? C7Settings.Orders.StopAutomationForEnemies : C7Settings.Orders.StopAutomationForFriends, false);
	}
}
