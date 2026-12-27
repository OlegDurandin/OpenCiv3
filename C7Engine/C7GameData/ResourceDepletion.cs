using System;
using System.Collections.Generic;
using System.Linq;
using C7Engine;
using Serilog;
using static C7Engine.Translation;

namespace C7GameData;

// Deposits that run out and turn up elsewhere. What Civ3 does:
//
// - Each resource has a "Disappearance Probability": 800 means a 1 in 800
//   chance each turn to lose it, zero never. Use doesn't matter: a resource
//   nobody ever used may go too, and a lost one always reappears somewhere
//   else on the map (the editor's help, Resources page).
// - Players find that only deposits with a road, whose resource the owner can
//   see, run out (CivFanatics "Exhausted strategic resources", "Depletion of
//   resources?").
// - The trade advisor tells of both (script.txt GOODDISAPPEARED, GOODAPPEARED).
//
// Ours: each deposit is rolled for separately; the new one is on terrain that
// allows the resource, without a resource, city or camp, and at least three
// squares from another of the same kind where there is such a place. If there
// is no place at all, the old deposit stays, so the world never runs short.
public static class ResourceDepletion {
	private static readonly ILogger log = Log.ForContext(typeof(ResourceDepletion));
	private const int SPACING = 2;

	public static bool CanRunOut(GameData gameData, Tile tile) {
		return tile.Resource is { DisappearanceRatio: > 0 } resource
			&& (tile.HasCity() || tile.IsRoaded())
			&& Holder(gameData, tile)?.KnowsAboutResource(resource) == true;
	}

	private static Player Holder(GameData gameData, Tile tile) {
		return tile.OwningPlayer() ?? (tile.HasColony ? gameData.players.Find(p => p.id == tile.colonyOwner) : null);
	}

	public static void DoTurn(GameData gameData, Random random) {
		// List them first: a deposit that has just moved isn't rolled for again.
		foreach (Tile tile in gameData.map.tiles.Where(t => CanRunOut(gameData, t)).ToList()) {
			if (random.Next(tile.Resource.DisappearanceRatio) == 0) {
				Move(gameData, tile, random);
			}
		}
	}

	// Moves the deposit, and returns where to, or null if there is no place.
	public static Tile Move(GameData gameData, Tile from, Random random) {
		Resource resource = from.Resource;
		List<Tile> places = gameData.map.tiles.Where(t => t != from && CanAppearAt(t, resource)).ToList();
		List<Tile> spaced = places.Where(t => !t.GetTilesWithinRankDistance(SPACING)
			.Any(n => n != from && n.Resource == resource)).ToList();
		if (spaced.Count > 0) {
			places = spaced;
		}
		if (places.Count == 0) {
			return null;
		}
		Tile to = places[random.Next(places.Count)];
		Player loser = Holder(gameData, from);

		from.Resource = Resource.NONE;
		from.ResourceKey = Resource.NONE.Key;
		to.Resource = resource;
		to.ResourceKey = resource.Key;
		if (from.HasColony) {
			Colonies.Remove(gameData, from);
		}

		Player finder = Holder(gameData, to);
		foreach (Player player in new[] { loser, finder }.Where(p => p != null).Distinct()) {
			player.UpdateResourcesInBorders(gameData.map.tiles.Where(t => t.owningCity?.owner == player));
		}
		gameData.InvalidateCachedTradeNetwork();
		log.Information("{Resource} ran out at {From} and appeared at {To}", resource.Key, from, to);

		if (loser?.isHuman == true) {
			new MsgShowTemporaryPopup(loser.id, TrFormat("Our source of {0} is exhausted!", Tr(resource.Name)), from).send();
		}
		if (finder?.isHuman == true && finder.KnowsAboutResource(resource)) {
			new MsgShowTemporaryPopup(finder.id, TrFormat("A new source of {0} has been found!", Tr(resource.Name)), to).send();
		}
		new MsgTerrainChanged([from, to]).send();
		return to;
	}

	private static bool CanAppearAt(Tile tile, Resource resource) {
		return Tile.IsTileValid(tile)
			&& (tile.Resource == null || tile.Resource == Resource.NONE)
			&& !tile.HasCity() && !tile.HasBarbarianCamp()
			&& tile.overlayTerrainType?.allowedResources?.Contains(resource.Key) == true;
	}
}
