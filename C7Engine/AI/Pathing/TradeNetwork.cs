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
			// Our own squares, and our colonies outside the borders.
			if (t.Resource != Resource.NONE && (t.OwningPlayer() == p || t.IsColonyOf(p))) {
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
	// Per the Civilopedia (trade routes), two cities are connected by a road
	// or railroad, by harbors in both that ships can sail between, or by
	// airports in both. Harbors trade along the coast; sea and ocean routes
	// need the techs that allow them (per the BIQ: Astronomy for the sea,
	// Navigation or Magnetism for the ocean). A route through the territory
	// of a civ at war with us is cut, and so is one through waters its units
	// sit in (a blockade). The network is computed again each turn, see
	// TurnHandling.
	//
	// Resources traded with other civs (see Trade) reach only the cities
	// connected to the capital, and leave from there.
	public class TradeNetwork {
		private Dictionary<Player, Dictionary<City, TradeNetworkSegment>> segments = new();
		private Dictionary<Player, Dictionary<Resource, int>> imports = new();
		private Dictionary<Player, Dictionary<Resource, int>> exports = new();

		public TradeNetwork(GameData gameData) {
			foreach (Player p in gameData.players) {
				ComputeTradeNetwork(p, gameData);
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

		// Would losing this import leave the capital with no source?
		public bool DependsOnImport(Player buyer, Resource resource) {
			var segment = CapitalSegment(buyer);
			return segment != null && imports[buyer].GetValueOrDefault(resource) == 1
				&& CountsFor(buyer, segment).GetValueOrDefault(resource) == 1;
		}

		// Whether a trade route joins the two capitals.
		public bool CapitalsConnected(Player a, Player b) {
			TradeNetworkSegment segment = CapitalSegment(a);
			City theirCapital = CapitalOf(b);
			return segment != null && theirCapital != null && segment.tiles.Contains(theirCapital.location);
		}

		private void ComputeTradeNetwork(Player player, GameData gameData) {
			HashSet<Tile> seen = new();
			bool overSea = gameData.techs.Any(t => t.EnablesTradeOverSea && player.knownTechs.Contains(t.id));
			bool overOcean = gameData.techs.Any(t => t.EnablesTradeOverOcean && player.knownTechs.Contains(t.id));
			List<City> airports = gameData.cities.Where(x => HasBuildingThat(x, b => b.allowsAirTrade)).ToList();

			// The enemy's land and waters cut trade off, and so do its ships.
			bool Hostile(Player other) => other != null && other != player && PlayerRelationship.AtWar(player, other);
			bool Open(Tile t) => !Hostile(t.OwningPlayer());
			bool Sailable(Tile t) {
				if (!t.IsWater() || !Open(t) || t.unitsOnTile.Any(u => Hostile(u.owner))) {
					return false;
				}
				return t.IsCoast() || (t.IsSea() && overSea) || (t.IsOcean() && overOcean);
			}
			bool IsPort(Tile t) => t.cityAtTile != null && Open(t) && HasBuildingThat(t.cityAtTile, b => b.allowsWaterTrade);

			segments[player] = new();
			foreach (City c in player.cities) {
				if (segments[player].ContainsKey(c)) {
					continue;
				}

				// If we don't know about this city yet, start a new network
				// segment and do a flood fill for all the routes coming from
				// the city.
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

					if (x.IsWater()) {
						// A ship's route goes on by water, or ends in a port.
						foreach (Tile n in x.neighbors.Values) {
							if ((Sailable(n) || IsPort(n)) && seen.Add(n)) {
								toCheck.Enqueue(n);
							}
						}
						continue;
					}

					foreach (Tile n in x.neighbors.Values) {
						if (n.IsRoaded() && !n.IsWater() && Open(n) && seen.Add(n)) {
							toCheck.Enqueue(n);
						}
					}
					if (x.cityAtTile == null) {
						continue;
					}
					if (HasBuildingThat(x.cityAtTile, b => b.allowsWaterTrade)) {
						foreach (Tile n in x.neighbors.Values) {
							if (Sailable(n) && seen.Add(n)) {
								toCheck.Enqueue(n);
							}
						}
					}
					if (airports.Contains(x.cityAtTile)) {
						foreach (City other in airports) {
							if (Open(other.location) && seen.Add(other.location)) {
								toCheck.Enqueue(other.location);
							}
						}
					}
				}
			}
		}

		private static bool HasBuildingThat(City city, Func<Building, bool> predicate) {
			return city.ActiveBuildings().Any(predicate);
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

		internal bool ConnectedToCity(City city, Tile tile) =>
			segments.TryGetValue(city.owner, out var networks) && networks.TryGetValue(city, out var network)
			&& network.tiles.Contains(tile);
	}
}
