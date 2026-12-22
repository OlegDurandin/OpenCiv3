using System;

namespace C7Engine {
	// The engine writes the text it shows to players in English, like the UI
	// does, and passes it through here. The UI plugs its translations in at
	// startup (Godot's TranslationServer); without them, as in the tests, the
	// English text is kept.
	public static class Translation {
		// The context of a civilization's adjective, which is often the same
		// English word as its noun ("Chinese").
		public const string AdjectiveContext = "Civilization adjective";
		public const string NounContext = "Civilization noun";
		// The people as an adjective in the plural, as in "the {0} merchants",
		// for languages where that differs from the adjective.
		public const string PeopleContext = "Civilization people";

		// Translates a message, given the message and an optional context.
		public static Func<string, string, string> Translator = (message, context) => message;

		public static string Tr(string message, string context = null) {
			// The empty msgid is the header of a .po file, not a message.
			if (string.IsNullOrEmpty(message)) {
				return message ?? "";
			}
			return Translator(message, context);
		}

		// Picks the plural form for n, given the English singular and plural.
		public static Func<string, string, int, string> PluralTranslator = (singular, plural, n) => n == 1 ? singular : plural;

		// Translates a format string, then fills in its {0}, {1}, ... placeholders.
		public static string TrFormat(string format, params object[] args) {
			return string.Format(Tr(format), args);
		}

		// Picks and translates the plural form for n, then fills in its
		// placeholders. n is {0}; any further args are {1}, {2}, ...
		public static string TrPlural(string singular, string plural, int n, params object[] args) {
			object[] formatArgs = new object[args.Length + 1];
			formatArgs[0] = n;
			args.CopyTo(formatArgs, 1);
			return string.Format(PluralTranslator(singular, plural, n), formatArgs);
		}
	}
}
