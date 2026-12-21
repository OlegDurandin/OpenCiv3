# Localization

OpenCiv3 uses Godot's built-in translation system with gettext `.po` files.

English is the source language. Every user-visible string is written in English in the code and in scenes, and that English text is also the translation key (the `msgid`). A string with no translation is shown in English.

Translations are in `C7/Translations/<language>.po` and are listed in `project.godot` under `internationalization/locale/translations`.

Each language can have two files:

* `<language>.po` translates the text of the code and scenes.
* `civ3_<language>.po` translates the names in the Civilization III rules (`C7/Lua/civ3/ruleset.json`): units, buildings, technologies, governments, resources, terrain, civilizations and their leaders, city names, great and scientific leaders, difficulty and experience levels. The msgids are the English names of the rules. A civilization's noun and adjective are often the same English word ("Chinese"), so they have the contexts `Civilization noun` and `Civilization adjective`. The Russian file takes its names from the Russian edition of Civilization III.

Civilopedia articles are read from the Civilization III files, in the language of the installed edition. `Civilopedia.txt` is read in the Windows code page of that edition: 1251 for the Russian one, 1252 otherwise.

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
* Names from the game data are translated where they are shown, with `TrName(unit.name)`, and the civilization's people and adjective with `TrNoun(civ)` and `TrAdjective(civ)`. Keep the English name wherever the code looks things up by name.
* The engine (C7Engine) cannot call Godot. Text that it builds for players goes through `C7Engine.Translation.Tr`, `TrFormat` and `TrPlural`, which the UI connects to Godot's translations at startup (`Localization.ConnectEngine`). Without them, as in the tests, the English text is kept.
* Lua scripts translate their text with `game_data().Tr(...)`, or `context.gameData.Tr(...)` where they get a context, before `string.format`. Their translations keep the `%d` and `%s` placeholders.
* New cities and great leaders get their names in the language of the game when they appear, as in Civilization III, so a saved game keeps the names it was played with.

A new string that is not in a `.po` file yet is shown in English, so a missing translation never breaks the game.

## Adding or updating a translation

1. Copy `C7/Translations/ru.po` to `C7/Translations/<language>.po`, where `<language>` is a locale code such as `de` or `pt_BR`.
2. Change `Language` and `Plural-Forms` in the header for the new language.
3. Replace every `msgstr` with the translation, or leave it empty to keep the English text. A PO editor such as Poedit can do this.
4. Add the file to `internationalization/locale/translations` in `project.godot`. Do the same for `civ3_<language>.po` if the language has one.
5. Optionally add the language's own name to `NativeLanguageNames` in `C7/Localization.cs`. The language picker lists every language that has a translation.

`EngineTests/TranslationFilesTest.cs` checks that every translation keeps the placeholders and BBCode tags of the English text.
