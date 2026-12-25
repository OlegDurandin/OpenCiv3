using C7Engine;
using C7GameData;
using Godot;
using System;
using System.Collections.Generic;
using System.Linq;
using static Localization;
using static TouchForces;

public partial class TouchForcesMenu : TouchListMenu {
	private const int Width = 516;
	private const int Height = 60;
	private readonly Player owner;
	private readonly int turn;
	private readonly Action roster;
	private readonly Label title;
	private readonly Button extra, next;
	private Action previous, alternate, proceed;
	private record Row(string Text, Action Tap = null, bool Selected = false, bool Heading = false);
	private readonly List<Row> rows = [];

	private TouchForcesMenu(Game game, TouchRoster.Filter filter, int offset) : base(game) {
		owner = game.controller;
		turn = EngineStorage.gameData.turn;
		roster = () => {
			CloseAndDelete();
			TouchRosterMenu.ShowRoster(game, filter, offset);
		};
		title = new Label {
			CustomMinimumSize = new Vector2(Width, 56), SizeFlagsHorizontal = SizeFlags.ExpandFill,
			HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center,
			ClipText = true
		};
		title.AddThemeStyleboxOverride("normal", new StyleBoxFlat { BgColor = new Color("e6d3a5") });
		title.AddThemeColorOverride("font_color", new Color("513b1c"));
		NewBar(0).AddChild(title);
		Command(footer, Tr("Back"), () => previous());
		extra = Command(footer, "", () => alternate());
		next = Command(footer, "", () => { if (game.CanInspectMap) proceed?.Invoke(); });
		next.AddThemeColorOverride("font_color", new Color("075fa1"));
		BuildRows(int.MaxValue, Width, Height, CreateRow);
	}

	private Action<int> CreateRow(Control line) {
		var button = new Button {
			Size = new Vector2(Width, Height), MouseFilter = MouseFilterEnum.Pass,
			Alignment = HorizontalAlignment.Left, ClipText = true,
			TextOverrunBehavior = TextServer.OverrunBehavior.TrimEllipsis
		};
		line.AddChild(button);
		var normal = (StyleBoxFlat)button.GetThemeStylebox("normal").Duplicate();
		normal.BorderWidthBottom = 1;
		normal.BorderColor = new Color("d6c399");
		var heading = (StyleBoxFlat)normal.Duplicate();
		heading.BgColor = new Color("eadfbe");
		var selected = (StyleBoxFlat)normal.Duplicate();
		selected.BgColor = new Color("a7d4cb");
		button.AddThemeStyleboxOverride("disabled", normal);
		button.AddThemeColorOverride("font_disabled_color", new Color("695631"));
		Row current = null, pressed = null;
		button.ButtonDown += () => pressed = current;
		button.Pressed += () => {
			if (ReferenceEquals(pressed, current) && game.CanInspectMap) current?.Tap?.Invoke();
		};
		return index => {
			if (ReferenceEquals(current, rows[index])) return;
			current = rows[index];
			button.Disabled = current.Tap == null;
			button.Text = current.Text;
			button.AddThemeStyleboxOverride("normal", current.Selected ? selected : current.Heading ? heading : normal);
			button.AddThemeColorOverride("font_color", new Color(current.Heading ? "075fa1" : "352712"));
		};
	}

	private void Page(string text, Action back, string action = null, Action apply = null,
			string other = null, Action secondary = null, int offset = 0) {
		title.Text = text;
		previous = back;
		alternate = secondary;
		proceed = apply;
		extra.Visible = secondary != null;
		extra.Text = other ?? "";
		next.Visible = action != null;
		next.Text = action ?? "";
		next.Disabled = apply == null;
		ShowRows(rows.Count, offset);
	}

	private void Submit(Tile location, string success, Func<GameData, bool> apply) {
		CloseAndDelete();
		var id = owner.id;
		string failure = Tr("Group orders cancelled: selection changed.");
		new ActionToEngineMsg(() => {
			bool done = apply(EngineStorage.gameData);
			new MsgShowTemporaryPopup(id, done ? success : failure, location).send();
		}).send();
	}

	private static string Where(MapUnit unit) =>
		unit.location.cityAtTile?.name ?? $"({unit.location.XCoordinate}, {unit.location.YCoordinate})";

	private string Detail(MapUnit unit) =>
		$"{unit.GetDisplayName()}   ·   {TrFormat("HP {0}/{1}", unit.CombatHitPoints(), unit.CombatMaxHitPoints())}   ·   {Where(unit)}";

	internal static void OpenUpgrades(Game game, TouchRoster.Filter filter, int offset, MapUnit[] units) {
		if (!TouchUI.Enabled || !game.CanInspectMap) return;
		var menu = new TouchForcesMenu(game, filter, offset);
		menu.offers = units.Where(u => u.unitType.actions.Contains(UnitAction.Upgrade) && u.unitType.upgradesTo.Count > 0)
			.Select(u => Offer(EngineStorage.gameData, u)).OrderBy(q => q.Reason != Block.None)
			.ThenBy(q => TrName(q.From.name)).ThenBy(q => Where(q.Unit)).ToArray();
		menu.Upgrades();
	}

	private Quote[] offers;
	private readonly HashSet<Quote> selected = [];

	private void Upgrades(int offset = 0) {
		rows.Clear();
		var orders = offers.Where(selected.Contains).ToArray();
		long cost = orders.Sum(q => (long)q.Cost);
		long remaining = owner.gold - cost;
		void Toggle(IEnumerable<Quote> group) {
			if (group.All(selected.Contains)) selected.ExceptWith(group);
			else selected.UnionWith(group);
			Upgrades(Offset);
		}
		foreach (var group in offers.Where(q => q.Reason == Block.None).GroupBy(q => q.From)) {
			bool all = group.All(selected.Contains);
			rows.Add(new($"{TrName(group.Key.name)}   ·   {group.Count()}   —   " + (all ? Tr("Clear selection") : Tr("Select all")),
				() => Toggle(group), Heading: true));
			foreach (var q in group) {
				bool marked = selected.Contains(q);
				rows.Add(new((marked ? "✓  " : "○  ") + Detail(q.Unit) + "\n      →  " +
					TrFormat("{0} · {1} gold", TrName(q.To.name), q.Cost), () => Toggle([q]), marked));
			}
		}
		foreach (var q in offers.Where(q => q.Reason != Block.None)) {
			string why = q.Reason switch {
				Block.Passenger => Tr("On board"),
				Block.City => Tr("Move to one of your cities."),
				Block.Training => q.Unit.IsWaterUnit() ? Tr("Needs a harbor.") : q.Unit.IsAirUnit() ? Tr("Needs an airport.") : Tr("Needs barracks."),
				_ => Tr("Check technology and strategic resources.")
			};
			rows.Add(new(Detail(q.Unit) + "\n" + why));
		}
		if (rows.Count == 0) rows.Add(new(Tr("No upgrades for these units.")));
		string total = TrFormat("Selected: {0} · Cost: {1} · Treasury: {2}", selected.Count, cost, owner.gold);
		string balance = remaining < 0 ? TrFormat("Short by {0} gold", -remaining) : TrFormat("Remaining: {0} gold", remaining);
		Page(total + "\n" + balance, roster, Tr("Review"), selected.Count == 0 || remaining < 0 ? null : () => {
			int saved = Offset;
			rows.Clear();
			foreach (var q in orders) rows.Add(new(Detail(q.Unit) + "\n→  " + TrFormat("{0} · {1} gold", TrName(q.To.name), q.Cost)));
			Page(total + "\n" + balance, () => Upgrades(saved), Tr("Upgrade"), () => {
				var player = owner;
				int start = turn;
				var active = game.CurrentlySelectedUnit;
				Submit(orders[0].Origin, TrFormat("Upgraded: {0} · Spent: {1} gold", orders.Length, cost), data => {
					if (!Upgrade(data, player, start, orders)) return false;
					if (orders.Any(q => q.Unit == active)) new MsgUnitMoved(active).send();
					return true;
				});
			});
		}, selected.Count == 0 ? Tr("Within budget") : Tr("Clear selection"), () => {
			if (selected.Count > 0) selected.Clear();
			else selected.UnionWith(Affordable(offers, owner.gold));
			Upgrades(Offset);
		}, offset);
	}
}
