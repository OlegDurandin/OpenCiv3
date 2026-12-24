using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using C7GameData;
using Serilog;

namespace C7Engine {
	public static class Autosave {
		private static readonly ILogger log = Log.ForContext(typeof(Autosave));
		private const string ResumeFile = "Resume.json";

		// Keep legacy files at the root. A manual save or an older turn starts
		// a separate timeline so playing it cannot prune the original campaign.
		public static string CampaignFolder(string root, string loadedPath, Player player) {
			if (loadedPath != null) {
				string folder = Path.GetDirectoryName(Path.GetFullPath(loadedPath));
				if (Path.GetDirectoryName(folder) == Path.GetFullPath(root)
						&& LatestInFolder(folder) == loadedPath)
					return folder;
			}
			string leader = SaveNameGenerator.GenerateSaveFileName(player, 0, "").Split("-Turn ")[0];
			return Path.Combine(root, $"{leader} {DateTime.Now:yyyy-MM-dd HH-mm-ss} {Guid.NewGuid().ToString("N")[..6]}");
		}

		private static string LatestInFolder(string folder) =>
			Directory.EnumerateFiles(folder, "*.json")
				.Where(path => Path.GetFileName(path) == ResumeFile || ParseTurn(path).HasValue)
				.OrderByDescending(File.GetLastWriteTimeUtc)
				.FirstOrDefault();

		public static string LatestCheckpoint(string root) {
			try {
				if (Directory.Exists(root))
					return Directory.EnumerateDirectories(root).Append(root)
						.Select(LatestInFolder).Where(path => path != null)
						.OrderByDescending(File.GetLastWriteTimeUtc).FirstOrDefault();
			} catch (Exception ex) {
				log.Warning(ex, "Unable to find the last autosave");
			}
			return null;
		}

		public static bool Suspend(GameData game, string folder) {
			try {
				SaveManager.Save(game, Path.Combine(folder, ResumeFile));
				log.Information("Saved suspended game on turn {Turn}", game.turn);
				return true;
			} catch (Exception ex) {
				log.Error(ex, "Failed to save suspended game");
				return false;
			}
		}

		/// <summary>
		/// Saves the current turn, keeping the Turn 000 save and the most recent
		/// <paramref name="turnsToKeep"/> other autosaves.
		/// </summary>
		public static void Perform(GameData gameData, Player player, int turnsToKeep, string folder = null) {
			if (gameData == null) {
				return;
			}

			try {
				folder ??= SavePaths.AutosaveFolder;
				if (gameData.turn == 0 || turnsToKeep > 0) {
					string path = Path.Combine(folder, SaveNameGenerator.GenerateSaveFileName(gameData, player));
					SaveManager.Save(gameData, path);
					if (gameData.turn == 0) {
						C7Settings.SetLastWorldSave(path);
					}
				}
				Prune(folder, turnsToKeep);
			} catch (Exception ex) {
				log.Error(ex, "Failed to autosave turn {Turn}", gameData.turn);
			}
		}

		public static void Clear() {
			try {
				if (!Directory.Exists(SavePaths.AutosaveFolder)) {
					return;
				}
				foreach (string path in Directory.GetFiles(SavePaths.AutosaveFolder, "*.json")) {
					File.Delete(path);
				}
			} catch (Exception ex) {
				log.Error(ex, "Failed to clear autosaves in {Path}", SavePaths.AutosaveFolder);
			}
		}

		/// <summary>
		/// Returns the autosave files that should be deleted. Turn 000 is always
		/// kept; other saves are ordered by their turn number.
		/// </summary>
		public static IEnumerable<string> SelectFilesToPrune(IEnumerable<string> paths, int turnsToKeep) {
			List<(string Path, int Turn)> autosaves = new();
			foreach (string path in paths) {
				int? turn = ParseTurn(path);
				if (turn.HasValue) {
					autosaves.Add((path, turn.Value));
				}
			}

			return autosaves
				.Where(file => file.Turn != 0)
				.OrderByDescending(file => file.Turn)
				.Skip(Math.Max(turnsToKeep, 0))
				.Select(file => file.Path)
				.ToList();
		}

		private static void Prune(string folder, int turnsToKeep) {
			if (!Directory.Exists(folder)) {
				return;
			}

			foreach (string path in SelectFilesToPrune(Directory.GetFiles(folder, "*.json"), turnsToKeep)) {
				File.Delete(path);
			}
		}

		private static int? ParseTurn(string path) {
			string name = Path.GetFileName(path);
			const string marker = "-Turn ";
			int start = name.IndexOf(marker, StringComparison.OrdinalIgnoreCase);
			if (start < 0) {
				return null;
			}

			start += marker.Length;
			int end = name.IndexOf('-', start);
			if (end < 0) {
				return null;
			}

			return int.TryParse(name[start..end], out int turn) ? turn : null;
		}
	}
}
