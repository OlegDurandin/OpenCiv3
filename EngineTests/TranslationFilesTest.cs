using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using EngineTests.Utils;
using Xunit;

namespace EngineTests;

// Checks the gettext translations in C7/Translations. The UI fills the
// translated strings in with string.Format, so a translation that does not
// keep the placeholders of the English text would throw or lose information
// at runtime. BBCode tags must also be kept, since RichTextLabels render them.
public class TranslationFilesTest {
	private static string TranslationsDir => PathUtils.getBasePath("../C7/Translations/");

	public static IEnumerable<object[]> PoFiles() {
		return Directory.GetFiles(TranslationsDir, "*.po").Select(path => new object[] { Path.GetFileName(path) });
	}

	private class Entry {
		public string Context;
		public string Id;
		public string IdPlural;
		public SortedDictionary<int, string> Translations = new();
	}

	[Fact]
	public void ThereAreTranslations() {
		Assert.NotEmpty(PoFiles());
	}

	[Theory]
	[MemberData(nameof(PoFiles))]
	public void TranslationsKeepPlaceholdersAndTags(string fileName) {
		List<Entry> entries = Parse(Path.Combine(TranslationsDir, fileName));
		Entry header = entries.Single(e => e.Id == "");
		int pluralForms = int.Parse(Regex.Match(header.Translations[0], @"nplurals=(\d+)").Groups[1].Value);

		HashSet<(string, string)> seen = new();
		foreach (Entry entry in entries.Where(e => e.Id != "")) {
			Assert.True(seen.Add((entry.Context, entry.Id)), $"Duplicate msgid: {entry.Id}");

			string source = entry.IdPlural ?? entry.Id;
			if (entry.IdPlural != null) {
				Assert.Equal(Placeholders(entry.Id), Placeholders(entry.IdPlural));
				Assert.Equal(pluralForms, entry.Translations.Count);
			} else {
				Assert.Single(entry.Translations);
			}

			foreach (string translation in entry.Translations.Values.Where(t => t != "")) {
				Assert.True(Placeholders(source).SequenceEqual(Placeholders(translation)),
					$"Placeholders differ between \"{source}\" and \"{translation}\"");
				Assert.True(Tags(source).SequenceEqual(Tags(translation)),
					$"BBCode tags differ between \"{source}\" and \"{translation}\"");

				object[] args = Enumerable.Repeat<object>(1, 10).ToArray();
				_ = string.Format(translation, args);
			}
		}
	}

	private static List<string> Placeholders(string text) {
		return Regex.Matches(text, @"\{\d+(:[^}]*)?\}").Select(m => m.Value).Order().ToList();
	}

	private static List<string> Tags(string text) {
		return Regex.Matches(text, @"\[/?(b|i|u|color|url)(=[^\]]*)?\]").Select(m => m.Value).Order().ToList();
	}

	// A minimal reader for the subset of the PO format used by the translations.
	private static List<Entry> Parse(string path) {
		List<Entry> entries = new();
		Entry current = null;
		StringBuilder target = null;
		Action<string> store = null;

		void Flush() {
			if (target != null) {
				store(target.ToString());
				target = null;
			}
		}

		void Begin(Action<string> setter, string quoted) {
			target = new StringBuilder(Unquote(quoted));
			store = setter;
		}

		foreach (string rawLine in File.ReadAllLines(path)) {
			string line = rawLine.Trim();
			if (line == "" || line.StartsWith('#')) {
				continue;
			}
			if (line.StartsWith('"')) {
				target.Append(Unquote(line));
				continue;
			}

			Match match = Regex.Match(line, @"^(msgctxt|msgid_plural|msgid|msgstr(?:\[(\d+)\])?) (.*)$");
			Assert.True(match.Success, $"Unexpected line in {path}: {line}");
			string keyword = match.Groups[1].Value;

			Flush();
			if (keyword == "msgctxt" || (keyword == "msgid" && current?.Translations.Count > 0) || current == null) {
				current = new Entry();
				entries.Add(current);
			}
			Entry entry = current;
			if (keyword == "msgctxt") {
				Begin(v => entry.Context = v, match.Groups[3].Value);
			} else if (keyword == "msgid") {
				Begin(v => entry.Id = v, match.Groups[3].Value);
			} else if (keyword == "msgid_plural") {
				Begin(v => entry.IdPlural = v, match.Groups[3].Value);
			} else {
				int index = match.Groups[2].Success ? int.Parse(match.Groups[2].Value) : 0;
				Begin(v => entry.Translations[index] = v, match.Groups[3].Value);
			}
		}
		Flush();
		return entries;
	}

	private static string Unquote(string quoted) {
		Assert.True(quoted.Length >= 2 && quoted[0] == '"' && quoted[^1] == '"', $"Not a quoted string: {quoted}");
		return Regex.Unescape(quoted.Substring(1, quoted.Length - 2));
	}
}
