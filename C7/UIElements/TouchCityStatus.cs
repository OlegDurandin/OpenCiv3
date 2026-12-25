using C7GameData;

// Read the city's current forecast once when opening the list. Never advance
// production or recalculate moods while browsing the map.
internal sealed class TouchCityStatus {
	internal enum Filter { All, Trouble, GrowthLimit, EmptyQueue }
	internal enum Growth { Growing, Stable, Hunger, Aqueduct, Hospital }

	internal readonly City City;
	internal readonly int GrowthTurns;
	internal readonly Growth GrowthState;
	internal readonly int? ProductionTurns;
	internal readonly bool Disorder;
	internal readonly bool Resistance;
	internal readonly int Queued;

	internal TouchCityStatus(GameData game, City city) {
		City = city;
		Disorder = city.isInCivilDisorder;
		Resistance = city.ResisterCount() > 0;
		GrowthTurns = city.TurnsUntilGrowth();
		GrowthState = GrowthTurns switch {
			int.MinValue => Growth.Hunger,
			int.MaxValue when city.CanGrowPopulationBy(1, game) => Growth.Stable,
			int.MaxValue when city.residents.Count <= city.owner.rules.MaximumLevel1CitySize => Growth.Aqueduct,
			int.MaxValue => Growth.Hospital,
			_ => Growth.Growing
		};
		Queued = city.ProductionQueue.Count;
		if (city.itemBeingProduced is not null and not Inflow) {
			int turns = city.TurnsUntilProductionFinished();
			if (turns != int.MaxValue) ProductionTurns = turns;
		}
	}

	internal bool Matches(Filter filter) => filter switch {
		Filter.Trouble => Disorder || Resistance || GrowthState == Growth.Hunger,
		Filter.GrowthLimit => GrowthState is Growth.Aqueduct or Growth.Hospital,
		Filter.EmptyQueue => Queued == 0 && City.itemBeingProduced is not Inflow,
		_ => true,
	};
}
