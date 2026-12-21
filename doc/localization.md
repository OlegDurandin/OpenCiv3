# Localization

OpenCiv3 uses Godot's built-in translation system with gettext `.po` files.

English is the source language. Every user-visible string is written in English in the code and in scenes, and that English text is also the translation key (the `msgid`). A string with no translation is shown in English.

Translations are in `C7/Translations/<language>.po` and are listed in `project.godot` under `internationalization/locale/translations`.

Text that comes from the Civilization III files or from the rules (unit, building, technology and civilization names, Civilopedia articles) is not translated here. It is shown as the game data has it.

## Choosing the language

By default the game follows the language of the operating system. The player can choose another language under Preferences > Language. The choice is stored as `Language` in the `[Preferences]` section of `C7.ini`, and an empty value means the system language. Some screens show a new language only after they are opened again.

## Writing translatable code

* Labels, Buttons, RichTextLabels and other controls translate the text set on them by themselves. Text set in a scene needs no code, only an entry in the `.po` files.
* Text built in code goes through the helpers in `C7/Localization.cs` (with `using static Localization;`), or `Tr()` on a Node:

```csharp
label.Text = Tr("Please wait...");
label.Text = TrFormat("Treasury: {0}", player.gold);
label.Text = TrPlural("Growth in {0} turn.", "Growth in {0} turns.", turns);
```

* Use numbered placeholders (`{0}`, `{1}`, ...) for the variable parts. Don't build sentences by concatenating pieces: word order differs between languages.
* Use `TrPlural` when a number decides the form of a word. Many languages have more than two plural forms.
* Inside a static method of a Node, `Tr` is the instance method and does not compile. Call `Localization.Tr` there.

A new string that is not in a `.po` file yet is shown in English, so a missing translation never breaks the game.

## Adding or updating a translation

1. Copy `C7/Translations/ru.po` to `C7/Translations/<language>.po`, where `<language>` is a locale code such as `de` or `pt_BR`.
2. Change `Language` and `Plural-Forms` in the header for the new language.
3. Replace every `msgstr` with the translation, or leave it empty to keep the English text. A PO editor such as Poedit can do this.
4. Add the file to `internationalization/locale/translations` in `project.godot`.
5. Optionally add the language's own name to `NativeLanguageNames` in `C7/Localization.cs`. The language picker lists every language that has a translation.

`EngineTests/TranslationFilesTest.cs` checks that every translation keeps the placeholders and BBCode tags of the English text.
