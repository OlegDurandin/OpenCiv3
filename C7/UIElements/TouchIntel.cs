using System.Linq;
using C7GameData;
using C7Engine;

// A hover is observation only. Never establish contact or expose units under
// fog, cargo, a privateer's owner, or the rest of a foreign garrison.
internal static class TouchIntel {
	internal enum Relation { Enemy, Unidentified, Peace, Ally, Own }
	internal record Row(Relation Status, Player Owner, string Unit, int Count);

	internal static Row[] Inspect(Player viewer, Tile tile, MapUnit selected) {
		if (!Tile.IsTileValid(tile) || !viewer.HasExploredTile(tile)
				|| !viewer.tileKnowledge.isActiveTile(tile) || tile.unitsOnTile.Count == 0)
			return [];

		var visible = tile.unitsOnTile.Where(u => u.hitPointsRemaining > 0 && !u.IsLoaded()
			&& u.IsVisibleTo(viewer)).ToList();
		if (visible.Count == 0) return [];

		// Match the defender drawn on the map even when no attacker is selected.
		MapUnit top = visible.Contains(selected) ? selected : tile.FindTopCombatUnit(selected ?? MapUnit.NONE, visible);
		if (tile.HasCity() && tile.cityAtTile.owner != viewer)
			visible = [top];

		return visible.GroupBy(u => u.NationalityVisibleTo(viewer) ? u.owner : null)
			.Select(group => {
				MapUnit unit = group.Contains(top) ? top : group.First();
				string name = group.Key == null ? Translation.Tr(unit.unitType.name) : unit.GetDisplayName();
				return new Row(Status(viewer, group.Key), group.Key, name, group.Count());
			})
			.OrderBy(row => row.Status).ToArray();
	}

	private static Relation Status(Player viewer, Player owner) {
		if (owner == null) return Relation.Unidentified;
		if (owner == viewer) return Relation.Own;
		if (PlayerRelationship.AtWar(viewer, owner)) return Relation.Enemy;
		if ((viewer.alliance != null && viewer.alliance == owner.alliance)
				|| Treaties.AgreementsBetween(viewer, owner).Any(d => d.dealSubType == DealSubType.MilitaryAlliance))
			return Relation.Ally;
		return Relation.Peace;
	}
}
