using System.Collections.Generic;
using C7.UIElements;
using Godot;

/// <summary>
/// Helpers around Godot's TranslationServer.
///
/// English is the source language: every user-visible string is written in
/// English in the code and in scenes, and doubles as the translation key
/// (gettext msgid). Translations live in res://Translations/*.po and are
/// registered in project.godot. A string with no translation is shown in
/// English.
///
/// Godot translates the text of Labels, Buttons, RichTextLabels and the
/// like by itself, so constant strings set in scenes need no code. Strings
/// built in code should go through these helpers (or Node.Tr), with
/// numbered placeholders ({0}, {1}, ...) for the variable parts so that
/// translators can reorder them.
/// </summary>
public static class Localization {
	/// <summary>The value of the language preference that follows the OS locale.</summary>
	public const string SystemLanguage = "";

	/// <summary>The language the strings are written in.</summary>
	public const string SourceLanguage = "en";

	// Language names written in the language itself, as language pickers
	// usually show them. Languages missing here fall back to Godot's
	// English name for the locale.
	private static readonly Dictionary<string, string> NativeLanguageNames = new() {
		{ "en", "English" },
		{ "ru", "Русский" },
	};

	/// <summary>Translates a message into the current language.</summary>
	public static string Tr(string message) {
		// The empty msgid is the header of a .po file, not a message.
		if (string.IsNullOrEmpty(message)) {
			return message ?? "";
		}
		return TranslationServer.Translate(message);
	}

	/// <summary>
	/// Translates a format string, then fills in its {0}, {1}, ... placeholders.
	/// </summary>
	public static string TrFormat(string format, params object[] args) {
		return string.Format(Tr(format), args);
	}

	/// <summary>
	/// Picks the plural form for n in the current language, translates it, then
	/// fills in its placeholders. n is {0}; any further args are {1}, {2}, ...
	/// </summary>
	public static string TrPlural(string singular, string plural, int n, params object[] args) {
		object[] formatArgs = new object[args.Length + 1];
		formatArgs[0] = n;
		args.CopyTo(formatArgs, 1);
		return string.Format(TranslationServer.TranslatePlural(singular, plural, n), formatArgs);
	}

	/// <summary>
	/// The languages the player can pick: the source language plus every
	/// language that has a translation loaded.
	/// </summary>
	public static List<string> AvailableLanguages() {
		List<string> languages = [SourceLanguage];
		foreach (string locale in TranslationServer.GetLoadedLocales()) {
			string language = TranslationServer.StandardizeLocale(locale);
			if (!languages.Contains(language)) {
				languages.Add(language);
			}
		}
		return languages;
	}

	public static string LanguageName(string language) {
		return NativeLanguageNames.TryGetValue(language, out string name)
			? name
			: TranslationServer.GetLocaleName(language);
	}

	/// <summary>Switches to the language chosen in the preferences.</summary>
	public static void ApplyLanguagePreference() {
		string language = PreferencesSettings.GetLanguage();
		TranslationServer.SetLocale(language == SystemLanguage ? OS.GetLocale() : language);
	}
}
