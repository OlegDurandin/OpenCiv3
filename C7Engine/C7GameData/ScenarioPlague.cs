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
	// The first incident counts as one. Subsequent garrison losses raise
	// the city's counter until the end of this outbreak.
	public Dictionary<string, int> LossCounters = new();

	public ScenarioPlague Copy() {
		var copy = (ScenarioPlague)MemberwiseClone();
		copy.Affected = new(Affected);
		copy.LossCounters = new(LossCounters);
		return copy;
	}

	private long Schedule(long baseline) {
		long window = Math.Max(0L, GracePeriod) * Math.Clamp(Variance, 0, 100) / 100;
		return window == 0 ? baseline : baseline + window * GameData.rng.Next(100) / 100 - window / 2;
	}

	internal void DoTurn(GameData game) {
		if (LastTurn >= game.turn || Duration <= 0 || MaxOccurrences <= 0) return;
		LastTurn = game.turn;
		var time = game.timeOptions;
		int raw = time.GetRawNumber(game.turn);
		long year = time.baseUnit == TimeUnit.Years ? raw
			: (long)time.startYear + (raw - time.GetRawNumber(0)) / time.UnitsPerYear;
		if (year == 0) year = 1;
		if (ActiveUntil <= year) {
			Affected.Clear();
			LossCounters.Clear();
			ActiveUntil = null;
			// Saves from earlier versions may already contain the next date.
			if (Occurrences < MaxOccurrences)
				NextStart ??= Schedule(year + Math.Max(0, GracePeriod));
			return;
		}
		if (ActiveUntil == null) {
			if (Occurrences >= MaxOccurrences) return;
			if (NextStart == null) {
				long start = Schedule(EarliestStart);
				NextStart = start > year ? start : EarliestStart;
			}
			if (year < NextStart) return;
			Occurrences++;
			ActiveUntil = year + Duration;
			NextStart = null;
		}

		foreach (var city in game.cities) {
			int roll = GameData.rng.Next(1024);
			if (!Affected.Contains(city.id)) {
				int risk = Risk(game, city);
				if (roll >= risk) continue;
				Affected.Add(city.id);
				game.scenarioTrace?.Invoke(city.owner, $"plague/{city.name}/risk={risk}/1024");
				LoseCitizen(city);
			}
			ApplyLosses(game, city);
		}
	}

	// Conquests 0x4b3cc0. Keep integer rounding separate for both terms.
	// The original queries BIQ technology index 8, even in custom rules.
	internal int Risk(GameData game, City city) {
		int size = Math.Min(12, city.residents.Count);
		bool connected = city.IsCapital() || game.GetTradeNetwork().ConnectedToCapital(city.owner, city);
		int weight = size * (connected ? 10 : 5) + 5 * city.TileCommerce(city.owner.government);
		if (city.residents.Count <= game.rules.MaximumLevel1CitySize && city.HasWalls()) weight += 4 * size;
		int risk = Strength * weight / 100 + weight / 2;
		return game.techs.Count > 8 && city.owner.knownTechs.Contains(game.techs[8].id) ? risk / 8 : risk;
	}

	internal static bool Susceptible(MapUnit unit) => unit.IsLandUnit() && !unit.unitType.isKing
		&& !unit.unitType.isFlag && !unit.IsLoaded() && !unit.IsArmy() && !unit.IsInArmy() && (unit.unitType.capacity == 0 || unit.IsEmpty());

	private string DiseaseName => string.IsNullOrWhiteSpace(Name) ? Translation.Tr("Plague") : Name;

	private void LoseCitizen(City city) {
		if (city.residents.Count <= 1) return;
		city.RemoveRandomCitizen();
		if (city.owner.isHuman)
			new MsgShowTemporaryPopup(city.owner.id, Translation.TrFormat("{0} lost a citizen to {1}.",
				city.name, DiseaseName), city.location).send();
	}

	private void ApplyLosses(GameData game, City city) {
		string key = city.id.ToString();
		// An old save knows which cities were hit but has no loss counters.
		int count = LossCounters.GetValueOrDefault(key, 1);
		int Threshold() => Strength + Math.Min(count, 20) * 5;
		foreach (var unit in city.location.unitsOnTile.ToList()) {
			if (GameData.rng.Next(2048) >= Threshold() || !Susceptible(unit)) continue;
			game.scenarioTrace?.Invoke(unit.owner, $"plague-casualty/{city.name}/{unit.unitType.name}");
			game.RemoveUnit(unit);
			count++;
			if (unit.owner.isHuman)
				new MsgShowTemporaryPopup(unit.owner.id, Translation.TrFormat("{0} lost {1} to {2}.",
					city.name, Translation.Tr(unit.unitType.name), DiseaseName), city.location).send();
		}
		LossCounters[key] = count;
		if (GameData.rng.Next(1768) < Threshold()) LoseCitizen(city);
	}
}
