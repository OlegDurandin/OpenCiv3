using System.Collections.Generic;
using System.Linq;
using C7Engine;

namespace C7GameData;

// Land units carried by air. The manual:
// - Airlift (p.95, p.208): "move a unit that has not yet moved this turn from
//   any of your cities served by an Airport to any of your other cities with
//   an Airport. This travel uses all of the unit's movement points for that
//   turn. Only one unit can be airlifted from or into each city per turn."
//   Which units may be airlifted is the BIQ's Airlift order.
// - Airdrop (p.95, p.208): "Paratroopers that have not moved this turn have
//   the special ability to make airdrops when in a city" with an Airport,
//   "into any visible land square within airdrop range"; the cursor is
//   crossed out over unsuitable squares, the summary says "any unoccupied
//   square", and "if the target square is occupied by enemy troops, your
//   dropped units will be killed"; "units that move by airdrop have no
//   movement left after they drop". The range is the BIQ's operational range
//   of the paratrooper.
// - Helicopters (p.103): "Carry a single ground unit to a specified
//   location, land, and drop the unit off, leaving it there ... only within
//   their operational range", never into "a square that contains an enemy
//   unit". The BIQ gives them room for three foot soldiers, and the
//   Civilopedia says a unit that starts its turn in the helicopter's city
//   boards it with the Load order; the helicopter drops all it carries.
//
// Ours: a square is "visible" if the player knows it; a square with a
// foreign unit the player sees there now, or a foreign city, can't be
// chosen; enemies unseen (in the fog, or invisible) kill the troops landing
// on them, while other foreign units unseen there make the drop fail, the
// troops' turn spent; the helicopter stays at its base, its mission done,
// and its troops are dropped in one go; a helicopter re-basing leaves its
// troops in the city it leaves.
public partial class MapUnit {
	public static bool HasAirport(City city) {
		return city != null && city != City.NONE
			&& city.GetBuildings().Any(cb => cb.building.allowsAirTrade && !cb.building.IsObsolete(city.owner));
	}

	private bool InOurAirportCity() {
		return location.HasCity() && location.cityAtTile.owner == owner && HasAirport(location.cityAtTile);
	}

	private bool HasNotMoved() {
		return movementPoints.canMove && movementPoints.remaining >= MaxMovementPoints() && !hasAttackedThisTurn;
	}

	private static int Turn => EngineStorage.gameData?.turn ?? 0;

	// Airlift

	public bool CanAirlift() {
		return unitType.actions.Contains(UnitAction.Airlift) && IsLandUnit() && !IsLoaded() && !IsInArmy()
			&& HasNotMoved() && InOurAirportCity() && location.cityAtTile.lastAirliftOutTurn != Turn;
	}

	public bool CanAirliftTo(Tile tile) {
		return Tile.IsTileValid(tile) && tile != location && tile.HasCity() && tile.cityAtTile.owner == owner
			&& HasAirport(tile.cityAtTile) && tile.cityAtTile.lastAirliftInTurn != Turn && CanAirlift();
	}

	public IEnumerable<Tile> AirliftDestinations() {
		return CanAirlift() ? owner.cities.Select(c => c.location).Where(CanAirliftTo) : [];
	}

	public void Airlift(Tile tile) {
		if (!CanAirliftTo(tile)) {
			return;
		}
		location.cityAtTile.lastAirliftOutTurn = Turn;
		tile.cityAtTile.lastAirliftInTurn = Turn;
		FlyTo(tile);
	}

	// Airdrop

	public bool CanAirdrop() {
		if (!unitType.actions.Contains(UnitAction.Airdrop) || unitType.operationalRange <= 0) {
			return false;
		}
		if (IsAirUnit()) {
			return CanFlyMission() && Paratroops().Count > 0;
		}
		return IsLandUnit() && !IsLoaded() && !IsInArmy() && HasNotMoved() && InOurAirportCity();
	}

	// The troops a helicopter carries.
	public List<MapUnit> Paratroops() {
		return location.unitsOnTile.Where(u => u.IsLoadedIn(this)).ToList();
	}

	public bool CanAirdropTo(Tile tile) {
		if (!Tile.IsTileValid(tile) || tile == location || !tile.IsLand()
			|| location.DistanceTo(tile) > unitType.operationalRange) {
			return false;
		}
		if (!owner.tileKnowledge.isTileKnown(tile)) {
			return false;
		}
		if (tile.HasCity() && tile.cityAtTile.owner != owner) {
			return false;
		}
		if (owner.tileKnowledge.isActiveTile(tile) && tile.unitsOnTile.Any(u => u.owner != owner && u.IsVisibleTo(owner))) {
			return false;
		}
		return CanAirdrop();
	}

	public void Airdrop(Tile tile) {
		if (!CanAirdropTo(tile)) {
			return;
		}
		Wake();
		List<MapUnit> jumpers = IsAirUnit() ? Paratroops() : [this];
		if (IsAirUnit()) {
			EndMission();
		}
		// Enemies hidden there kill the troops as they land; anyone else
		// there makes the drop fail.
		bool ambushed = tile.unitsOnTile.Any(u => u.owner != owner && !owner.IsAtPeaceWith(u.owner));
		bool blocked = tile.unitsOnTile.Any(u => u.owner != owner);
		foreach (MapUnit jumper in jumpers) {
			jumper.loadedOnUnitId = null;
			if (ambushed) {
				jumper.RemoveFromPlay();
			} else if (blocked) {
				jumper.movementPoints.onConsumeAll();
			} else {
				jumper.FlyTo(tile);
			}
		}
		if (blocked) {
			owner.tileKnowledge.AddTileToKnown(tile, recomputeActiveTiles: true);
		}
	}

	// Moves the unit through the air to the square, where it lands with no
	// moves left.
	private void FlyTo(Tile tile) {
		Wake();
		location.unitsOnTile.Remove(this);
		previousLocation = location;
		location = tile;
		tile.unitsOnTile.Add(this);
		OnEnterTile(tile);
		movementPoints.onConsumeAll();
	}

	// A helicopter leaving its base leaves its troops there.
	private void LeaveParatroops() {
		foreach (MapUnit trooper in Paratroops()) {
			trooper.loadedOnUnitId = null;
		}
	}
}
