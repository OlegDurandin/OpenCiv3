using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using Serilog;

namespace C7GameData {
	public class CodexEntry {
		public string Key { get; set; }
		public string DisplayName { get; set; }
		public string Body { get; set; }
		public string Description { get; set; }
	}

	public class Codex {
		private static readonly Regex LinkRegex = new(@"\$LINK<([^=<>]+)=([^>]+)>");
		private static readonly Regex EmphasisRegex = new(@"\[([^\[\]]+)\](?!\()");
		private static readonly Regex BoldRegex = new(@"\{([^{}]+)\}");

		private static readonly ILogger log = Log.ForContext<Codex>();

		public Dictionary<string, CodexEntry> Entries { get; } = new(StringComparer.OrdinalIgnoreCase);
		public List<string> GameConceptKeys { get; } = new();

		// Civ3 writes its text files in the Windows code page of its edition.
		public static Encoding DetectEncoding(byte[] bytes) => QueryCiv3.Util.DetectEncoding(bytes);

		// The code page of the Civilopedia read, so of the edition; null
		// without one.
		public Encoding Encoding { get; private set; }

		public Codex() { }

		public Codex(string path) {
			if (string.IsNullOrEmpty(path) || !File.Exists(path)) {
				log.Warning($"Civilopedia text file '{path}' not found; Codex will show only game-generated content");
				return;
			}

			byte[] bytes = File.ReadAllBytes(path);
			Encoding = DetectEncoding(bytes);
			string content = Encoding.GetString(bytes);
			ParseInto(content);
		}

		public static Codex Parse(string content) {
			Codex codex = new();
			codex.ParseInto(content);
			return codex;
		}

		public CodexEntry GetEntry(string key) {
			if (key is null) {
				return null;
			}
			Entries.TryGetValue(key.Trim(), out CodexEntry entry);
			return entry;
		}

		// Conquests splits the eight traits between both pages of one concept.
		// Padded headings are parsed as bold text, unpadded ones as subheadings.
		public string GetTraitText(Civilization.Trait trait, string translatedName) {
			CodexEntry strengths = GetEntry("GCON_Strengths");
			if (strengths == null) return null;
			foreach (string page in new[] { strengths.Body, strengths.Description }) {
				if (page == null) continue;
				string[] paragraphs = page.Split("\n\n");
				for (int i = 0; i + 1 < paragraphs.Length; i++) {
					string heading = paragraphs[i].Trim();
					if (heading.StartsWith("## "))
						heading = heading[3..].Trim();
					else if (heading.StartsWith("**") && heading.EndsWith("**") && heading.Length > 4)
						heading = heading[2..^2].Trim();
					else
						continue;
					if (heading.Equals(translatedName, StringComparison.OrdinalIgnoreCase)
							|| heading.Equals(trait.ToString(), StringComparison.OrdinalIgnoreCase))
						return paragraphs[i + 1].Trim();
				}
			}
			return null;
		}

		private void ParseInto(string content) {
			if (content is null) {
				return;
			}

			CodexEntry currentEntry = null;
			List<string> currentParagraphLines = null;
			bool inGameConceptKeys = false;
			bool inDescription = false;
			bool contentStarted = false;

			foreach (string rawLine in content.Split('\n')) {
				string line = rawLine.TrimEnd('\r');

				if (line.StartsWith(';')) {
					continue;
				}

				if (line.StartsWith('#')) {
					string header = line.Substring(1).Trim();
					if (header == "GAME_CONCEPTS_KEYS") {
						FlushParagraph(currentEntry, inDescription, ref currentParagraphLines);
						inGameConceptKeys = true;
						currentEntry = null;
						currentParagraphLines = null;
						continue;
					}
					inGameConceptKeys = false;

					FlushParagraph(currentEntry, inDescription, ref currentParagraphLines);

					inDescription = header.StartsWith("DESC_");
					string key = inDescription ? header.Substring(5).Trim() : header;
					currentEntry = GetOrCreateEntry(key);
					currentParagraphLines = null;
					contentStarted = false;
					continue;
				}

				if (inGameConceptKeys) {
					if (line.Trim().Length > 0) {
						GameConceptKeys.Add(line.Trim());
					}
					continue;
				}

				if (currentEntry is null) {
					continue;
				}

				if (line.StartsWith('^')) {
					contentStarted = true;
					string text = line.Substring(1);
					if (text.Length == 0) {
						FlushParagraph(currentEntry, inDescription, ref currentParagraphLines);
					} else {
						FlushParagraph(currentEntry, inDescription, ref currentParagraphLines);
						currentParagraphLines = new List<string> { text };
					}
					continue;
				}

				if (line.Trim().Length == 0) {
					continue;
				}

				if (!inDescription && !contentStarted && currentParagraphLines is null && currentEntry.Body is null && string.IsNullOrEmpty(currentEntry.DisplayName)) {
					currentEntry.DisplayName = line.Trim();
					continue;
				}

				currentParagraphLines ??= new List<string>();
				currentParagraphLines.Add(line);
			}

			FlushParagraph(currentEntry, inDescription, ref currentParagraphLines);

			foreach (string key in Entries.Keys.ToList()) {
				CodexEntry entry = Entries[key];
				if (string.IsNullOrEmpty(entry.DisplayName) && string.IsNullOrEmpty(entry.Body) && string.IsNullOrEmpty(entry.Description)) {
					Entries.Remove(key);
				}
			}
		}

		private static void FlushParagraph(CodexEntry entry, bool inDescription, ref List<string> paragraphLines) {
			if (entry is null || paragraphLines is null || paragraphLines.Count == 0) {
				paragraphLines = null;
				return;
			}

			// Civ3 marks emphasized terms with [brackets] and highlighted terms with
			// {braces}. Brackets render as bold or italics depending on platform;
			// standardize on italics. A whole-line {Title} is a subheading; all
			// other braces are bold.
			string joined = EmphasisRegex.Replace(string.Join(' ', paragraphLines), "*$1*");
			joined = LinkRegex.Replace(joined, match =>
				$"[{match.Groups[1].Value}](key:{match.Groups[2].Value.Trim()})");

			if (joined.StartsWith('{') && joined.EndsWith('}') && joined.Length > 2 && !joined.Contains('\t')) {
				joined = "## " + joined.Substring(1, joined.Length - 2).Trim();
			} else {
				joined = BoldRegex.Replace(joined, "**$1**");
			}

			string target = inDescription ? entry.Description : entry.Body;
			entry.Description = inDescription ? target is null ? joined : target + "\n\n" + joined : entry.Description;
			entry.Body = inDescription ? entry.Body : target is null ? joined : target + "\n\n" + joined;
			paragraphLines = null;
		}

		private CodexEntry GetOrCreateEntry(string key) {
			string trimmed = key.Trim();
			if (!Entries.TryGetValue(trimmed, out CodexEntry entry)) {
				entry = new CodexEntry { Key = trimmed };
				Entries.Add(trimmed, entry);
			}
			return entry;
		}
	}
}
