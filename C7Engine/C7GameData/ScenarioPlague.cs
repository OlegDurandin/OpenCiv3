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
		var candidates = game.cities.Where(c => !Affected.Contains(c.id) && !Resisted.Contains(c.id)
			&& (c.residents.Count > 1 || c.location.unitsOnTile.Any(Susceptible))).ToList();
		if (candidates.Count == 0) return;
		if (sources.Count == 0) {
			if (Affected.Count == 0) Expose(game, candidates[GameData.rng.Next(candidates.Count)]);
			return;
		}
		foreach (var city in candidates) {
			int risk = ExposureRisk(game, city, sources);
			if (risk > 0) Expose(game, city, risk);
		}
	}

	// GCON_Plague describes the risk factors, but not their coefficients.
	// Use BIQ strength as the baseline. Nearby small towns get less exposure.
	internal int Risk(GameData game, City city) {
		int risk = Math.Clamp(Strength, 0, 100);
		if (city.residents.Count > city.owner.rules.MaximumLevel1CitySize) risk += risk / 4;
		if (city.HasWalls()) risk += risk / 4;
		// Exposure follows trade on worked tiles. Moving the science
		// slider or converting taxes into beakers is not a new trade link.
		if (city.TileCommerce(city.owner.government) >= 8) risk += risk / 4;
		if (!city.IsCapital() && !game.GetTradeNetwork().ConnectedToCapital(city.owner, city)) risk /= 2;
		risk = Math.Min(100, risk);
		return city.owner.KnowsAdvance(t => t.DisablesDiseases) ? risk / 2 : risk;
	}

	internal static bool Susceptible(MapUnit unit) => unit.IsLandUnit() && !unit.unitType.isKing
		&& !unit.unitType.isFlag && !unit.IsLoaded() && !unit.IsArmy() && !unit.IsInArmy() && (unit.unitType.capacity == 0 || unit.IsEmpty());

	// These ranges are model parameters, not extra BIQ fields. A trade
	// connection can bridge water, proximity alone cannot. Use the strongest
	// exposure this turn, independent of city order, with a single roll.
	internal int ExposureRisk(GameData game, City city, IEnumerable<City> sources) {
		int localRadius = 3 + Math.Clamp(Strength, 0, 100) / 25;
		int best = 0;
		foreach (var source in sources) {
			int distance = source.location.DistanceTo(city.location);
			if (distance > localRadius + 2) continue;
			bool connected = game.GetTradeNetwork().ConnectedToCity(city, source.location);
			if (!connected && source.location.continent != city.location.continent) continue;
			int radius = localRadius + (connected ? 2 : 0);
			if (distance <= radius)
				best = Math.Max(best, 100 * (radius + 2 - distance) / (radius + 2));
		}
		return best == 0 ? 0 : Risk(game, city) * best / 100;
	}

	private void Expose(GameData game, City city, int? exposure = null) {
		int risk = exposure ?? Risk(game, city);
		if (GameData.rng.Next(100) >= risk) {
			Resisted.Add(city.id);
			return;
		}
		Affected.Add(city.id);
		string disease = string.IsNullOrWhiteSpace(Name) ? Translation.Tr("Plague") : Name;
		if (city.residents.Count > 1) {
			city.RemoveRandomCitizen();
			if (city.owner.isHuman)
				new MsgShowTemporaryPopup(city.owner.id, Translation.TrFormat("{0} lost a citizen to {1}.",
					city.name, disease), city.location).send();
		}

		// The last citizen is protected, but the garrison can still suffer.
		game.scenarioTrace?.Invoke(city.owner, $"plague/{city.name}/risk={risk}");
		var troops = city.location.unitsOnTile.Where(Susceptible).ToList();
		if (troops.Count == 0 || GameData.rng.Next(100) >= risk / 2) return;
		var lost = troops[GameData.rng.Next(troops.Count)];
		game.scenarioTrace?.Invoke(lost.owner, $"plague-casualty/{city.name}/{lost.unitType.name}");
		game.RemoveUnit(lost);
		if (lost.owner.isHuman)
			new MsgShowTemporaryPopup(lost.owner.id, Translation.TrFormat("{0} lost {1} to {2}.",
				city.name, Translation.Tr(lost.unitType.name), disease), city.location).send();
	}
}
