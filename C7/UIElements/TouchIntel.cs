using System.Linq;
using System.Collections.Generic;
using C7GameData;
using C7Engine;

// A hover is observation only. Never establish contact or expose units under
// fog, cargo, a privateer's owner, or the rest of a foreign garrison.
internal static class TouchIntel {
	internal enum Relation { Enemy, Unidentified, Peace, Ally, Own }
	internal record Row(Relation Status, Player Owner, string Unit, int Count);

	internal static List<MapUnit> Visible(Player viewer, Tile tile, MapUnit selected = null) {
		if (!Tile.IsTileValid(tile) || !viewer.HasExploredTile(tile)
				|| !viewer.tileKnowledge.isActiveTile(tile) || tile.unitsOnTile.Count == 0)
			return [];

		var visible = tile.unitsOnTile.Where(u => u.hitPointsRemaining > 0 && !u.IsLoaded()
			&& u.IsVisibleTo(viewer)).ToList();
		if (visible.Count > 1 && tile.HasCity() && tile.cityAtTile.owner != viewer)
			return [tile.FindTopCombatUnit(selected ?? MapUnit.NONE, visible)];
		return visible;
	}

	internal static Row[] Inspect(Player viewer, Tile tile, MapUnit selected) {
		var visible = Visible(viewer, tile, selected);
		if (visible.Count == 0) return [];
		MapUnit top = visible.Contains(selected) ? selected : tile.FindTopCombatUnit(selected ?? MapUnit.NONE, visible);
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
