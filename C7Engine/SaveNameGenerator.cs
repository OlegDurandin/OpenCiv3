using System;
using System.IO;
using C7GameData;

namespace C7Engine {
	public static class SaveNameGenerator {
		public static string GenerateSaveFileName(GameData gameData, Player player) {
			if (gameData == null) {
				return null;
			}

			string date = gameData.timeOptions?.GetDisplayTime(gameData.turn) ?? gameData.turn.ToString();
			return GenerateSaveFileName(player, gameData.turn, date);
		}

		internal static string CampaignName(Player player) {
			string leader = player?.civilization?.leader ?? "Leader";
			string noun = player?.civilization?.noun;
			if (string.IsNullOrEmpty(noun)) {
				noun = player?.civilization?.name ?? "People";
			}
			return Sanitize($"{leader} of the {noun}");
		}

		public static string GenerateSaveFileName(Player player, int turn, string displayDate) {
			return Sanitize($"{CampaignName(player)}-Turn {turn:000}-{displayDate}.json");
		}

		private static string Sanitize(string name) {
			return string.Join("_", name.Split(Path.GetInvalidFileNameChars(), StringSplitOptions.RemoveEmptyEntries));
		}
	}
}
