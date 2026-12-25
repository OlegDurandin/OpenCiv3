using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using C7GameData;
using C7GameData.Save;
using Serilog;

namespace C7Engine {
	public static class Autosave {
		private static readonly ILogger log = Log.ForContext(typeof(Autosave));

		private const string ResumeFile = "Resume.json";

		private static IEnumerable<string> Checkpoints(string folder) =>
			Directory.EnumerateFiles(folder, "*.json")
				.Where(path => Path.GetFileName(path) == ResumeFile || ParseTurn(path).HasValue)
				.OrderByDescending(File.GetLastWriteTimeUtc)
				.ThenByDescending(path => Path.GetFileName(path) == ResumeFile)
				.ThenByDescending(ParseTurn);

		private static string LatestInFolder(string folder) => Checkpoints(folder).FirstOrDefault();

		// Continue is the only automatic recovery path. Never substitute a
		// different campaign or a manual save, even if it is more recent.
		public static (string Path, SaveGame Save) ReadForContinue(string root, string checkpoint) {
			string folder = Path.GetDirectoryName(Path.GetFullPath(checkpoint));
			// Old saves directly under Auto can belong to unrelated games.
			bool legacy = folder == Path.TrimEndingDirectorySeparator(Path.GetFullPath(root));
			IEnumerable<string> candidates = legacy ? [checkpoint] :
				Checkpoints(folder).Where(p => p != checkpoint).Prepend(checkpoint);
			Exception failure = null;
			foreach (string path in candidates) {
				try {
					var save = IosSaveJson.Read(path);
					if (save?.Map?.tiles is not { Count: > 0 } tiles ||
							tiles.Count * 2L != (long)save.Map.tilesWide * save.Map.tilesTall ||
							save.Players?.Any(p => p?.human == true) != true)
						throw new InvalidDataException("Incomplete campaign checkpoint");
					return (path, save);
				} catch (Exception ex) when (ex is IOException or InvalidDataException or JsonException
						or FormatException or OverflowException or UnauthorizedAccessException) {
					log.Warning(ex, "Unable to resume from {Checkpoint}", path);
					failure ??= ex;
				}
			}
			throw new InvalidDataException("No readable checkpoint in this campaign.", failure);
		}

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

		// Only the latest turn of a campaign continues in place. Older turns,
		// manual saves and legacy files in Auto start a separate timeline.
		public static string CampaignFolder(string root, string loadedPath, Player player) {
			if (loadedPath != null && Path.GetExtension(loadedPath) == ".json" && File.Exists(loadedPath)) {
				string path = Path.GetFullPath(loadedPath);
				string folder = Path.GetDirectoryName(path);
				if (Path.GetDirectoryName(folder) == Path.TrimEndingDirectorySeparator(Path.GetFullPath(root))) {
					try {
						bool resume = Path.GetFileName(path) == ResumeFile;
						string checkpoint = Path.Combine(folder, ResumeFile);
						// Existing iPad campaigns predate the C7- prefix.
						if (resume && LatestInFolder(folder) == path) return folder;
						if ((Path.GetFileName(folder).StartsWith("C7-", StringComparison.Ordinal) || File.Exists(checkpoint))
								&& ParseTurn(path) is int turn && !Directory.EnumerateFiles(folder, "*.json").Any(p => ParseTurn(p) > turn)
								&& (!File.Exists(checkpoint) || File.GetLastWriteTimeUtc(checkpoint) < File.GetLastWriteTimeUtc(path)))
							return folder;
					} catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) {
						log.Warning(ex, "Unable to inspect {Folder}, starting a new autosave folder", folder);
					}
				}
			}
			string stamp = DateTime.Now.ToString("yyyy-MM-dd HH-mm-ss");
			string id = Guid.NewGuid().ToString("N")[..8];
			return Path.Combine(root, $"C7-{stamp} {SaveNameGenerator.CampaignName(player)} {id}");
		}

		/// <summary>
		/// Saves the current turn, keeping the Turn 000 save and the most recent
		/// <paramref name="turnsToKeep"/> other autosaves.
		/// </summary>
		public static void Perform(GameData gameData, Player player, int turnsToKeep, string folder) {
			if (gameData == null) {
				return;
			}

			try {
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

		internal static void Prune(string folder, int turnsToKeep) {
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
