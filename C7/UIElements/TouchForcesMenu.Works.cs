using C7Engine;
using C7GameData;
using Godot;
using System;
using System.Linq;
using static Localization;

public partial class Game {
	private TouchWorks workPlans;
	internal TouchWorks WorkPlans => workPlans ??= new();

	private void ContinueWorkPlans() {
		if (workPlans == null || !workPlans.HasProjects) return;
		int turn = EngineStorage.gameData.turn;
		string stopped = Tr("Road plan interrupted");
		var player = controller;
		new ActionToEngineMsg(() => workPlans.Continue(turn, tile =>
			new MsgShowTemporaryPopup(player.id, stopped, tile).send())).send();
	}
}

public partial class TouchForcesMenu {
	internal static void OpenWorks(Game game, Tile from, MapUnit[] crew) {
		if (!TouchUI.Enabled || !game.CanInspectMap || crew.Length == 0) return;
		var menu = new TouchForcesMenu(game, TouchRoster.Filter.Workers, 0);
		menu.Works(from, crew);
	}

	private void Works(Tile from, MapUnit[] units) {
		var plans = game.WorkPlans;
		var crew = units.Where(u => plans.Ready(owner, u)).ToArray();
		void Back() {
			CloseAndDelete();
			new TouchUnitMenu(game, from, from.unitsOnTile.Where(u => TouchRoster.Listed(owner, u)).ToList())
				.Open(new Vector2(16, 100));
		}
		void Return() => Works(from, units);
		rows.Clear();
		foreach (var plan in units.Select(plans.Active).Where(p => p != null).Distinct()) {
			string stop = TrFormat("Cancel road plan · {0}", plan.Route.City.name);
			rows.Add(new(stop + "   ›", () => {
				rows.Clear();
				foreach (var u in plan.Crew) rows.Add(new(Detail(u), Unit: u));
				Page(stop + "\n" + Tr("Work already started here will finish."), Return, Tr("Cancel route"), () => {
					plans.Cancel(plan);
					CloseAndDelete();
				});
			}, Heading: true));
		}
		if (crew.Length > 0) {
			var jobs = EngineStorage.gameData.Terraforms.Where(TouchWorks.SharedJob)
				.Where(t => crew.All(u => u.unitType.terraformActions.Contains(t))).ToArray();
			var road = jobs.FirstOrDefault(t => t.ProvidesRoad());
			if (road != null && owner.cities.Count > 0)
				rows.Add(new(Tr("Roads to cities and nearby tiles") + "   ›", () => Roads(from, crew, road, Return), Heading: true));
			foreach (var job in jobs.Where(t => crew.All(u => u.CanPerformTerraformAction(t)))) {
				string name = Tr(C7Action.ToTooltip(job.UIAction) ?? job.Name);
				string label = TrPlural("{1} ({0} turn)", "{1} ({0} turns)", TouchWorks.Turns(from, crew, job), name);
				var replacement = from.overlays.GetReplacementTarget(job);
				if (replacement != null) label += "\n" + TrFormat("Replaces {0}", Tr(replacement.key.Capitalize()));
				rows.Add(new(label + "   ›", () => ReviewWork(from, crew, job, null, label, Return)));
			}
			foreach (var unit in crew) rows.Add(new(Detail(unit), Unit: unit));
		}
		Page(TrFormat("Work crew · {0} ready", crew.Length), Back);
	}

	private void Roads(Tile from, MapUnit[] crew, Terraform road, Action back) {
		rows.Clear();
		void Add(TouchWorks.Route route) {
			string label = TrFormat(route.Area ? "Roads around {0}" : "Road to {0}", route.City.name);
			string time = TrFormat("Tiles: {0} · Work turns: ~{1}", route.Sites.Length, route.Sites.Sum(t => TouchWorks.Turns(t, crew, road)));
			rows.Add(new(label + "   ›\n" + time, () =>
				ReviewWork(from, crew, road, route, label + "\n" + time, () => Roads(from, crew, road, back)), Heading: route.Area));
		}
		if (from.cityAtTile?.owner == owner && TouchWorks.District(from.cityAtTile, crew, road) is { } area) Add(area);
		foreach (var route in TouchWorks.Roads(owner, from, crew, road)) Add(route);
		if (rows.Count == 0) rows.Add(new(Tr("No missing roads on reachable routes.")));
		Page(Tr("Roads to cities and nearby tiles"), back);
	}

	private void ReviewWork(Tile from, MapUnit[] crew, Terraform job, TouchWorks.Route route, string heading, Action back) {
		rows.Clear();
		if (route != null) {
			rows.Add(new(Tr("After loading, only the current tile job resumes."), Heading: true));
			foreach (var tile in route.Sites) {
				string terrain = TrName(tile.overlayTerrainType.DisplayName);
				rows.Add(new($"{terrain} ({tile.XCoordinate}, {tile.YCoordinate})   ›", () => game.TouchMap.centerCameraOnTile(tile)));
			}
		}
		foreach (var unit in crew) rows.Add(new(Detail(unit), Unit: unit));
		Page(heading, back, Tr("Start work"), () => {
			CloseAndDelete();
			var player = owner;
			var plans = game.WorkPlans;
			int start = turn;
			string done = TrFormat("Workers assigned: {0}", crew.Length);
			string failed = Tr("Group orders cancelled: selection changed.");
			new ActionToEngineMsg(async () => {
				bool ok = await plans.Start(EngineStorage.gameData, start, player, crew, from, job, route);
				new MsgShowTemporaryPopup(player.id, ok ? done : failed, from).send();
			}).send();
		});
	}
}
