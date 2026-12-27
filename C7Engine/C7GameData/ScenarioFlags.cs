using System.Linq;
using C7Engine;
using C7GameData.Save;

namespace C7GameData;

// Keep the starting tile and nationality even when the escort changes hands.
// A carried flag travels with its escort, including during sea transport.
public record FlagOrigin(string Prototype, ID Owner, TileLocation Home);

public static class ScenarioFlags {
	internal static bool Enabled(GameData game) =>
		game.victoryConditions is { CaptureTheFlag: true } or { ReverseCaptureTheFlag: true };

	internal static System.Collections.Generic.IEnumerable<Tile> KnownGoals(GameData game, Player player) =>
		game.victoryConditions.ReverseCaptureTheFlag
			? VictoryPoints.Locations(game).Where(t => player.tileKnowledge.knownTiles.Contains(t))
			: player.cities.Where(c => c.IsCapital()).Select(c => c.location);

	internal static void Surrender(MapUnit flag, Player captor) {
		flag.flagOrigin ??= new(flag.unitType.name, flag.owner.id, new(flag.location));
		EngineStorage.gameData.scenarioTrace?.Invoke(captor, $"captured-flag/{flag.unitType.name}/{flag.owner.civilization.name}");
		flag.ChangeOwner(captor);
	}

	internal static bool CanPickUp(GameData game, MapUnit flag, Player player) =>
		flag.unitType.isFlag && flag.owner == player && !flag.IsLoaded()
		&& (game.rules.CaptureAnyFlag || (flag.flagOrigin?.Owner ?? flag.owner.id) != player.id);

	internal static void Visit(GameData game, MapUnit escort) {
		if (!Enabled(game) || escort.owner.isBarbarians || escort.IsLoaded() || !escort.CanDefendOnLand()
				|| escort.unitType.isFlag || escort.hitPointsRemaining <= 0) return;
		var tile = escort.location;
		var player = escort.owner;
		if (escort.flagOrigin == null) {
			var flag = tile.unitsOnTile.FirstOrDefault(u => CanPickUp(game, u, player));
			if (flag == null) return;
			escort.flagOrigin = flag.flagOrigin ?? new(flag.unitType.name, flag.owner.id, new(tile));
			flag.flagOrigin = null;
			game.RemoveUnit(flag, pickedUp: true);
			game.scenarioTrace?.Invoke(player, $"pickup/{escort.flagOrigin.Prototype}");
			if (player.isHuman)
				new MsgShowTemporaryPopup(player.id, Translation.TrFormat("Escort acquired {0}.", Translation.Tr(escort.flagOrigin.Prototype)), tile).send();
		}
		bool target = game.victoryConditions.ReverseCaptureTheFlag ? VictoryPoints.IsLocation(tile)
			: tile.cityAtTile is City city && city.owner == player && city.IsCapital();
		if (!target) return;

		var origin = escort.flagOrigin;
		// A replacement at its own goal must not become an infinite source of points.
		if (game.rules.RespawnFlags && tile == game.map.tileAt(origin.Home.X, origin.Home.Y)) return;
		escort.flagOrigin = null;
		game.scenarioTrace?.Invoke(player, $"delivered/{origin.Prototype}/{tile.XCoordinate},{tile.YCoordinate}");
		player.gold += game.rules.FlagGold;
		if (game.rules.RespawnFlags) Replace(game, origin);
		if (player.isHuman)
			new MsgShowTemporaryPopup(player.id, Translation.TrFormat("{0} delivered. Gold +{1}, victory points +{2}.",
				Translation.Tr(origin.Prototype), game.rules.FlagGold, game.rules.FlagPoints), tile).send();
		VictoryPoints.Award(game, player, game.rules.FlagPoints, $"delivering {origin.Prototype}");
	}

	private static void Replace(GameData game, FlagOrigin origin) {
		var owner = game.players.Find(p => p.id == origin.Owner && !p.defeated);
		var proto = game.unitPrototypes.Find(p => p.name == origin.Prototype);
		var tile = game.map.tileAt(origin.Home.X, origin.Home.Y);
		if (owner != null && proto != null && Tile.IsTileValid(tile))
			game.SpawnUnit(owner, proto, tile);
	}

	internal static void Drop(GameData game, MapUnit escort) {
		if (escort.flagOrigin is not FlagOrigin origin || escort.unitType.isFlag) return;
		escort.flagOrigin = null;
		if (!escort.location.IsLand() || escort.owner.defeated) {
			game.scenarioTrace?.Invoke(escort.owner, $"lost/{origin.Prototype}");
			if (game.rules.RespawnFlags) Replace(game, origin);
			return;
		}
		var proto = game.unitPrototypes.Find(p => p.name == origin.Prototype);
		if (proto != null) {
			game.SpawnUnit(escort.owner, proto, escort.location).flagOrigin = origin;
			game.scenarioTrace?.Invoke(escort.owner, $"dropped/{origin.Prototype}");
		} else {
			game.scenarioTrace?.Invoke(escort.owner, $"lost/{origin.Prototype}");
		}
	}

	internal static void DoTurn(GameData game) {
		if (!Enabled(game)) return;
		// A building may have produced treasure under a stationary garrison.
		foreach (var flag in game.mapUnits.Where(u => u.unitType.isFlag).ToList()) {
			var escort = flag.location.unitsOnTile.FirstOrDefault(u => u.owner == flag.owner
				&& u.flagOrigin == null && !u.IsLoaded() && u.CanDefendOnLand());
			if (escort != null) Visit(game, escort);
		}
	}
}
