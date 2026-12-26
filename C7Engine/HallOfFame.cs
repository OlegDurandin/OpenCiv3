using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Serialization;
using C7GameData;

namespace C7Engine;

public class HallOfFameEntry {
	public string Leader { get; set; }
	public string Civilization { get; set; }
	public string Difficulty { get; set; }
	// The kind of victory that ended the game, null if the nation fell.
	public string Victory { get; set; }
	public bool Won { get; set; }
	// The game's calendar at the end.
	public string Year { get; set; }
	public int Score { get; set; }
	public DateTime PlayedOn { get; set; }
}

// The best finished games on this computer, by score.
//
// Ours: the list keeps the score shown in the game. Civ3 also gives a bonus
// for an early victory, whose formula we don't know.
public class HallOfFame(string path) {
	public const int Size = 15;

	public List<HallOfFameEntry> Read() {
		try {
			if (!File.Exists(path)) return [];
			return JsonSerializer.Deserialize(File.ReadAllBytes(path), HallOfFameJson.Default.ListHallOfFameEntry)
				?.Where(e => e != null).ToList() ?? [];
		} catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException) {
			return [];
		}
	}

	// Returns false if the entry didn't make the list or can't be kept.
	public bool Add(HallOfFameEntry entry) {
		List<HallOfFameEntry> best = Read().Append(entry).OrderByDescending(e => e.Score).Take(Size).ToList();
		if (!best.Contains(entry)) return false;
		try {
			// A crash while writing must not cost the old list.
			File.WriteAllBytes(path + ".tmp", JsonSerializer.SerializeToUtf8Bytes(best, HallOfFameJson.Default.ListHallOfFameEntry));
			File.Move(path + ".tmp", path, overwrite: true);
			return true;
		} catch (Exception e) when (e is IOException or UnauthorizedAccessException) {
			return false;
		}
	}

	public static HallOfFameEntry EntryFor(GameData gameData, Player player, IVictory victory) => new() {
		Leader = player.civilization.leader,
		Civilization = player.civilization.name,
		Difficulty = gameData.gameDifficulty?.Name,
		Victory = victory?.Header(),
		Won = victory != null && gameData.Winners().Contains(player),
		Year = gameData.timeOptions.GetDisplayTime(gameData.turn),
		Score = gameData.history != null && gameData.history.TryGetValue(player.id.ToString(), out var history)
			? history.LastOrDefault()?.Score ?? 0 : 0,
		PlayedOn = DateTime.Today,
	};
}

[JsonSerializable(typeof(List<HallOfFameEntry>))]
internal partial class HallOfFameJson : JsonSerializerContext { }
