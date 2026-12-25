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
		void Show(int offset, bool review = false) {
			rows.Clear();
			var group = plan.Forces.Where(selected.Contains).ToArray();
			int index = 0;
			foreach (var strike in review ? group : plan.Forces) {
				var unit = strike.Unit;
				bool marked = selected.Contains(strike);
				string label = review ? $"{++index}.  " : marked ? "✓  " : "○  ";
				string forecast = shell ? TrFormat("Bombard: {0} (rate {1}, range {2})",
					unit.unitType.bombard, unit.unitType.rateOfFire, unit.unitType.bombardRange)
					: strike.Chance is double p ? TrFormat("Risk of defeat vs first defender: {0}%", Math.Round(100 * (1 - p)))
					: TrFormat("Attack: {0}", unit.unitType.attack);
				rows.Add(new(label + Detail(unit) + "\n" + forecast, review ? null : () => {
					if (!selected.Add(strike)) selected.Remove(strike);
					Show(Offset);
				}, !review && marked, Unit: unit));
			}
			if (review) {
				string warning = shell && plan.Tile.HasCity() ? Tr("Shelling may damage the city.") : opponent;
				Page(heading + "\n" + warning, () => Show(offset), BattleAction(plan.Mode), () => {
					CloseAndDelete();
					var order = plan with { Forces = group };
					var player = owner;
					int start = turn;
					var summary = Tr("Used: {0}/{1} · Lost: {2}");
					new ActionToEngineMsg(async () => {
						var result = await Execute(EngineStorage.gameData, player, start, from, order);
						new MsgShowTemporaryPopup(player.id, string.Format(summary, result.Used, group.Length, result.Lost), plan.Tile).send();
					}).send();
				});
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
