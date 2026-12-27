using System;
using System.Collections.Generic;
using System.Linq;
using C7Engine;

namespace C7GameData;

// The editor's Disasters page uses calendar years, including for the grace
// period. Variance is a percentage of that period, not a number of turns.
public class ScenarioPlague {
	public string Name;
	public int EarliestStart;
	public int Variance;
	public int Duration;
	public int Strength;
	public int GracePeriod;
	public int MaxOccurrences;

	public long? NextStart;
	public long? ActiveUntil;
	public int Occurrences;
	public int LastTurn = -1;
	public HashSet<ID> Affected = [];
	// Keep failed exposures across turns and saves. Repeated rolls against
	// every previous case made even a weak outbreak almost certain to spread.
	public HashSet<ID> Resisted = [];

	public ScenarioPlague Copy() {
		var copy = (ScenarioPlague)MemberwiseClone();
		copy.Affected = new(Affected);
		copy.Resisted = new(Resisted);
		return copy;
	}

	private long Schedule(long earliest) {
		long window = Math.Max(0L, GracePeriod) * Math.Clamp(Variance, 0, 100) / 100;
		return earliest + (window == 0 ? 0 : GameData.rng.Next((int)window));
	}

	internal void DoTurn(GameData game) {
		if (LastTurn >= game.turn || Duration <= 0 || Strength <= 0 || MaxOccurrences <= 0) return;
		LastTurn = game.turn;
		var time = game.timeOptions;
		int raw = time.GetRawNumber(game.turn);
		long year = time.baseUnit == TimeUnit.Years ? raw
			: (long)time.startYear + (raw - time.GetRawNumber(0)) / time.UnitsPerYear;
		if (ActiveUntil <= year) {
			Affected.Clear();
			Resisted.Clear();
			ActiveUntil = null;
		}
		if (ActiveUntil == null) {
			if (Occurrences >= MaxOccurrences) return;
			NextStart ??= Schedule(EarliestStart);
			if (year < NextStart) return;
			Occurrences++;
			ActiveUntil = year + Duration;
			NextStart = Occurrences < MaxOccurrences ? Schedule(ActiveUntil.Value + Math.Max(0, GracePeriod)) : null;
		}

		var sources = game.cities.Where(c => Affected.Contains(c.id)).ToList();
		var candidates = game.cities.Where(c => c.residents.Count > 1 && !Affected.Contains(c.id)
			&& !Resisted.Contains(c.id)).ToList();
		if (candidates.Count == 0) return;
		if (sources.Count == 0) {
			if (Affected.Count == 0) Expose(game, candidates[GameData.rng.Next(candidates.Count)]);
			return;
		}
		foreach (var city in candidates) {
			int distance = sources.Min(c => c.location.DistanceTo(city.location));
			if (distance <= 6) Expose(game, city, distance);
		}
	}

	// GCON_Plague describes the risk factors, but not their coefficients.
	// Use BIQ strength as the baseline. Nearby small towns get less exposure.
	internal int Risk(GameData game, City city) {
		int risk = Math.Clamp(Strength, 0, 100);
		if (city.residents.Count > city.owner.rules.MaximumLevel1CitySize) risk += risk / 4;
		if (city.HasWalls()) risk += risk / 4;
		var commerce = city.CurrentCommerceYieldRaw();
		if (commerce.taxes + commerce.beakers + commerce.happiness >= 8) risk += risk / 4;
		if (!city.IsCapital() && !game.GetTradeNetwork().ConnectedToCapital(city.owner, city)) risk /= 2;
		risk = Math.Min(100, risk);
		return city.owner.KnowsAdvance(t => t.DisablesDiseases) ? risk / 2 : risk;
	}

	internal static bool Susceptible(MapUnit unit) => unit.IsLandUnit() && !unit.unitType.isKing
		&& !unit.unitType.isFlag && !unit.IsLoaded() && !unit.IsArmy() && !unit.IsInArmy() && (unit.unitType.capacity == 0 || unit.IsEmpty());

	private void Expose(GameData game, City city, int distance = 0) {
		// At the fringe of the local radius exposure is weaker than at the source.
		int risk = Risk(game, city) * (8 - distance) / 8;
		if (GameData.rng.Next(100) >= risk) {
			Resisted.Add(city.id);
			return;
		}
		Affected.Add(city.id);
		city.RemoveRandomCitizen();
		string disease = string.IsNullOrWhiteSpace(Name) ? Translation.Tr("Plague") : Name;
		if (city.owner.isHuman)
			new MsgShowTemporaryPopup(city.owner.id, Translation.TrFormat("{0} lost a citizen to {1}.",
				city.name, disease), city.location).send();

		// At most one further casualty. Never remove an entire transport or army.
		var troops = city.location.unitsOnTile.Where(Susceptible).ToList();
		if (troops.Count == 0 || GameData.rng.Next(100) >= risk / 2) return;
		var lost = troops[GameData.rng.Next(troops.Count)];
		game.RemoveUnit(lost);
		if (lost.owner.isHuman)
			new MsgShowTemporaryPopup(lost.owner.id, Translation.TrFormat("{0} lost {1} to {2}.",
				city.name, Translation.Tr(lost.unitType.name), disease), city.location).send();
	}
}
