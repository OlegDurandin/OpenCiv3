using C7Engine;
using C7GameData;
using Godot;
using System;
using System.Linq;
using static Localization;
using static TouchBattle;

public partial class TouchForcesMenu {
	internal static void OpenBattle(Game game, Tile from, MapUnit[] units) {
		if (!TouchUI.Enabled || !game.CanInspectMap) return;
		var menu = new TouchForcesMenu(game, TouchRoster.Filter.All, 0);
		menu.Battles(from, units, () => {
			menu.CloseAndDelete();
			new TouchUnitMenu(game, from, units.ToList()).Open(new Vector2(16, 100));
		});
	}

	private string BattleAction(Mode mode) => mode switch {
		Mode.Fire => Tr("Shell"),
		Mode.Landing => Tr("Storm beach"),
		_ => Tr("Attack")
	};

	private void Battles(Tile from, MapUnit[] units, Action back) {
		rows.Clear();
		foreach (var plan in Targets(owner, from, units)) {
			var tile = plan.Tile;
			var defender = plan.Forces[0].Defender;
			string where = tile.cityAtTile?.name ?? TrName(tile.overlayTerrainType.DisplayName);
			string titleText = $"{BattleAction(plan.Mode)}  ·  {where} ({tile.XCoordinate}, {tile.YCoordinate})";
			string opponent = TrName(plan.Enemy.civilization.name);
			if (defender != MapUnit.NONE)
				opponent += $"  ·  {defender.GetDisplayName()}  {defender.CombatHitPoints()}/{defender.CombatMaxHitPoints()}";
			rows.Add(new(titleText + "   ›\n" + opponent, () => {
				game.TouchMap.centerCameraOnTile(tile);
				Attackers(from, plan, titleText, opponent, () => Battles(from, units, back));
			}, Unit: defender == MapUnit.NONE ? null : defender));
		}
		if (rows.Count == 0) rows.Add(new(Tr("No visible hostile targets in range.")));
		Page(Tr("Battle orders"), back);
	}

	private void Attackers(Tile from, Target plan, string heading, string opponent, Action back) {
		var selected = plan.Forces.ToHashSet();
		bool shell = plan.Mode == Mode.Fire;
		var sequence = plan.Forces.ToList();
		var limit = Limit.None;
		void Show(int offset, bool review = false, int scroll = 0) {
			rows.Clear();
			var group = sequence.Where(selected.Contains).ToArray();
			if (review && group.Length > 1) {
				bool odds = plan.Mode == Mode.Attack && group.All(s => s.Chance.HasValue);
				if (!odds && limit == Limit.EvenOdds) limit = Limit.None;
				string rule = limit switch {
					Limit.FirstLoss => Tr("Stop after losing one unit"),
					Limit.EvenOdds => Tr("Only attack at 50% or better"),
					_ => Tr("Continue while a target remains")
				};
				rows.Add(new(rule + "   ›\n" + Tr("Tap to change the stopping rule"), () => {
					limit = limit switch {
						Limit.None => Limit.FirstLoss,
						Limit.FirstLoss when odds => Limit.EvenOdds,
						_ => Limit.None
					};
					Show(offset, true, Offset);
				}, Heading: true));
				rows.Add(new(Tr("Tap a unit to move it up one place.")));
			} else if (review) limit = Limit.None;
			int index = 0;
			foreach (var strike in review ? group : sequence.ToArray()) {
				var unit = strike.Unit;
				bool marked = selected.Contains(strike);
				int position = index++;
				string label = review ? $"{position + 1}.  " + (position > 0 ? "↑  " : "") : marked ? "✓  " : "○  ";
				string forecast = shell ? TrFormat("Bombard: {0} (rate {1}, range {2})",
					unit.unitType.bombard, unit.unitType.rateOfFire, unit.unitType.bombardRange)
					: strike.Chance is double p ? TrFormat("Win vs first defender: {0}", TouchBattle.Percent(p))
					: TrFormat("Attack: {0}", unit.unitType.attack);
				void Tap() {
					if (review) {
						int a = sequence.IndexOf(group[position - 1]), b = sequence.IndexOf(strike);
						(sequence[a], sequence[b]) = (sequence[b], sequence[a]);
						Show(offset, true, Offset);
					} else {
						if (!selected.Add(strike)) selected.Remove(strike);
						Show(Offset);
					}
				}
				rows.Add(new(label + Detail(unit) + "\n" + forecast, review && position == 0 ? null : Tap, !review && marked, Unit: unit));
			}
			if (review) {
				string warning = shell && plan.Tile.HasCity() ? Tr("Shelling may damage the city.") : opponent;
				Page(heading + "\n" + warning, () => Show(offset), BattleAction(plan.Mode), () => {
					CloseAndDelete();
					var order = plan with { Forces = group };
					var player = owner;
					int start = turn;
					var summary = Tr("Used: {0}/{1} · Lost: {2}");
					var stopped = Tr("Stopped after a loss.");
					var low = Tr("Stopped: win chance below 50% or unknown.");
					new ActionToEngineMsg(async () => {
						var result = await Execute(EngineStorage.gameData, player, start, from, order, limit);
						string text = string.Format(summary, result.Used, group.Length, result.Lost);
						if (result.StoppedBy != Limit.None) text += "\n" + (result.StoppedBy == Limit.FirstLoss ? stopped : low);
						new MsgShowTemporaryPopup(player.id, text, plan.Tile).send();
					}).send();
				}, offset: scroll);
				return;
			}
			Page(heading + "\n" + opponent, back, $"{Tr("Review")} ({group.Length})",
				group.Length == 0 ? null : () => Show(Offset, true),
				group.Length == plan.Forces.Length ? Tr("Clear selection") : Tr("Select all"), () => {
					if (group.Length == plan.Forces.Length) selected.Clear();
					else selected.UnionWith(plan.Forces);
					Show(Offset);
				}, offset);
		}
		Show(0);
	}
}
