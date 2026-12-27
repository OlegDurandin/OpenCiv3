using System.Collections.Generic;
using C7.UIElements;
using C7GameData;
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

	/// <summary>
	/// Translates a name from the game data, such as a unit, building or
	/// technology name. The names are translated in the game mode's own .po
	/// file, as civ3_ru.po does for Civilization III.
	/// </summary>
	public static string TrName(string name) => Tr(name);

	/// <summary>What the people call the player, as in "{0}, terrible news!"</summary>
	public static string RulerTitleOf(Player player) =>
		RulerTitle.For(player, System.Random.Shared) is { } title ? TrContext(title, "ruler title") : Tr("Sir");

	/// <summary>A leader as they are announced: "Queen Elizabeth".</summary>
	public static string LeaderWithTitle(Civilization civ) => string.IsNullOrEmpty(civ.leaderTitle) ? TrName(civ.leader)
		: TrFormat("{0} {1}", TrContext(civ.leaderTitle, "title of " + civ.leader), TrName(civ.leader));

	/// <summary>The civilization's people, as in "The {0} have been destroyed."</summary>
	public static string TrNoun(Civilization civ) => TrContext(civ?.noun, NounContext);

	/// <summary>The civilization's adjective, as in "the {0} people".</summary>
	public static string TrAdjective(Civilization civ) => TrContext(civ?.adjective, AdjectiveContext);

	/// <summary>The civilization's adjective for its people, as in "the {0} merchants".</summary>
	public static string TrPeople(Civilization civ) => TrContext(civ?.adjective, PeopleContext);

	// A civilization's noun and adjective are often the same English word
	// ("Chinese"), so they are told apart by their context.
	private const string NounContext = C7Engine.Translation.NounContext;
	private const string AdjectiveContext = C7Engine.Translation.AdjectiveContext;
	private const string PeopleContext = C7Engine.Translation.PeopleContext;

	private static string TrContext(string message, string context) {
		return string.IsNullOrEmpty(message) ? message ?? "" : TranslationServer.Translate(message, context);
	}

	/// <summary>Lets the engine translate the text it builds, such as unit descriptions.</summary>
	public static void ConnectEngine() {
		C7Engine.Translation.Translator = (message, context) =>
			context == null ? TranslationServer.Translate(message) : TranslationServer.Translate(message, context);
		C7Engine.Translation.PluralTranslator = (singular, plural, n) => TranslationServer.TranslatePlural(singular, plural, n);
	}

	/// <summary>Switches to the language chosen in the preferences.</summary>
	public static void ApplyLanguagePreference() {
		string language = PreferencesSettings.GetLanguage();
		TranslationServer.SetLocale(language == SystemLanguage ? OS.GetLocale() : language);
	}
}
