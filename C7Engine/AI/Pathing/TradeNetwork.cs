using System.Collections.Generic;
using System.Linq;
using System;
using C7GameData;

namespace C7Engine.Pathing {
	public class TradeNetworkSegment {
		public Dictionary<Resource, int> resourceCounts = new();
		public HashSet<Tile> tiles = new();

		public void AddTile(Tile t, Player p) {
			tiles.Add(t);
			if (t.Resource != Resource.NONE && t.OwningPlayer() == p) {
				if (resourceCounts.TryGetValue(t.Resource, out int currentCount)) {
					resourceCounts[t.Resource] = currentCount + 1;
				} else {
					resourceCounts[t.Resource] = 1;
				}
			}
		}
	}

	// A class for calculating the trade networks.
	//
	// The main idea is that calculating the entire empire's trade network once
	// is faster than doing it repeatedly for each city. By doing it once we can
	// do a simple flood fill of the road network, rather than needing to do
	// actual pathfinding between different tiles.
	//
	// TODO: Handle harbors and airports
	// TODO: Account for passing through the borders of civs we're at war with
	// TODO: Invalidate the trade network when war status changes.
	//
	// Resources traded with other civs (see Trade) reach only the cities
	// connected to the capital, and leave from there.
	public class TradeNetwork {
		private Dictionary<Player, Dictionary<City, TradeNetworkSegment>> segments = new();
		private Dictionary<Player, Dictionary<Resource, int>> imports = new();
		private Dictionary<Player, Dictionary<Resource, int>> exports = new();

		public TradeNetwork(GameData gameData) {
			foreach (Player p in gameData.players) {
				ComputeTradeNetwork(p);
				CountTradedResources(p, gameData);
			}
		}

		private void CountTradedResources(Player player, GameData gameData) {
			imports[player] = new();
			exports[player] = new();
			foreach (PlayerRelationship relationship in player.playerRelationships.Values) {
				foreach (MultiTurnDeal deal in relationship.multiTurnDeals) {
					if (deal.dealSubType != DealSubType.ResourcePerTurn && deal.dealSubType != DealSubType.LuxuryPerTurn) {
						continue;
					}
					Resource resource = gameData.Resources.Find(r => r.Key == deal.resourcePerTurn);
					if (resource == null) {
						continue;
					}
					Dictionary<Resource, int> counts = deal.dealDetails == DealDetails.Inbound ? imports[player] : exports[player];
					counts[resource] = counts.GetValueOrDefault(resource) + 1;
				}
			}
		}

		private static City CapitalOf(Player p) {
			return p.cities.Find(x => x.IsCapital()) ?? p.cities.FirstOrDefault();
		}

		private TradeNetworkSegment CapitalSegment(Player p) {
			City capital = CapitalOf(p);
			if (capital == null || !segments.TryGetValue(p, out var playerSegments)) {
				return null;
			}
			return playerSegments.GetValueOrDefault(capital);
		}

		// The resources of a segment, with the ones traded away taken out and
		// the ones bought put in if it is the capital's.
		private Dictionary<Resource, int> CountsFor(Player player, TradeNetworkSegment segment) {
			Dictionary<Resource, int> result = new(segment.resourceCounts);
			if (segment != CapitalSegment(player)) {
				return result;
			}
			foreach ((Resource r, int count) in exports.GetValueOrDefault(player) ?? new()) {
				result[r] = result.GetValueOrDefault(r) - count;
			}
			foreach ((Resource r, int count) in imports.GetValueOrDefault(player) ?? new()) {
				result[r] = result.GetValueOrDefault(r) + count;
			}
			foreach (Resource r in result.Where(kv => kv.Value <= 0).Select(kv => kv.Key).ToList()) {
				result.Remove(r);
			}
			return result;
		}

		// How many sources of the resource the player could still sell: its
		// own sources connected to the capital, less those already sold, less
		// the one it keeps.
		public int SurplusOf(Player player, Resource resource) {
			TradeNetworkSegment segment = CapitalSegment(player);
			if (segment == null) {
				return 0;
			}
			int own = segment.resourceCounts.GetValueOrDefault(resource);
			int sold = exports.GetValueOrDefault(player)?.GetValueOrDefault(resource) ?? 0;
			return Math.Max(0, own - sold - 1);
		}

		// Whether the player's capital has the resource, its own or bought.
		public bool CapitalHasAccess(Player player, Resource resource) {
			TradeNetworkSegment segment = CapitalSegment(player);
			return segment != null && CountsFor(player, segment).ContainsKey(resource);
		}

		// Whether a trade route joins the two capitals.
		public bool CapitalsConnected(Player a, Player b) {
			TradeNetworkSegment segment = CapitalSegment(a);
			City theirCapital = CapitalOf(b);
			return segment != null && theirCapital != null && segment.tiles.Contains(theirCapital.location);
		}

		private void ComputeTradeNetwork(Player player) {
			HashSet<Tile> seen = new();

			segments[player] = new();
			foreach (City c in player.cities) {
				if (segments[player].ContainsKey(c)) {
					continue;
				}

				// If we don't know about this city yet, start a new network
				// segment and do a flood fill for all roads coming from the
				// city.
				TradeNetworkSegment segment = new();
				segments[player][c] = segment;

				Queue<Tile> toCheck = new();
				toCheck.Enqueue(c.location);
				seen.Add(c.location);

				while (toCheck.Count > 0) {
					Tile x = toCheck.Dequeue();
					segment.AddTile(x, player);

					if (x.cityAtTile != null) {
						segments[player][x.cityAtTile] = segment;
					}

					foreach (Tile n in x.neighbors.Values) {
						if (n.IsRoaded() && seen.Add(n)) {
							toCheck.Enqueue(n);
						}
					}
				}
			}
		}

		// Returns the resources and their counts that are available to the given
		// city.
		public Dictionary<Resource, int> GetResourcesAvailableToCity(Player player, City city) {
			TradeNetworkSegment segment = segments[player][city];
			Dictionary<Resource, int> result = new();
			foreach ((Resource r, int count) in CountsFor(player, segment)) {
				if (player.KnowsAboutResource(r)) {
					result[r] = count;
				}
			}
			return result;
		}

		public bool HasTradeAccess(Tile t, Player p, Resource r) {
			if (!p.KnowsAboutResource(r)) {
				return false;
			}

			foreach (TradeNetworkSegment segment in segments[p].Values.Distinct()) {
				if (segment.tiles.Contains(t) && CountsFor(p, segment).TryGetValue(r, out int count) && count > 0) {
					return true;
				}
			}
			return false;
		}

		public bool ConnectedToCapital(Player p, City c) {
			// The capital is the city with the palace, which is not necessarily
			// the first city in the list (e.g. after the palace was moved).
			City capital = p.cities.Find(x => x.IsCapital()) ?? p.cities.FirstOrDefault();
			if (capital == null
				|| !segments.TryGetValue(p, out Dictionary<City, TradeNetworkSegment> playerSegments)
				|| !playerSegments.TryGetValue(c, out TradeNetworkSegment citySegment)
				|| !playerSegments.TryGetValue(capital, out TradeNetworkSegment capitalSegment)) {
				return false;
			}
			return citySegment == capitalSegment;
		}
	}
}
