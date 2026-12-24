using System.Collections.Generic;
using System.Linq;
using C7Engine;
using C7Engine.Pathing;
using C7GameData.Save;

namespace C7GameData;

public enum GovernorFocus { Manual, Balanced, Growth, Production, Commerce }

public partial class City {
	// Only future orders. The active project retains its accumulated shields.
	private readonly List<IProducible> pendingProduction = [];
	public IReadOnlyList<IProducible> ProductionQueue => pendingProduction;
	public GovernorFocus Governor { get; internal set; }
	public Tile RallyPoint { get; internal set; }

	public bool QueueProduction(GameData game, IProducible item) {
		if (pendingProduction.LastOrDefault() is Inflow || !ListProductionOptions(game).Contains(item))
			return false;
		if (item is Building && (item == itemBeingProduced || pendingProduction.Contains(item)))
			return false;
		// Wealth and other inflows never finish, so nothing can wait behind them.
		if (itemBeingProduced is Inflow)
			SetItemBeingProduced(item);
		else
			pendingProduction.Add(item);
		return true;
	}

	public void RemoveOrder(int index) {
		if (index >= 0 && index < pendingProduction.Count)
			pendingProduction.RemoveAt(index);
	}

	public void MoveOrder(int index, int offset) {
		int target = index + offset;
		if (offset is not (-1 or 1) || index < 0 || target < 0 || index >= pendingProduction.Count || target >= pendingProduction.Count
				|| pendingProduction[index] is Inflow || pendingProduction[target] is Inflow)
			return;
		(pendingProduction[index], pendingProduction[target]) = (pendingProduction[target], pendingProduction[index]);
	}

	public void SaveProductionPlan() {
		owner.productionPlan = pendingProduction.Prepend(itemBeingProduced).Select(ProductionOrder.From).ToList();
	}

	public bool ApplyProductionPlan(GameData game) {
		var options = new Dictionary<ProductionOrder, IProducible>();
		foreach (var item in ListProductionOptions(game))
			options.TryAdd(ProductionOrder.From(item), item);
		var valid = owner.productionPlan.Where(options.ContainsKey).Select(order => options[order]).ToList();
		if (valid.Count == 0)
			return false;
		pendingProduction.Clear();
		SetItemBeingProduced(valid[0]);
		pendingProduction.AddRange(valid.Skip(1));
		return true;
	}

	internal IProducible NextOrder(GameData game) {
		if (pendingProduction.Count == 0)
			return null;
		// Resources, upgrades and wonders can change while an order waits.
		var options = ListProductionOptions(game).ToHashSet();
		while (pendingProduction.Count > 0) {
			var next = pendingProduction[0];
			pendingProduction.RemoveAt(0);
			if (options.Contains(next))
				return next;
			if (owner.isHuman)
				new MsgShowTemporaryPopup(owner.id, Translation.TrFormat("{0} skipped {1} because it is no longer available.", name, Translation.Tr(next.name)), location).send();
		}
		return null;
	}

	public void SetGovernor(GameData game, GovernorFocus focus) {
		Governor = focus;
		if (focus != GovernorFocus.Manual)
			ReassignCitizens(game, manageMoods: true);
	}

	public bool SetRallyPoint(Tile target, bool wholeContinent = false) {
		if (target != null && (!Tile.IsTileValid(target) || !owner.tileKnowledge.isTileKnown(target)
				|| (target.OwningPlayer() is Player other && other != owner)))
			return false;
		if (wholeContinent) {
			foreach (var city in owner.cities.Where(IsOnSameContinentAs))
				city.RallyPoint = target;
		} else {
			RallyPoint = target;
		}
		return true;
	}

	private void RallyNewUnit(MapUnit unit) {
		if (!Tile.IsTileValid(RallyPoint) || RallyPoint == location || unit.IsAirUnit() || unit.unitType.immobile
				|| unit.unitType.isSettler || unit.unitType.isWorker || unit.unitType.isKing || unit.IsMissile()
				|| (unit.IsLandUnit() && !RallyPoint.IsLand()) || (unit.IsWaterUnit() && RallyPoint.IsLand() && !RallyPoint.HasCity()))
			return;

		// Assign an ordinary go-to order. Movement happens on the owner's turn.
		TilePath route = PathingAlgorithmChooser.GetAlgorithm(unit, rally: true).PathFrom(location, RallyPoint, unit);
		if (route.PathLength() > 0)
			unit.path = route;
	}

	internal void RestoreOrders(IEnumerable<IProducible> orders) {
		pendingProduction.AddRange(orders.Where(item => item != null));
	}

	internal void ClearOrders() {
		pendingProduction.Clear();
		Governor = GovernorFocus.Manual;
		RallyPoint = null;
	}
}
