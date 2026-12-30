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

	public bool QueueProduction(GameData game, IProducible item) => SetProductionOrder(game, pendingProduction.Count, item);

	// The slot just past the last order is the empty slot. Validate before
	// replacing anything so a rejected edit doesn't lose the previous order.
	public bool SetProductionOrder(GameData game, int slot, IProducible item) {
		if (slot < 0 || slot > pendingProduction.Count || !ListProductionOptions(game).Contains(item))
			return false;
		bool append = slot == pendingProduction.Count;
		if ((append && pendingProduction.LastOrDefault() is Inflow) || (item is Inflow && slot < pendingProduction.Count - 1))
			return false;
		if (item is Building) {
			int index = pendingProduction.IndexOf(item);
			if (item == itemBeingProduced || (index >= 0 && index != slot))
				return false;
		}
		// Wealth and other inflows never finish, so nothing can wait behind them.
		if (itemBeingProduced is Inflow)
			SetItemBeingProduced(item);
		else if (append)
			pendingProduction.Add(item);
		else
			pendingProduction[slot] = item;
		return true;
	}

	public void ClearProductionQueue() => pendingProduction.Clear();

	public void RemoveOrder(int index) {
		if (index >= 0 && index < pendingProduction.Count)
			pendingProduction.RemoveAt(index);
	}

	public void MoveOrder(int index, int offset) {
		if (offset is -1 or 1) MoveOrderTo(index, index + offset);
	}

	// Indices refer to the final order of pending projects, excluding the
	// active project and the empty UI slot. Continuous production stays last.
	public bool MoveOrderTo(int from, int to) {
		if (from < 0 || to < 0 || from == to || from >= pendingProduction.Count || to >= pendingProduction.Count
				|| pendingProduction[from] is Inflow || pendingProduction[to] is Inflow)
			return false;
		var item = pendingProduction[from];
		pendingProduction.RemoveAt(from);
		pendingProduction.Insert(to, item);
		return true;
	}

	public void SaveProductionPlan() {
		owner.productionPlan = pendingProduction.Prepend(itemBeingProduced).Select(ProductionOrder.From).ToList();
	}

	public bool ApplyProductionPlan(GameData game) {
		var options = new Dictionary<ProductionOrder, IProducible>();
		foreach (var item in ListProductionOptions(game))
			options.TryAdd(ProductionOrder.From(item), item);
		var valid = owner.productionPlan.Where(order => order != null && options.ContainsKey(order))
			.Select(order => options[order]).ToList();
		if (valid.Count == 0)
			return false;
		pendingProduction.Clear();
		SetItemBeingProduced(valid[0]);
		// Saved templates can originate in a different version or ruleset.
		// Preserve repeat units, but buildings are unique and Wealth is final.
		foreach (var item in valid.Skip(1)) {
			if (itemBeingProduced is Inflow || pendingProduction.LastOrDefault() is Inflow) break;
			if (item is Building && (item == itemBeingProduced || pendingProduction.Contains(item))) continue;
			pendingProduction.Add(item);
		}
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

	// The center requests a fresh allocation without changing governor policy.
	// An explicit tile edit takes manual control only if it succeeds.
	public bool TryAssignCitizen(GameData game, Player player, Tile tile) {
		if (owner != player || !Tile.IsTileValid(tile)) return false;
		if (tile == location) {
			ReassignCitizens(game, manageMoods: true);
			return true;
		}
		if (!GetWorkableTiles().Contains(tile)) return false;

		if (tile.personWorkingTile is CityResident worker) {
			if (worker.city != this || worker.isResisting) return false;
			var specialist = owner.GetKnownSpecialists(game).FirstOrDefault();
			if (specialist == null) return false;
			tile.personWorkingTile = null;
			worker.tileWorked = Tile.NONE;
			worker.citizenType = specialist;
		} else {
			// Prefer a free specialist over a laborer, even on a barren tile.
			var resident = residents.Where(r => !r.isResisting).MinBy(r =>
				r.tileWorked == Tile.NONE ? -1 : r.tileWorked.FoodYield(this).yield +
					r.tileWorked.ProductionYield(this).yield + r.tileWorked.CommerceYield(this).yield);
			if (resident == null) return false;
			if (resident.tileWorked != Tile.NONE) resident.tileWorked.personWorkingTile = null;
			resident.tileWorked = tile;
			tile.personWorkingTile = resident;
			resident.citizenType = game.citizenTypes.Find(x => x.IsDefaultCitizen);
		}
		SetGovernor(game, GovernorFocus.Manual);
		return true;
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
