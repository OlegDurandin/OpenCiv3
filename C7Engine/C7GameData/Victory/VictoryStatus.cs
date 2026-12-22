using System.Collections.Generic;

namespace C7GameData;

/// Shared status class for easy abstractions
public class VictoryStatus {
	public Player Player { get; set; }
	public int CurrentTurn { get; set; }
	public float TurnScore { get; set; }
	public int RivalsAlive { get; set; }
	public float DominationArea { get; set; }
	public float DominationPopulation { get; set; }
	public float Score { get; set; }
	public bool SecretaryGeneral { get; set; }
	// The spaceship parts on the launch pad, and how many make a ship.
	public int SpaceshipParts { get; set; }
	public int SpaceshipPartsNeeded { get; set; }
	// Culture: of the best city and of the whole civilization, what each
	// needs to win, and the culture of the strongest other civilization.
	public int CityCulture { get; set; }
	public int CityCultureNeeded { get; set; }
	public int CivCulture { get; set; }
	public int CivCultureNeeded { get; set; }
	public int StrongestRivalCulture { get; set; }
	// Great wonders: how many the game has, how many are built, how many
	// this civ owns, and whether none is left to build.
	public int GreatWonders { get; set; }
	public int GreatWondersBuilt { get; set; }
	public int GreatWondersOwned { get; set; }
	public bool AllGreatWondersDone { get; set; }
	// Victory points: of this civ's side, and how many win.
	public int VictoryPoints { get; set; }
	public int VictoryPointsNeeded { get; set; }
	// The United Nations: who has it, when an election may next be called,
	// how many votes win it, and the candidates with the votes each would
	// get today.
	public Player UNOwner { get; set; }
	public int NextElectionTurn { get; set; }
	public int VotesNeeded { get; set; }
	public List<(Player candidate, int votes)> UNCandidates { get; set; } = new();
}
