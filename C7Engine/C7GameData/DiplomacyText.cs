using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;

namespace C7GameData {
	// What the leaders say on the diplomacy screen, read from Civ3's
	// Text/diplomacy.txt.
	//
	// The file is a list of sections. Each starts with comment lines naming
	// its placeholders ("; $PLAYER0 = player's name"), then "#NAME" and four
	// lines saying how its lines are laid out:
	//
	//   #civ 1      one block per civilization (barbarians excluded)
	//   #power 1    three blocks by strength: the AI weaker, even, stronger
	//   #mood 1     three blocks by mood: friendly, neutral, hostile
	//   #random 3   lines to pick from at random
	//
	// The blocks nest in that order, so a section with all of them has
	// civs * 3 * 3 * random lines.
	public class DiplomacyText {
		// Who a placeholder stands for, from the comment that names it.
		public enum Role {
			Other,
			AIName,
			AICiv,
			AIPeople,
			PlayerName,
			PlayerCiv,
			PlayerPeople,
			EnemyCiv,
		}

		public const int Weaker = 0, Even = 1, Stronger = 2;
		public const int Friendly = 0, Neutral = 1, Hostile = 2;

		public class Section {
			public string Name;
			public bool ByCiv, ByPower, ByMood;
			public int Random = 1;
			public List<string> Lines = new();
			public Dictionary<int, Role> Roles = new();

			// The lines to pick from for one civ, strength and mood. A civ
			// beyond the end of the file uses the first block.
			public List<string> Choices(int civ, int power, int mood) {
				int powers = ByPower ? 3 : 1;
				int moods = ByMood ? 3 : 1;
				int civs = ByCiv ? Lines.Count / (powers * moods * Random) : 1;
				if (civs == 0) {
					return new();
				}
				int c = ByCiv && civ >= 0 && civ < civs ? civ : 0;
				int p = ByPower ? Math.Clamp(power, 0, 2) : 0;
				int m = ByMood ? Math.Clamp(mood, 0, 2) : 0;
				int start = ((c * powers + p) * moods + m) * Random;
				return Lines.Skip(start).Take(Random).ToList();
			}
		}

		private static readonly Regex Placeholder = new(@"\$([A-Z]+)(\d*)");
		private static readonly Regex RoleComment = new(@"^;\s*\$([A-Z]+)(\d+)\s*=\s*(.*)$");

		public Dictionary<string, Section> Sections { get; } = new(StringComparer.OrdinalIgnoreCase);

		// "ru" for the Russian edition's file, "en" for the others. Only the
		// code page tells them apart.
		public string Language { get; private set; } = "en";

		public static DiplomacyText Load(string path) {
			byte[] bytes = File.ReadAllBytes(path);
			Encoding encoding = Codex.DetectEncoding(bytes);
			DiplomacyText text = Parse(encoding.GetString(bytes));
			text.Language = encoding.CodePage == 1251 ? "ru" : "en";
			return text;
		}

		public static DiplomacyText Parse(string content) {
			DiplomacyText text = new();
			Dictionary<int, Role> roles = new();
			Section section = null;
			int header = 0;
			foreach (string raw in content.Split('\n')) {
				string line = raw.TrimEnd('\r');
				if (line.StartsWith(';')) {
					// The comments before a section name its placeholders.
					if (section != null && header == 0) {
						section = null;
						roles = new();
					}
					Match match = RoleComment.Match(line);
					if (match.Success) {
						roles[int.Parse(match.Groups[2].Value)] = RoleOf(match.Groups[3].Value);
					}
					continue;
				}
				string trimmed = line.Trim();
				if (trimmed.StartsWith('#')) {
					string[] parts = trimmed.Substring(1).Split(' ', StringSplitOptions.RemoveEmptyEntries);
					if (parts.Length == 0) {
						continue;
					}
					if (parts.Length == 2 && section != null && header > 0 && int.TryParse(parts[1], out int value)) {
						switch (parts[0]) {
							case "civ": section.ByCiv = value != 0; break;
							case "power": section.ByPower = value != 0; break;
							case "mood": section.ByMood = value != 0; break;
							case "random": section.Random = Math.Max(1, value); break;
						}
						--header;
						continue;
					}
					section = new Section { Name = parts[0], Roles = roles };
					text.Sections[section.Name] = section;
					roles = new();
					header = 4;
					continue;
				}
				if (section != null && header == 0 && trimmed.Length > 0) {
					section.Lines.Add(trimmed);
				}
			}
			return text;
		}

		// The comments say "AI's name", "player's civ", "player's people
		// (ADJ)" and so on; anything else is left to the caller.
		public static Role RoleOf(string description) {
			string d = description.ToLowerInvariant();
			if (d.Contains("enemy")) {
				return d.Contains("people") ? Role.Other : Role.EnemyCiv;
			}
			bool player = d.Contains("player's") && !d.Contains("ai's");
			bool ai = d.Contains("ai's");
			if (d.Contains("people")) {
				return player ? Role.PlayerPeople : ai ? Role.AIPeople : Role.Other;
			}
			if (Regex.IsMatch(d, @"\bciv(ilization)?\b") && !d.Contains("stabbed") && !d.Contains("wants")
				&& !d.Contains("offer")) {
				return player ? Role.PlayerCiv : ai ? Role.AICiv : Role.Other;
			}
			if (d.Contains("name") || d.Contains("leader")) {
				return player ? Role.PlayerName : ai ? Role.AIName : Role.Other;
			}
			return Role.Other;
		}

		// A line of the section for this civ, strength and mood, with its
		// placeholders filled in by fill (given the placeholder's word, such
		// as "CIVADJ", and its role), or null if there is none whose
		// placeholders can all be filled.
		public string Pick(string sectionName, int civ, int power, int mood, Random random,
				Func<string, Role, string> fill) {
			if (!Sections.TryGetValue(sectionName, out Section section)) {
				return null;
			}
			List<string> choices = section.Choices(civ, power, mood);
			while (choices.Count > 0) {
				int i = random.Next(choices.Count);
				string line = Fill(choices[i], section, fill);
				if (line != null) {
					return line;
				}
				choices.RemoveAt(i);
			}
			return null;
		}

		private static string Fill(string line, Section section, Func<string, Role, string> fill) {
			bool ok = true;
			string result = Placeholder.Replace(line, match => {
				string word = match.Groups[1].Value;
				Role role = Role.Other;
				// A few lines of the original forgot the number. There the civ
				// is always the speaker's own, and the player is the player.
				bool known = match.Groups[2].Length > 0
					? section.Roles.TryGetValue(int.Parse(match.Groups[2].Value), out role)
					: (role = word switch { "CIVNAME" => Role.AICiv, "PLAYER" => Role.PlayerName, _ => Role.Other }) != Role.Other;
				string value = known ? fill(word, role) : null;
				if (string.IsNullOrEmpty(value)) {
					ok = false;
					return "";
				}
				return value;
			});
			if (!ok) {
				return null;
			}
			result = Regex.Replace(result, @"\s{2,}", " ").Trim();
			return result.Length > 0 ? char.ToUpper(result[0]) + result.Substring(1) : result;
		}
	}
}
