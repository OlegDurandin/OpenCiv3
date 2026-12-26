using C7GameData;
using System.Collections.Generic;
using System.Linq;
using static Localization;

public partial class TouchForcesMenu {
	internal static void OpenOrders(Game game, TouchRoster.Filter filter, int offset, MapUnit[] units) {
		if (!TouchUI.Enabled || !game.CanInspectMap) return;
		var menu = new TouchForcesMenu(game, filter, offset);
		menu.Commands(units);
	}

	private void Commands(MapUnit[] units, int offset = 0) {
		rows.Clear();
		void Add(UnitAction? command, string label) {
			var available = units.Select(u => TouchSquad.Plan(owner, u, command)).Where(o => o != null).ToArray();
			if (available.Length == 0) return;
			rows.Add(new($"{label}   ·   {available.Length}   ›", () => {
				int saved = Offset;
				ChooseUnits(label, available, () => Commands(units, saved));
			}));
		}
		Add(UnitAction.Fortify, Tr("Fortify"));
		Add(UnitAction.SentryEnemyOnly, Tr("Sentry Enemy Only"));
		Add(UnitAction.Sentry, Tr("Sentry"));
		Add(UnitAction.Hold, Tr("Skip turn"));
		Add(UnitAction.Automate, Tr("Automate"));
		Add(null, Tr("Wake fortified units and sentries"));
		if (rows.Count == 0) rows.Add(new(Tr("No group orders for these units.")));
		Page(Tr("Group orders") + "\n" + TrFormat("Units in current filter: {0}", units.Length), roster, offset: offset);
	}

	private void ChooseUnits(string label, TouchSquad.Order[] available, System.Action back) {
		var chosen = new HashSet<TouchSquad.Order>();
		var groups = available.GroupBy(o => o.Type).OrderBy(g => TrName(g.Key.name)).ToArray();
		void Toggle(IEnumerable<TouchSquad.Order> group) {
			if (group.All(chosen.Contains)) chosen.ExceptWith(group);
			else chosen.UnionWith(group);
			Show(Offset);
		}
		void Show(int scroll) {
			rows.Clear();
			foreach (var group in groups) {
				string name = TrName(group.Key.name);
				string toggle = group.All(chosen.Contains) ? Tr("Clear selection") : Tr("Select all");
				rows.Add(new($"{name}   ·   {group.Count(chosen.Contains)}/{group.Count()}   —   {toggle}",
					() => Toggle(group), Heading: true));
				foreach (var order in group) {
					bool marked = chosen.Contains(order);
					var unit = order.Unit;
					string status = unit.IsBusy() || unit.IsOnSentry ? StandingOrder(unit).status : Tr("Ready");
					rows.Add(new((marked ? "✓  " : "○  ") + Detail(unit) + "\n      " + status,
						() => Toggle([order]), marked, Unit: unit));
				}
			}
			string heading = label + "\n" + TrFormat("Selected units · {0}/{1}", chosen.Count, available.Length);
			Page(heading, back, Tr("Review"), chosen.Count == 0 ? null : () => {
				int saved = Offset;
				var orders = available.Where(chosen.Contains).ToArray();
				rows.Clear();
				foreach (var order in orders) rows.Add(new(Detail(order.Unit), Unit: order.Unit));
				Page(heading, () => Show(saved), Tr("Apply"), () => {
					var player = owner;
					int start = turn;
					Submit(orders[0].Origin, TrFormat("Group order: {0} ({1})", label, orders.Length),
						data => TouchSquad.Execute(data, player, start, orders));
				});
			}, chosen.Count == 0 ? Tr("Select all") : Tr("Clear selection"), () => {
				if (chosen.Count == 0) chosen.UnionWith(available);
				else chosen.Clear();
				Show(Offset);
			}, scroll);
		}
		Show(0);
	}
}
