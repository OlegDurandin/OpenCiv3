using C7GameData;
using Godot;
using System;
using System.Linq;
using static Localization;

public partial class TouchForcesMenu {
	internal static void OpenAir(Game game, Tile from, MapUnit[] units) {
		if (!TouchUI.Enabled || !game.CanInspectMap) return;
		var menu = new TouchForcesMenu(game, TouchRoster.Filter.All, 0);
		menu.AirMissions(from, units);
	}

	private void AirMissions(Tile from, MapUnit[] units) {
		rows.Clear();
		foreach (var mission in new[] { UnitAction.Rebase, UnitAction.Bombing }) {
			var planes = units.Where(u => TouchAir.Ready(owner, u, mission)).Distinct()
				.OrderByDescending(u => u.unitType.operationalRange).ToArray();
			if (planes.Length == 0) continue;
			string action = Tr(mission == UnitAction.Rebase ? "Rebase" : "Bombing");
			rows.Add(new($"{action}  ·  {planes.Length}   ›",
				() => AirSelection(from, planes, mission, action, () => AirMissions(from, units)), Unit: planes[0]));
		}
		Page(Tr("Air orders"), () => {
			CloseAndDelete();
			new TouchUnitMenu(game, from, units.ToList()).Open(new Vector2(16, 100));
		});
	}

	private void AirSelection(Tile from, MapUnit[] planes, UnitAction mission, string action, Action back) {
		var selected = planes.ToHashSet();
		void Show(int offset) {
			rows.Clear();
			foreach (var plane in planes) {
				bool marked = selected.Contains(plane);
				int range = plane.unitType.operationalRange * (mission == UnitAction.Rebase ? MapUnit.RebaseRangeFactor : 1);
				rows.Add(new((marked ? "✓  " : "○  ") + Detail(plane) + "\n" + TrFormat("Flight range: {0}", range), () => {
					if (!selected.Add(plane)) selected.Remove(plane);
					Show(Offset);
				}, marked, Unit: plane));
			}
			Page(action, back, $"{Tr("Target")} ({selected.Count})", selected.Count == 0 ? null : () => {
				CloseAndDelete();
				game.BeginAirOrder(new(owner, turn, from, mission, planes.Where(selected.Contains).ToArray()));
			}, selected.Count == planes.Length ? Tr("Clear selection") : Tr("Select all"), () => {
				if (selected.Count == planes.Length) selected.Clear();
				else selected.UnionWith(planes);
				Show(Offset);
			}, offset);
		}
		Show(0);
	}
}
