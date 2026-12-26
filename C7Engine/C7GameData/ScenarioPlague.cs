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

	public ScenarioPlague Copy() {
		var copy = (ScenarioPlague)MemberwiseClone();
		copy.Affected = new(Affected);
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

		// Approximation: seed one city, then spread locally, one step per
		// turn. A city can lose at most one resident per outbreak.
		var sources = game.cities.Where(c => Affected.Contains(c.id)).ToList();
		var candidates = game.cities.Where(c => c.residents.Count > 1 && !Affected.Contains(c.id)).ToList();
		if (candidates.Count == 0) return;
		if (sources.Count == 0) {
			Infect(candidates[GameData.rng.Next(candidates.Count)]);
			return;
		}
		foreach (var city in candidates) {
			if (sources.Any(c => c.location.DistanceTo(city.location) <= 6))
				Infect(city);
		}
	}

	private void Infect(City city) {
		if (GameData.rng.Next(100) >= Strength) return;
		Affected.Add(city.id);
		city.RemoveRandomCitizen();
		if (city.owner.isHuman)
			new MsgShowTemporaryPopup(city.owner.id, Translation.TrFormat("{0} lost a citizen to {1}.",
				city.name, string.IsNullOrWhiteSpace(Name) ? Translation.Tr("Plague") : Name), city.location).send();
	}
}
