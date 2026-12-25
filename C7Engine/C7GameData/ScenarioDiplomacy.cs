using System;
using System.Collections.Generic;
using System.Linq;
using C7GameData.Save;
using QueryCiv3;

namespace C7GameData;

internal static class ScenarioDiplomacy {
	// GAME stores alliance numbers alongside civilization IDs. SAV players
	// are instead ordered by LEAD slots, which can differ from either list.
	internal static void Restore(SaveGame save, BiqData rules, IEnumerable<int> playerRaces) {
		if (rules.Game is not { Length: > 0 } || rules.GameAlliance is not { Length: > 0 }
				|| rules.GameCiv is not { Length: > 0 }) return;
		var membership = new Dictionary<int, int>();
		foreach (var (race, team) in rules.GameCiv[0].Zip(rules.GameAlliance[0]))
			if (race > 0 && team is >= 1 and <= 4) membership[race] = team;
		if (membership.Count == 0) return;

		var game = rules.Game[0];
		var teams = new Dictionary<int, Alliance>();
		foreach (int number in membership.Values.Distinct().Order()) {
			string name = game.AllianceNames[number];
			if (string.IsNullOrWhiteSpace(name) || teams.Values.Any(a => a.name == name))
				name = $"{name} #{number}".Trim();
			var alliance = new Alliance(number, name);
			teams.Add(number, alliance);
			save.Alliances.Add(alliance);
		}

		var members = new List<(SavePlayer player, Alliance team)>();
		foreach (var (player, race) in save.Players.Zip(playerRaces)) {
			if (player.isBarbarian || !player.isIncludedInGame || !membership.TryGetValue(race, out int number)) continue;
			var team = teams[number];
			player.alliance = team.name;
			if (!player.defeated) members.Add((player, team));
		}

		bool Locked(Alliance a, Alliance b) => a != b &&
			(game.WarWithAlliance[a.index, b.index] != 0 || game.WarWithAlliance[b.index, a.index] != 0);
		foreach (var a in teams.Values) {
			foreach (var b in teams.Values) {
				if (a.index >= b.index || !Locked(a, b)) continue;
				if (!save.AllianceWars.TryAdd(a.name, b.name) && !save.AllianceWars.TryAdd(b.name, a.name))
					(a.additionalEnemies ??= []).Add(b.index);
			}
		}

		foreach (var (player, team) in members) {
			foreach (var (other, side) in members) {
				if (player == other || (team != side && !Locked(team, side))) continue;
				string key = other.id.ToString();
				if (!player.playerRelationships.TryGetValue(key, out var relation))
					player.playerRelationships[key] = relation = new PlayerRelationship();
				if (team != side) {
					relation.multiTurnDeals.Clear();
					continue;
				}
				// Preserve embassy, reputation and any existing trade clauses.
				if (!relation.multiTurnDeals.Any(d => d.dealSubType == DealSubType.Peace))
					relation.multiTurnDeals.Add(MultiTurnDeal.DEFAULT_PEACE);
				if (!relation.multiTurnDeals.Any(d => d.dealSubType == DealSubType.MutualProtectionPact))
					relation.multiTurnDeals.Add(MultiTurnDeal.DEFAULT_MUTUAL_PROTECTION_PACT);
			}
		}
	}
}
