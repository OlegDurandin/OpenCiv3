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

		private readonly HashSet<Player> maritimeTraders = new();
		private Dictionary<Resource, int> deposits;

		// Reuse the count until the network is invalidated (including
		// depletion or discovery of a resource on the map).
		internal int Deposits(GameMap map, Resource resource) {
			if (deposits == null) {
				deposits = new();
				foreach (var tile in map.tiles) {
					if (tile.Resource is { Category: ResourceCategory.STRATEGIC or ResourceCategory.LUXURY } r)
						deposits[r] = deposits.GetValueOrDefault(r) + 1;
				}
			}
			return deposits.GetValueOrDefault(resource);
		}

		// Called after insertion or removal. Only the first hostile ship to
		// arrive or the last to leave can change a trader's access to a tile.
		internal bool BlockadeChanged(MapUnit ship, Tile tile) {
			if (!Tile.IsTileValid(tile) || !tile.IsWater() || !ship.IsWaterUnit()) return false;
			foreach (var trader in maritimeTraders) {
				if (trader == ship.owner || !trader.tileKnowledge.isTileKnown(tile)
						|| !PlayerRelationship.AtWar(trader, ship.owner)) continue;
				if (!tile.unitsOnTile.Any(u => u != ship && u.IsWaterUnit()
						&& u.owner != trader && PlayerRelationship.AtWar(trader, u.owner)))
					return true;
			}
			return false;
		}

		internal readonly List<(Player player, Player partner, MultiTurnDeal shipment)> Interrupted = new();

		// In turn-zero Conquests snapshots, the first loss calculation
		// agrees with water in unit sight. Actual supplies already use the
		// explored map. Discard this distinction on the first route refresh.
		private readonly HashSet<City> openingIsolation = new();
		internal bool UsesOpeningWaters { get; private set; }

		internal bool ConnectedForCorruption(Player player, City city) =>
			!openingIsolation.Contains(city) && ConnectedToCapital(player, city);

		public TradeNetwork(GameData gameData) {
			foreach (Player p in gameData.players) {
				segments[p] = ComputeTradeNetwork(p, gameData);
				if (gameData.turn == 0 && p.openingTradeWaters != null) {
					UsesOpeningWaters = true;
					if (maritimeTraders.Contains(p) && CapitalOf(p) is City capital) {
						var opening = ComputeTradeNetwork(p, gameData, p.openingTradeWaters);
						foreach (var city in p.cities)
							if (opening[city] != opening[capital]) openingIsolation.Add(city);
					}
				}
				imports[p] = new();
				exports[p] = new();
			}
			CountTradedResources(gameData);
		}

		// Read one copy of each bilateral exchange. Honor older commitments
		// first when a mine is lost, and never re-export an imported copy.
		private void CountTradedResources(GameData game) {
			var seen = new HashSet<ID>();
			var shipments = new List<(Player a, Player b, MultiTurnDeal deal)>();
			foreach (var a in game.players) {
				seen.Add(a.id);
				foreach (var (id, relation) in a.playerRelationships) {
					if (seen.Contains(id)) continue;
					foreach (var deal in relation.multiTurnDeals) {
						if (deal.dealSubType is DealSubType.ResourcePerTurn or DealSubType.LuxuryPerTurn
								&& game.GetPlayer(id) is Player b)
							shipments.Add((a, b, deal));
					}
				}
			}

			// Old saves have no contract ID. Group their deliveries by
			// partner and start turn, leaving unmarked gold debts alone.
			foreach (var contract in shipments.OrderBy(s => s.deal.turnStartDeal)
					.GroupBy(s => (s.a, s.b, s.deal.turnStartDeal, s.deal.supplyId))) {
				var (a, b, first) = contract.First();
				var deliveries = new List<(Player from, Player to, Resource resource)>();
				bool blocked = Treaties.Embargoed(a, b);
				foreach (var (_, _, deal) in contract) {
					var (from, to) = deal.dealDetails == DealDetails.Outbound ? (a, b) : (b, a);
					var resource = game.Resources.Find(r => r.Key == deal.resourcePerTurn);
					if (resource == null || !CapitalsConnected(from, to)
							|| CapitalSegment(from).resourceCounts.GetValueOrDefault(resource) <= exports[from].GetValueOrDefault(resource)) {
						blocked = true;
						break;
					}
					deliveries.Add((from, to, resource));
				}
				if (blocked) {
					Interrupted.Add((a, b, first));
					continue;
				}
				foreach (var (from, to, resource) in deliveries) {
					exports[from][resource] = exports[from].GetValueOrDefault(resource) + 1;
					imports[to][resource] = imports[to].GetValueOrDefault(resource) + 1;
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

		private Dictionary<City, TradeNetworkSegment> ComputeTradeNetwork(Player player, GameData gameData,
				HashSet<Tile> waters = null) {
			HashSet<Tile> seen = new();
			bool overSea = gameData.techs.Any(t => t.EnablesTradeOverSea && player.knownTechs.Contains(t.id));
			bool overOcean = gameData.techs.Any(t => t.EnablesTradeOverOcean && player.knownTechs.Contains(t.id));
			List<City> airports = gameData.cities.Where(x => HasBuildingThat(x, b => b.allowsAirTrade)).ToList();

			// The enemy's land and waters cut trade off, and so do its ships.
			bool Hostile(Player other) => other != null && other != player && PlayerRelationship.AtWar(player, other);
			bool Open(Tile t) => !Hostile(t.OwningPlayer());
			// Charted water remains usable under fog. Unexplored water cannot
			// connect a distant port before the sea lane has been discovered.
			bool Sailable(Tile t) {
				if (!t.IsWater() || (waters != null && !waters.Contains(t)) || !player.tileKnowledge.isTileKnown(t) || !Open(t) || t.unitsOnTile.Any(u => u.IsWaterUnit() && Hostile(u.owner))) {
					return false;
				}
				return t.IsCoast() || (t.IsSea() && overSea) || (t.IsOcean() && overOcean);
			}
			bool IsPort(Tile t) => t.cityAtTile != null && Open(t) && HasBuildingThat(t.cityAtTile, b => b.allowsWaterTrade);

			var routes = new Dictionary<City, TradeNetworkSegment>();
			foreach (City c in player.cities) {
				if (routes.ContainsKey(c)) {
					continue;
				}

				// If we don't know about this city yet, start a new network
				// segment and do a flood fill for all the routes coming from
				// the city.
				TradeNetworkSegment segment = new();
				routes[c] = segment;

				Queue<Tile> toCheck = new();
				toCheck.Enqueue(c.location);
				seen.Add(c.location);

				while (toCheck.Count > 0) {
					Tile x = toCheck.Dequeue();
					segment.AddTile(x, player);

					if (x.cityAtTile != null) {
						routes[x.cityAtTile] = segment;
					}

					if (x.IsWater()) {
						// A ship's route goes on by water, or ends in a port.
						foreach (Tile n in x.neighbors.Values) {
							if (((Sailable(n) && !GameMap.IsLandStrip(x, n)) || IsPort(n)) && seen.Add(n)) {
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
						maritimeTraders.Add(player);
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
			return routes;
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
