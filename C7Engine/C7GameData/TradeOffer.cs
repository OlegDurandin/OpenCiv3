using System.Collections.Generic;
using System.Linq;

namespace C7GameData {
	// A class representing one side of a diplomatic agreement between two civs.
	public class TradeOffer {
		// True if two players involved in the agreement were at war prior to
		// the agreement.
		public bool partOfPeaceTreaty = false;

		public int? gold = null;
		public List<Tech> techs = new();

		// Gold paid every turn for the length of a deal.
		public int? goldPerTurn = null;

		// Luxuries and strategic resources supplied for the length of a deal.
		public List<Resource> resources = new();

		// The giver's whole map, or only its territory.
		public bool worldMap = false;
		public bool territoryMap = false;

		// Civilizations the giver introduces the receiver to.
		public List<Player> contacts = new();

		// Cities the giver hands over, never its capital (see Trade.CitiesFor).
		public List<City> cities = new();

		// Workers in the giver's capital (see Trade.WorkersFor).
		public List<MapUnit> workers = new();

		// Agreements, which bind both sides: the deal screen puts them in
		// both offers (see Treaties).
		public bool rightOfPassage = false;
		public bool mutualProtection = false;
		public Player allianceAgainst = null;
		public Player embargoAgainst = null;

		// Both sides of the bargain need the same transfer direction, even
		// when the seller is the one evaluating a counteroffer.
		public int GoldEquivalentFor(GameData gameData, Player receiver, Player giver) {
			long result = GoldAndTechValueFor(gameData, receiver, Trade.InstallmentValue(gameData));
			foreach (Resource r in resources)
				result += Trade.ResourceValue(gameData, r, receiver);
			if (worldMap || territoryMap)
				result += Trade.MapValue(gameData, giver, receiver, territoryMap && !worldMap);
			result += (long)contacts.Count * Trade.ContactValue(receiver);
			foreach (City c in cities) {
				result += Trade.CityValue(c, receiver);
			}
			foreach (MapUnit w in workers) {
				result += Trade.WorkerValue(w);
			}
			return (int)System.Math.Clamp(result, 0, int.MaxValue);
		}

		internal int GoldAndTechValueFor(GameData gameData, Player p, int installmentValue) {
			long result = 0;
			if (gold.HasValue) {
				result += gold.Value;
			}
			foreach (Tech t in techs) {
				result += Trade.TechnologyValue(gameData, t, p);
			}
			if (goldPerTurn.HasValue) {
				result += (long)goldPerTurn.Value * installmentValue;
			}
			return (int)System.Math.Clamp(result, 0, int.MaxValue);
		}

		// These items change hands immediately and cannot be recalled.
		internal bool HasUpfrontGoods() => (gold ?? 0) != 0 || techs.Count != 0 || worldMap || territoryMap
			|| contacts.Count != 0 || cities.Count != 0 || workers.Count != 0;

		// Whether nothing is offered, not counting a peace treaty.
		public bool IsEmpty() => !HasUpfrontGoods() && (goldPerTurn ?? 0) == 0 && resources.Count == 0;

		// In mixed deals the payment might cover permanent items as well.
		internal bool OnlyResourcesAndGold() => !partOfPeaceTreaty && !HasAgreements()
			&& techs.Count == 0 && !worldMap && !territoryMap && contacts.Count == 0
			&& cities.Count == 0 && workers.Count == 0;

		public bool HasAgreements() {
			return rightOfPassage || mutualProtection || allianceAgainst != null || embargoAgainst != null;
		}

		public void Clear() {
			partOfPeaceTreaty = false;
			rightOfPassage = false;
			mutualProtection = false;
			allianceAgainst = null;
			embargoAgainst = null;
			gold = null;
			techs.Clear();
			goldPerTurn = null;
			resources.Clear();
			worldMap = false;
			territoryMap = false;
			contacts.Clear();
			cities.Clear();
			workers.Clear();
		}

		// Makes this offer the same as the other, keeping this object (the
		// deal screen shares it between its parts).
		public void ReplaceWith(TradeOffer other) {
			Clear();
			partOfPeaceTreaty = other.partOfPeaceTreaty;
			rightOfPassage = other.rightOfPassage;
			mutualProtection = other.mutualProtection;
			allianceAgainst = other.allianceAgainst;
			embargoAgainst = other.embargoAgainst;
			gold = other.gold;
			techs.AddRange(other.techs);
			goldPerTurn = other.goldPerTurn;
			resources.AddRange(other.resources);
			worldMap = other.worldMap;
			territoryMap = other.territoryMap;
			contacts.AddRange(other.contacts);
			cities.AddRange(other.cities);
			workers.AddRange(other.workers);
		}

		public override string ToString() {
			List<string> pieces = new();
			if (partOfPeaceTreaty) {
				pieces.Add("peace treaty");
			}
			if (gold != null) {
				pieces.Add($"{gold.Value} gold");
			}
			foreach (Tech t in techs) {
				pieces.Add(t.Name);
			}
			if (goldPerTurn != null) {
				pieces.Add($"{goldPerTurn.Value} gold per turn");
			}
			pieces.AddRange(resources.Select(r => r.Name));
			if (worldMap) {
				pieces.Add("world map");
			}
			if (territoryMap) {
				pieces.Add("territory map");
			}
			pieces.AddRange(contacts.Select(c => $"contact with {c}"));
			pieces.AddRange(cities.Select(c => $"city of {c.name}"));
			pieces.AddRange(workers.Select(w => $"worker {w.id}"));
			if (rightOfPassage) {
				pieces.Add("right of passage");
			}
			if (mutualProtection) {
				pieces.Add("mutual protection pact");
			}
			if (allianceAgainst != null) {
				pieces.Add($"alliance against {allianceAgainst}");
			}
			if (embargoAgainst != null) {
				pieces.Add($"embargo against {embargoAgainst}");
			}
			return string.Join(",", pieces);
		}
	}
}
