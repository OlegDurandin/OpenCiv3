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
	private readonly Button extra, next, backButton;
	private Action previous, alternate, proceed;
	private record Row(string Text, Action Tap = null, bool Selected = false, bool Heading = false, MapUnit Unit = null);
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
		backButton = Command(footer, Tr("Back"), () => previous());
		extra = Command(footer, "", () => alternate());
		next = Command(footer, "", () => { if (game.CanInspectMap) proceed?.Invoke(); });
		next.AddThemeColorOverride("font_color", new Color("075fa1"));
		BuildRows(int.MaxValue, Width, Height, CreateRow);
	}

	private Action<int> CreateRow(Control line) {
		var button = new Button {
			Size = new Vector2(Width, Height), MouseFilter = MouseFilterEnum.Pass,
			Alignment = HorizontalAlignment.Left, ClipText = true, ClipContents = true,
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
		var hover = (StyleBoxFlat)button.GetThemeStylebox("hover").Duplicate();
		var down = (StyleBoxFlat)button.GetThemeStylebox("pressed").Duplicate();
		button.AddThemeStyleboxOverride("hover", hover);
		button.AddThemeStyleboxOverride("pressed", down);
		var sprite = new Sprite2D { Position = new Vector2(30, 30) };
		var tint = new Sprite2D();
		sprite.AddChild(tint);
		button.AddChild(sprite);
		Row current = null, pressed = null;
		button.ButtonDown += () => pressed = current;
		button.Pressed += () => {
			if (ReferenceEquals(pressed, current) && game.CanInspectMap) current?.Tap?.Invoke();
		};
		return index => {
			if (ReferenceEquals(current, rows[index])) return;
			var unit = rows[index].Unit;
			if (unit != null && unit != current?.Unit) {
				sprite.Scale = Vector2.One * (unit.IsWaterUnit() ? 0.62f : 0.72f);
				SpriteUtils.UpdateUnitSprites(game, unit, sprite, tint);
			}
			sprite.Visible = unit != null;
			float margin = sprite.Visible ? 58 : 10;
			normal.ContentMarginLeft = selected.ContentMarginLeft = heading.ContentMarginLeft = margin;
			hover.ContentMarginLeft = down.ContentMarginLeft = margin;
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
					TrFormat("{0} · {1} gold", TrName(q.To.name), q.Cost), () => Toggle([q]), marked, Unit: q.Unit));
			}
		}
		foreach (var q in offers.Where(q => q.Reason != Block.None)) {
			string why = q.Reason switch {
				Block.Passenger => Tr("On board"),
				Block.City => Tr("Move to one of your cities."),
				Block.Training => q.Unit.IsWaterUnit() ? Tr("Needs a harbor.") : q.Unit.IsAirUnit() ? Tr("Needs an airport.") : Tr("Needs barracks."),
				_ => Tr("Check technology and strategic resources.")
			};
			rows.Add(new(Detail(q.Unit) + "\n" + why, Unit: q.Unit));
		}
		if (rows.Count == 0) rows.Add(new(Tr("No upgrades for these units.")));
		string total = TrFormat("Selected: {0} · Cost: {1} · Treasury: {2}", selected.Count, cost, owner.gold);
		string balance = remaining < 0 ? TrFormat("Short by {0} gold", -remaining) : TrFormat("Remaining: {0} gold", remaining);
		Page(total + "\n" + balance, roster, Tr("Review"), selected.Count == 0 || remaining < 0 ? null : () => {
			int saved = Offset;
			rows.Clear();
			foreach (var q in orders) rows.Add(new(Detail(q.Unit) + "\n→  " + TrFormat("{0} · {1} gold", TrName(q.To.name), q.Cost), Unit: q.Unit));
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

	internal static void OpenArmies(Game game, TouchRoster.Filter filter, int offset) {
		if (!TouchUI.Enabled || !game.CanInspectMap) return;
		var menu = new TouchForcesMenu(game, filter, offset);
		menu.Armies();
	}

	private void Armies(int offset = 0) {
		rows.Clear();
		var forces = owner.units.Where(u => TouchRoster.Listed(owner, u)).ToArray();
		int number = 0;
		foreach (var army in forces.Where(u => u.IsArmy())) {
			var members = army.ArmyMembers().ToArray();
			var names = string.Join(", ", members.Select(m => m.GetDisplayName()));
			string label = $"#{++number}   {army.GetDisplayName()}   ·   {Where(army)}";
			if (members.Length > 0) label += "   ·   " + TrFormat("HP {0}/{1}", army.CombatHitPoints(), army.CombatMaxHitPoints());
			rows.Add(new($"{label}\n{members.Length}/{army.Capacity()}   {names}   ›",
				() => Army(army, members, Offset), Unit: army));
		}
		foreach (var leader in forces.Where(u => u.IsMilitaryLeader())) {
			string text = CanForm(leader) ? Tr("Build Army") : Tr("Military leader");
			rows.Add(new(Detail(leader) + "\n" + text + "   ›", () => Leader(leader, Offset), Heading: true, Unit: leader));
		}
		if (rows.Count == 0) rows.Add(new(Tr("No armies or military leaders.")));
		Page(Tr("Armies") + "   ·   " + number, roster, offset: offset);
	}

	private void Locate(MapUnit unit, Tile origin) {
		CloseAndDelete();
		game.VisitRosterUnit(unit, origin, TouchRoster.Filter.All, 0);
	}

	private void Leader(MapUnit leader, int offset) {
		var origin = leader.location;
		var player = owner;
		int start = turn;
		bool ready = CanForm(leader);
		rows.Clear();
		string reason = ready ? Tr("Creating an army consumes this leader.")
			: origin.cityAtTile?.owner != player ? Tr("Move to one of your cities.")
			: !MapUnit.CanSupportAnotherArmy(player) ? Tr("We do not have enough cities to support another army.")
			: Tr("The leader must be available to act.");
		rows.Add(new(reason));
		Page(Detail(leader), () => Armies(offset), Tr("Build Army"), ready ? () =>
			Submit(origin, Tr("Army created."), data => Form(data, player, start, leader, origin)) : null,
			Tr("On map"), () => Locate(leader, origin));
	}

	private void Army(MapUnit army, MapUnit[] members, int offset) {
		var origin = army.location;
		int capacity = army.Capacity();
		int free = capacity - members.Length;
		var candidates = origin.unitsOnTile.Where(u => CanAdd(army, u)).ToArray();
		var chosen = new HashSet<MapUnit>();

		string Stats(MapUnit u) => TrFormat("Attack {0} · Defense {1} · Moves {2}",
			u.unitType.attack, u.unitType.defense, u.MaxMovementPoints()) + "   ·   " + TrName(u.experienceLevel.displayName);
		string Summary(MapUnit[] formation, int speed) => TrFormat("Places: {0}/{1} · Speed: {2} · HP: {3}",
			formation.Length, capacity, speed, formation.Sum(u => u.hitPointsRemaining));

		void Suggestions(int scroll) {
			rows.Clear();
			void Option(Priority priority, string label) {
				var picks = Suggest(army, candidates, chosen, priority);
				if (picks.Length == 0) return;
				var formation = members.Concat(chosen).Concat(picks).ToArray();
				int speed = MapUnit.FormationMovementPoints(formation);
				string names = string.Join(", ", picks.Select(u => u.GetDisplayName()));
				rows.Add(new($"{label}   ·   +{picks.Length}   {names}\n{Summary(formation, speed)}", () => {
					chosen.UnionWith(picks);
					Show(0);
				}));
			}
			Option(Priority.Attack, Tr("Best attack"));
			Option(Priority.Defense, Tr("Best defense"));
			Option(Priority.Speed, Tr("Fastest units"));
			Page(Tr("Suggest reinforcements") + "\n" + Tr("Keeps your picks. Review before adding."),
				() => Show(scroll));
		}

		void Show(int scroll) {
			rows.Clear();
			if (chosen.Count < free && chosen.Count < candidates.Length)
				rows.Add(new(Tr("Suggest reinforcements") + "   ›", () => Suggestions(Offset), Heading: true));
			if (chosen.Count > 0) rows.Add(new(Tr("Clear selection"), () => { chosen.Clear(); Show(0); }, Heading: true));
			foreach (var member in members)
				rows.Add(new(Tr("In army") + "   ·   " + Detail(member) + "\n" + Stats(member), Unit: member));
			if (candidates.Length == 0) {
				rows.Add(new(free <= 0 ? Tr("Army is full.") : army.IsLoaded() ? Tr("On board")
					: origin.cityAtTile?.owner != owner ? Tr("Move to one of your cities.") : Tr("No available combat units here.")));
			}
			foreach (var unit in candidates) {
				bool marked = chosen.Contains(unit);
				rows.Add(new((marked ? "✓  " : "○  ") + Detail(unit) + "\n" + Stats(unit),
					!marked && chosen.Count >= free ? null : () => {
						if (!chosen.Add(unit)) chosen.Remove(unit);
						Show(Offset);
					}, marked, Unit: unit));
			}
			var added = candidates.Where(chosen.Contains).ToArray();
			var formation = members.Concat(added).ToArray();
			int speed = formation.Length == 0 ? army.MaxMovementPoints() : MapUnit.FormationMovementPoints(formation);
			string name = army.GetDisplayName() + "   ·   " + Where(army);
			if (members.Length > 0 && speed < army.MaxMovementPoints())
				name = TrFormat("Army will slow down: {0} → {1}", army.MaxMovementPoints(), speed);
			string title = name + "\n" + Summary(formation, speed);
			Page(title, () => Armies(offset), Tr("Review"), added.Length == 0 ? null : () => {
				int saved = Offset;
				var player = owner;
				int start = turn;
				var orders = added.Select(u => new Recruit(u, u.unitType)).ToArray();
				rows.Clear();
				string warning = army.unitType.actions.Contains(UnitAction.Unload)
					? Tr("Add these units to the army?") : Tr("These units cannot leave the army.");
				rows.Add(new(warning, Heading: true));
				foreach (var unit in added) rows.Add(new("+  " + Detail(unit) + "\n" + Stats(unit), Unit: unit));
				Page(title, () => Show(saved), Tr("Reinforce"), () => {
					Submit(origin, TrFormat("Units added to army: {0}", orders.Length), data => {
						if (!Reinforce(data, player, start, army, origin, members, orders)) return false;
						new MsgUnitMoved(army).send();
						return true;
					});
				});
			}, Tr("On map"), () => Locate(army, origin), scroll);
		}
		Show(0);
	}
}
