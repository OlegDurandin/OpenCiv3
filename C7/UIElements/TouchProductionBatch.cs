using C7GameData;
using C7GameData.Save;
using System.Collections.Generic;
using System.Linq;

// Keep previews read-only. In particular, applying a template must never
// substitute the subset of projects available to a particular city.
internal sealed class TouchProductionBatch {
	internal enum Mode { Append, Now, Replace, Pending }
	internal enum Block { None, Changed, Unavailable, Continuous, Duplicate, Exclusive, Unchanged }
	internal record Row(City City, IProducible[] Before, Block Reason, string Project = null);

	private readonly Player owner;
	private readonly int turn;
	private readonly ProductionOrder[] orders;
	private readonly Mode mode;
	private bool applied;
	internal readonly Row[] Rows;

	internal static IProducible[] Current(City city) =>
		city.ProductionQueue.Prepend(city.itemBeingProduced).ToArray();

	internal TouchProductionBatch(GameData data, Player owner, IEnumerable<City> cities,
			IEnumerable<ProductionOrder> orders, Mode mode) {
		this.owner = owner;
		turn = data.turn;
		this.orders = orders.ToArray();
		this.mode = mode;
		var selected = cities.Distinct().ToArray();
		Rows = new Row[selected.Length];
		for (int i = 0; i < selected.Length; i++)
			Rows[i] = Check(data, selected[i], out _);
	}

	private Row Check(GameData data, City city, out List<IProducible> items) {
		items = [];
		var before = Current(city);
		if (city.owner != owner || city.location.cityAtTile != city || !owner.cities.Contains(city))
			return new(city, before, Block.Changed);
		if (mode == Mode.Pending && orders.Length == 0)
			return new(city, before, before.Length > 1 ? Block.None : Block.Unchanged);
		if (orders.Length == 0 || (mode == Mode.Now && orders.Length != 1)
				|| (mode == Mode.Pending && before[0] == null))
			return new(city, before, Block.Unavailable);
		var options = new Dictionary<ProductionOrder, IProducible>();
		foreach (var item in city.ListProductionOptions(data))
			options.TryAdd(ProductionOrder.From(item), item);

		var retained = mode == Mode.Pending ? before.Take(1) : mode == Mode.Append ? before : [];
		var seen = retained.OfType<Building>().ToHashSet();
		IProducible previous = retained.LastOrDefault();
		foreach (var order in orders) {
			if (previous is Inflow)
				return new(city, before, Block.Continuous, previous.name);
			if (!options.TryGetValue(order, out var item))
				return new(city, before, Block.Unavailable, order.Name);
			if (item is Building building) {
				if (!seen.Add(building))
					return new(city, before, Block.Duplicate, item.name);
				if (building.IsGreatWonder() || building.isSmallWonder || building.isCenterOfEmpire || building.spaceshipPart != null) {
					if (Rows.Length > 1 || owner.cities.Any(c => c != city && c.ProductionQueue.Contains(item)))
						return new(city, before, Block.Exclusive, item.name);
				}
			}
			items.Add(item);
			previous = item;
		}
		return new(city, before, mode == Mode.Pending && city.ProductionQueue.SequenceEqual(items)
			? Block.Unchanged : Block.None);
	}

	internal int Apply(GameData data, Player player) {
		if (applied || player != owner || data.turn != turn) return 0;
		applied = true;
		int count = 0;
		foreach (var row in Rows) {
			var city = row.City;
			if (row.Reason != Block.None || !row.Before.SequenceEqual(Current(city))
					|| Check(data, city, out var items).Reason != Block.None) continue;

			// Check has validated the entire sequence against the live options
			// on this turn. No turn processing occurs between these UI edits.
			if (mode is Mode.Replace or Mode.Pending) city.ClearProductionQueue();
			if (mode is Mode.Replace or Mode.Now || mode == Mode.Append && city.itemBeingProduced == null) {
				city.SetItemBeingProduced(items[0]);
				items.RemoveAt(0);
			}
			foreach (var item in items)
				city.QueueProduction(data, item);
			count++;
		}
		return count;
	}
}
