using C7GameData;

// Keep the exact assignment under the finger. A specialist or a different
// laborer must never be picked as a substitute on release.
internal sealed record TouchCitizen(City City, CityResident Resident, Tile From) {
	internal static TouchCitizen Pick(Player owner, City city, Tile tile) =>
		Tile.IsTileValid(tile) && city?.owner == owner && tile.personWorkingTile is { IsLaborer: true } resident
		&& resident.city == city && resident.tileWorked == tile && city.residents.Contains(resident)
			? new(city, resident, tile) : null;

	internal bool Allows(Player owner, Tile tile) => Tile.IsTileValid(tile) && tile != From
		&& tile.personWorkingTile == null && Pick(owner, City, From) == this && City.GetWorkableTiles().Contains(tile);

	internal bool Move(GameData data, Player owner, Tile tile) {
		if (!Allows(owner, tile)) return false;
		From.personWorkingTile = null;
		Resident.tileWorked = tile;
		tile.personWorkingTile = Resident;
		City.SetGovernor(data, GovernorFocus.Manual);
		return true;
	}
}
