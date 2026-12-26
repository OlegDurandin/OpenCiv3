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
	internal readonly int Happy, Unhappy;
	internal readonly bool Disorder;
	internal bool DisorderRisk => !Disorder && Unhappy > Happy;
	internal readonly bool Resistance;
	internal readonly int Queued;

	internal TouchCityStatus(GameData game, City city) {
		City = city;
		Disorder = city.isInCivilDisorder;
		// Mirror the laborer count in RecalculateCitizenMoods without
		// recalculating it or resolving an existing riot during inspection.
		foreach (var person in city.residents) {
			if (person.citizenType == null || !person.IsLaborer) continue;
			if (person.mood == CityResident.Mood.Happy) Happy++;
			if (person.mood == CityResident.Mood.Unhappy) Unhappy++;
		}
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
		Filter.Trouble => Disorder || DisorderRisk || Resistance || GrowthState == Growth.Hunger,
		Filter.GrowthLimit => GrowthState is Growth.Aqueduct or Growth.Hospital,
		Filter.EmptyQueue => Queued == 0 && City.itemBeingProduced is not Inflow,
		_ => true,
	};
}
