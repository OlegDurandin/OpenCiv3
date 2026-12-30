using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;

// Build the index from directory metadata only. A single save can contain
// an entire world, and Auto holds separate directories for every campaign.
internal static class TouchFiles {
	internal enum Group { Manual, Automatic, Imported, Campaign, Intro, Other }

	internal record Entry(string Path, string Relative, Group Group, DateTime Modified) {
		internal string Name => System.IO.Path.GetFileNameWithoutExtension(Path);

		// Only shorten names written by Autosave.CampaignFolder. Keep arbitrary
		// user folders and the original relative path available for search.
		internal string Folder {
			get {
				string folder = System.IO.Path.GetDirectoryName(Relative) ?? "";
				if (Group != Group.Automatic) return folder;
				var match = Regex.Match(folder, @"^Auto[/\\]C7-(\d{4})-(\d\d)-(\d\d) (\d\d)-(\d\d)-(\d\d) (.+) [0-9a-f]{8}$");
				if (match.Success)
					return match.Result("$3.$2.$1  $4:$5:$6   ·   $7").Replace(" of the ", " · ");
				return folder == "Auto" ? "" : folder;
			}
		}

		// Keep the scenario's number even when the list is filtered.
		internal int? Number {
			get {
				string name = Name;
				int space = name.IndexOf(' ');
				int start = Group == Group.Intro ? "Intro".Length : 0;
				return Group is Group.Campaign or Group.Intro && space > start
					&& int.TryParse(name[start..space], out int n) ? n : null;
			}
		}

		internal bool Matches(string query, string title) =>
			Relative.Contains(query, StringComparison.OrdinalIgnoreCase)
			|| title.Contains(query, StringComparison.OrdinalIgnoreCase);
	}

	internal static string TurnTitle(string name, string turnFormat) {
		var match = Regex.Match(name, @"^(.+) of the (.+)-Turn (\d+)-(.+)$");
		if (!match.Success || !int.TryParse(match.Groups[3].Value, out int turn)) return name;
		return $"{match.Groups[1].Value} · {match.Groups[2].Value} · {string.Format(turnFormat, turn)} · {match.Groups[4].Value}";
	}

	private static IEnumerable<FileInfo> Files(string root, bool recursive) {
		if (!Directory.Exists(root)) return [];
		return new DirectoryInfo(root).EnumerateFiles("*", new EnumerationOptions {
			RecurseSubdirectories = recursive,
			AttributesToSkip = FileAttributes.Hidden | FileAttributes.System | FileAttributes.ReparsePoint
		});
	}

	internal static List<Entry> Saves(string root, bool saving) {
		List<Entry> result = [];
		foreach (var file in Files(root, !saving)) {
			string ext = file.Extension.ToLowerInvariant();
			if (ext != ".json" && (saving || ext is not (".sav" or ".zip"))) continue;
			string relative = Path.GetRelativePath(root, file.FullName);
			Group group = ext == ".sav" ? Group.Imported :
				relative.StartsWith("Auto" + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase)
				? Group.Automatic : Group.Manual;
			result.Add(new(file.FullName, relative, group, file.LastWriteTime));
		}
		return result.OrderByDescending(e => e.Modified).ThenBy(e => e.Relative, StringComparer.OrdinalIgnoreCase).ToList();
	}

	internal static List<Entry> Scenarios(string root) {
		root = Path.TrimEndingDirectorySeparator(Path.GetFullPath(root));
		List<Entry> result = [];
		string campaigns = Path.Combine(root, "Conquests");
		string custom = Path.Combine(root, "Scenarios");
		foreach (var file in Files(campaigns, true).Concat(Files(custom, true)).Concat(Files(root, false))) {
			if (!file.Extension.Equals(".biq", StringComparison.OrdinalIgnoreCase)) continue;
			if (file.DirectoryName == root && file.Name.Equals("conquests.biq", StringComparison.OrdinalIgnoreCase)) continue;
			Group group = file.DirectoryName != campaigns ? Group.Other :
				file.Name.StartsWith("Intro", StringComparison.OrdinalIgnoreCase) ? Group.Intro : Group.Campaign;
			result.Add(new(file.FullName, Path.GetRelativePath(root, file.FullName), group, file.LastWriteTime));
		}
		return result.OrderBy(e => e.Group).ThenBy(e => e.Number ?? int.MaxValue)
			.ThenBy(e => e.Name, StringComparer.OrdinalIgnoreCase).ToList();
	}

	// A name is never a path. Resolve an existing name using its actual casing
	// so even on case-sensitive volumes we ask before replacing a game.
	internal static string SavePath(string root, string input, IEnumerable<Entry> saves) {
		string name = input.Trim();
		if (name.EndsWith(".json", StringComparison.OrdinalIgnoreCase)) name = name[..^5].Trim();
		if (name.Length == 0 || name.StartsWith('.') || name.EndsWith('.') ||
			name.Any(c => char.IsControl(c) || "/\\:".Contains(c)) ||
			Encoding.UTF8.GetByteCount(name) > 250) return null;
		string file = name + ".json";
		var existing = saves.FirstOrDefault(e => e.Relative == file)
			?? saves.FirstOrDefault(e => e.Relative.Equals(file, StringComparison.OrdinalIgnoreCase));
		return existing?.Path ?? Path.Combine(root, file);
	}
}
