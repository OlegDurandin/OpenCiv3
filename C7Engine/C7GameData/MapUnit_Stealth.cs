using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using C7GameData.AIData;

namespace C7GameData;

public partial class MapUnit {
	// Direct attacks only. An empty target table on the standard submarines
	// permits every otherwise eligible defender. Scenario lists narrow it.
	private List<MapUnit> EligibleStealthTargets(Tile tile, Player declaringAgainst) {
		if (!unitType.stealthAttack || IsAirUnit()) return [];
		// Editor help, "Stealth Attack Barrier": a city with such a building is
		// immune to stealth attacks, the attacker meets its best defender.
		if (tile.cityAtTile?.ActiveBuildings().Any(b => b.stealthAttackBarrier) == true) return [];
		var choices = tile.unitsOnTile.Where(u => u.owner != owner && u.hitPointsRemaining > 0
			&& !u.IsLoaded() && u.IsCombatUnit() && u.CanDefendAgainst(this) && u.IsVisibleTo(owner)
			&& (u.owner == declaringAgainst || !owner.IsAtPeaceWith(u.owner) || CanFightWithoutWar(u))
			&& (unitType.stealthTargets.Count == 0 || unitType.stealthTargets.Contains(u.unitType.name))).ToList();
		return choices.Count >= 2 ? choices : [];
	}

	public List<MapUnit> StealthTargets(Tile tile) {
		if (!unitType.stealthAttack) return [];
		var intent = AttackIntentAt(tile);
		if (intent == Intent.Disabled) return [];
		var opponent = intent == Intent.WarDeclaration
			? tile.cityAtTile?.owner ?? tile.unitsOnTile.FirstOrDefault()?.owner : null;
		return EligibleStealthTargets(tile, opponent);
	}

	// Never redirect a stale order to the strongest defender or move into
	// a vacated square. A declaration, if needed, is confirmed separately.
	public async Task AttackSelected(Tile tile, ID defenderId) {
		if (AttackIntentAt(tile) != Intent.Fight) return;
		var defender = StealthTargets(tile).Find(u => u.id == defenderId);
		if (defender == null) return;
		path = TilePath.NONE;
		await Move(location.DirectionTo(tile), true, defender);
	}
}
