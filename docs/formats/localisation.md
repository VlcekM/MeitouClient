# Localisation

How the original chooses its language and what a language brings, and how Meitou does the same
(`src/Meitou.Core/Localisation/`, `GameDatabase.Load`). Install layout: `locale/<code>/` holds
`LC_MESSAGES/main.mo` (compiled gettext, plus `main.po`/`main.pot` text sources), `<code>.translation`
(FCS record layer), fonts and other resource files, `tips.txt`, `names*.txt`. Codes seen: de_DE, es_ES,
fr_FR, it_IT, ja_JP, ko_KR, pt_BR, ru_RU, zh_CN; `en_GB` has only the `.pot`. Message format: [gettext](gettext.md).

## Language selection

Addresses are `kenshi_x64.exe` (1.0.68).

- **Verified** (`FUN_140175a90`): a fixed table maps the ten Steam names (english, german, french, russian, italian, portuguese,
  spanish, chinese, japanese, korean) to codes; each `locale/` folder not `_`-prefixed and not in the table is added with an empty Steam name.
  At every start, from `settings.cfg`'s `language` (L) and `steam_language` (S):
  1. Only when `SteamAPI_Init` succeeded (`FUN_140745490`): the Steam client's language (`ISteamApps` version 008,
     `GetCurrentGameLanguage`) replaces S when it differs, and that counts as a change.
  2. When L is empty and S is not, or on a change: the table entry whose Steam name is S.
  3. Else, or when none matched: L, if it is a table code or a folder.
  4. Else `en_GB`.
  5. Written back: `language` = the chosen code; `steam_language` = S, or when S is empty the chosen entry's Steam name. Setting a key
     replaces its line or appends one (`FUN_14017e1d0`), then the file is saved (`FUN_14013c0b0`).
  So a language picked in `settings.cfg` stays until the Steam client's language changes. Related: `FUN_1401753e0`, `FUN_1401751d0`,
  `FUN_1401750a0`, `FUN_140174c00`, `FUN_140174d50`; launcher language message `FUN_140124650`.
- **Verified** (`Ogre_RegisterResourceLocations` `140816d90`): for a non-English language its `locale/<code>` is registered as a resource
  folder after the base game's and before the mods' (the last registered location wins a name), so fonts, layouts, images and sounds
  placed there override the base. `en_GB` adds nothing.
- **Verified** (`Mods_LocateModTranslation` `14086f240`): per loaded mod, the first sorted sub-folder X of `<mod>/locale` that holds
  `LC_MESSAGES/main.mo` or `X.translation`. The first mod in load order that has one replaces the active language with X
  (messages from that mod's folder; the user's core translation is not applied).
- **Verified** (`Fcs_GameLoadSequence` `140870ae0`, `Fcs_LoadTranslationFile` `1406c29a0`): `.translation` files load with the mod loader.
  Order: core files, the user's `locale/<code>/<code>.translation`, mods, then the translation of the **first** mod that has one (not all
  mods' translations). **Observed** (en_GB vs de/ja/ru dumps): a translation record changes the name (and text fields) of the record with
  the same key; records of unloaded mods it names match nothing.
- **Observed** (the install's `.translation` files read with `FcsGameLoader`): besides changes (flag MODIFIED), de, es, fr, pt_BR and ru define
  word swaps of their own (MODIFIED clear; WORD_SWAPS with their DIALOGUE_LINEs and DIALOG_ACTIONs, e.g. ru's 583 records `<n>-RU.mod`, de's
  `__German Wordswaps.mod`), named after gendered endings. Names and texts carry them as [tokens](../game/dialogue.md#tokens):
  ru `Трактирщи/кца1/` takes `кца1`'s line "к", or "ца" when IS_FEMALE (who 0, T_ME) holds.
- **Verified** (tips `FUN_14091a280`, names `FUN_140641d80`): `tips.txt` and the `names*.txt` pools are resource lookups, so the language
  folder's copy replaces `data/`'s.
- **Observed**: `factionNames.txt`, `tips_DE.txt` and `translated.txt` are not read by the game.

## Meitou implementation

- `GameLanguage.Detect` applies the rules above; Meitou also accepts a code it has built-in texts for (`MeitouTranslations.HasEmbedded`)
  without a `locale/` folder. `SteamSession` reads the Steam client's language once Steamworks has started (`GameLanguage.SteamClientLanguage`;
  none in headless, screenshot and listing runs, which start no Steam). `Loc.Use` runs at start after `UserConfig.Load()`:
  `GameLanguage.StoreChoice` writes the two lines back (only when they change, other lines and bytes kept), then the language is
  detected. The launcher's Settings page
  picks the language for the game and itself: it writes only the `language` line of `settings.cfg` ([launcher](../launcher.md)).
- **Built-in language folders** (Meitou's rule): `assets/locale/<code>` is copied beside the executable as `locale/<code>`
  (`GameLanguage.BuiltInLocaleRoot`) and stands in for an install without `locale/<code>`. The install's own folder wins each resource it has
  (the overlay only when it holds files besides `LC_MESSAGES`, translations and `meitou.po`; `LC_MESSAGES`; the core translation), so a
  `meitou.po` alone there keeps the built-in folder's fonts, catalogue and translation. It is laid out as an
  install's (overlay, `LC_MESSAGES/main.po` read as `.po`), with the record translation in its text form (below). `uk_UA` ships one: Kenshi's
  interface catalogue (`main.po`, English msgids as keys), `tips.txt`, `names*.txt`, `uk_UA.translation.json` and a `gui/fonts/kenshi_fonts.xml`
  that draws every resource in the game's Exo 2 faces (Sentencia and Mailart Rubberstamp have no Cyrillic) with Codes 32-126, 1025-1169,
  U+2019 and the symbols Meitou's texts use (° · × • …), so Faithful mode shows є і ї ґ, the apostrophe and those symbols (**Verified**: the
  install's three Exo 2 faces have all of them in their cmap, fontTools).
- **Text form of a translation** (Meitou's rule, `RecordTextFile`): a language folder with no `<code>.translation` may have
  `<code>.translation.json`, a JSON object of record string id to `{"name": …, "strings": {field: text}}`. It applies in the core translation's
  place as the `.translation` with the same changes would (a rename keeps `BaseName`; string fields set as given); an id no data file defined is
  skipped. The fields a translation sets, from the installs' `gamedata.po` (`#: <id>:<n>`, the `.translation`'s field n): 0 `Description`,
  1 `description`, 2 `building category`, 3 `building group`, 4 `category`, 5 `inventory content name`, 6 `building name`, 7 `string`,
  8 `company description`, 9 `unexplored name`, 10 `display name`; no index is the name (**Observed**, ru_RU's `gamedata.po` against its
  `.translation`). Dialogue lines and word lists set `text0`, `text1`, ... as a `.translation` does. The member `word swaps` (no record has
  that id) defines the language's own gendered word swaps, `{"<name>": {"who": "me"|"target", "male": …, "female": …}}`: the token `/<name>/`
  says the female text when the speaker (`me`) or its target is female, else the male, made as the language's own WORD_SWAPS records (above).
  `uk_UA`'s covers the texts the installs' `gamedata.pot` lists, except internal names (diplomatic assaults, item cultures, physics
  attachments) and those the installed translations leave English, and every dialogue line and word list. Its word swaps are endings
  (`зроби/в_ла/` зробив or зробила, `готов/ий_а1/` by the target); a name ending in `1` follows the target, as ru_RU's do.
- **Catalog** (`GettextCatalog`): `main.mo` (LE/BE, plural splits, `\x04` context), else `main.po` (fuzzy and obsolete skipped). Plural rule
  (`PluralRule`) is parsed from the header `Plural-Forms`; Germanic when absent. Verified for all eight locales: `.mo` and `.po` give the same messages.
- **Placeholders**: `{N}`, `{N,num}`, `{N,num=fix,p=K}` (1-based, boost-format). `num` uses the language's culture. Translations may reorder them.
- **API**: `Loc.Tr(msgid[, args])`, `Loc.Plural(singular, plural, n, args)`. A msgid with no translation, and any text that is not a msgid
  (Meitou-only), returns unchanged, so lookups are exact and English stays English.
- **Record names**: a translation changes `GameRecord.Name`; logic that matched English names uses `GameRecord.BaseName` (the name before
  translation): GLOBAL CONSTANTS, the money item, "Nameless", the blank squad, default empire, faction/start/appearance/vendor-list/AI-package finds,
  title scenes, animation clips, and a level building state's `name` that is its record's ([name bar](../game/ui-screens.md)).
  A later data file's rename (a mod after the core translation) makes its name the `BaseName` again, as in English play, until a later
  translation renames it. A translation record no data file defined is dropped after loading (Meitou choice: the original keeps it), except
  the word swaps the translation defines itself (above; `GameDatabase.OwnWordSwap`, #2437).
- **UI strings**: strings that exist as msgids in `main.pot` go through the catalog at central sinks: UI bindings (`UiBindings.Coded`, captions and
  combo items), HUD `AddLines`, context-menu verbs, `Notice`, `Confirm`/`UpperTr`, `PlaceTooltip` (keys and values; bracketed headings by their
  inside), stat help (`StatHelpCatalog`), the loading tip, the day text, and the interpolated simulation messages (relations, bounties, research,
  campaigns, construction, fixtures, discoveries, crime names ([economy 11.2](../game/economy.md#112-how-a-bounty-is-gained)), crimes, arrests, bail,
  locks, shackles, trade; the host's save/load notices). After the catalogs, code mods' text sources may change the text
  ([modding](../modding.md) "Shown text"; Meitou's own, not in the original). The simulation keeps its English markers (the dialogue's engine `[Leave]` choice,
  matched by that text) and translates only the text it publishes or posts; the world hash and saves never contain translated text. Layout
  captions the original leaves English stay English; captions its code sets (the title's and the Esc menu's buttons,
  [ui-screens](../game/ui-screens.md#title-screen-and-its-windows)) are bound from the same msgids.
- **Meitou's own texts** (`MeitouTranslations`): the launcher, the title menu (`UpperTr`) and the settings menu's drawn captions, hints and choices
  are not in Kenshi's catalog, so after it `Loc.Tr` looks them up in a second gettext catalog: `src/Meitou.Core/Localisation/locale/<code>.po`
  (embedded; one per Kenshi language: `de_DE`, `es_ES`, `fr_FR`, `it_IT`, `ja_JP`, `ko_KR`, `pt_BR`, `ru_RU`, `zh_CN`, and `uk_UA`, which Kenshi lacks and the built-in folder below fills in). Over it go `locale/<code>/meitou.po` of the Kenshi folder, then of each loaded mod in load order, a
  later file winning a message as a later resource location wins a file (`GameLanguage.MeitouFiles`; `<code>` is the active code, a translation
  mod's too), so a user or mod adds a language or overrides a string without a rebuild. Meitou's rule: the original has no such file. Same format
  and rules as the game's catalog, exact lookups, English msgids; the launcher reads the built-in and Kenshi folder files for its own labels.
  Settings rows measure the active font's wrapped label and hint and grow to fit. A text the code builds with a value in it
  keeps the English sentence as its msgid with the game's `{1}`, `{2}` placeholders (`LauncherText.Translate("Version {1} for {2}.", …)`), so
  the catalog matches it and a translation may reorder the holes. Game and simulation messages do the same (`Loc.Tr("{1} is arresting {2}!", …)`). A
  character's line in a message ("name: line", `LockSystem.Say`) keeps the line as its own game msgid ("Pick failed") inside a `{1}: {2}` frame,
  so every language with a game catalogue translates the line. A Meitou entry cannot override a game msgid (the game's catalog is asked first).
  Where the game's sense is wrong, the code asks under a `msgctxt` (`Loc.TrIn`; without a context entry it falls back to `Tr`): the load notice
  "Loaded" is `msgctxt "save notice"`, since the game's "Loaded" is the ranged-weapon label (`getGUIData.cpp`, zh "已装载"; **Verified** in
  en_GB `main.pot`, zh_CN `main.po`).
- **Keeping Meitou's catalogs complete**: the build checks it (`analyzers/Meitou.Analyzers`, on Core, Data, Simulation, Game and the
  launcher). Meitou's texts are the literal arguments of `Loc.Tr`, `Loc.TrIn` (with its context), `Loc.Plural` (as a pair), `Loc.Mark`,
  `Loc.TrCaption`, `LauncherText.Translate`, `UpperTr` and the launcher's `Tr` anywhere, inside ternaries and interpolation holes too, but not a
  literal used as a key, switch pattern or comparison; prose literals in the player-facing files (`ProseRules.Scope`); and captions of the
  launcher's `.axaml` files. MEI0001 fails on interpolated prose (`$"..."`, which no catalog can match) not in `locale/meitou.built`, the
  baseline of built texts still to convert (a converted text's line is removed by hand). MEI0002 fails when a built-in `.po` lacks a usable
  translation: no entry, fuzzy, empty or wrong number of plural forms, placeholders or leading and trailing whitespace that differ from the
  English. MEI0003 (reported by Meitou.Core's build) fails on an entry a catalog enters twice. Translations are written by hand into every
  built-in catalog, no machine translation; a new language starts from a copy of an existing `.po`. `locale/meitou.ignore` lists prose that is
  not Meitou's to translate in two sections: texts Kenshi's own catalog translates (a Meitou entry cannot override a game msgid), which still
  need an entry when the launcher shows them, since it reads no game catalog; and widget, skin, icon, font, brand and record names.
- **Fonts, tips, names**: through the overlay folder (`OgreScriptResources.ForInstall`) and `Loc.FindTextFile`.
- **New-game option help**: `NewGameHelpCatalog` reads the installed English `main.pot` source references and passes the exact msgid through `Loc.Tr`; no paraphrases or translated paragraphs are embedded. Missing translations fall back to the original English; a missing template leaves help empty. Font resources use the active locale overlay.
- All text files are read and written as UTF-8, except `settings.cfg`: without a byte order mark it is edited as Latin-1, so its bytes are kept.

## Server dashboard

The [web admin page](../dedicated-server.md#web-administration) uses the built-in catalogs with `msgctxt "admin"`.
Mark static captions with `data-tr`. The page also translates `aria-label`, `placeholder`, `alt` and `title` at startup.
Use `tr("English text {1}", value)` for dynamic captions and keep command values separate from labels.
The authenticated `/api/languages` route returns the built-in language tags and only the selected dashboard messages.

## Machine translation

Meitou's own, not in the original; display only, like every shown text.

- **Services** (`src/Meitou.Core/Translation`): one contract, `IMachineTranslator`, with LibreTranslate (`POST /translate`, the server's
  address, an optional key; a language's code is the first of `pt-BR`, `zh-Hans`/`zh-Hant`, `pt` its `GET /languages` lists), Google Cloud
  Translation Basic v2 (key in the `X-goog-api-key` header, Chinese `zh-CN`/`zh-TW`) and Azure AI Translator v3 (key and region headers,
  Chinese `zh-Hans`/`zh-Hant`). Texts go as HTML: `TranslationShield` turns placeholders (`{1}`), dialogue tokens (`/YOURNAME/`), colour
  codes, the written `\n` and `%s`/`%d` into empty marker tags the services keep, line breaks into `<br>`, and restores them; an answer that lost
  or doubled a marker, or holds a tag of its own, is dropped. A text the service detects as already in the target language stays as it is.
  Google's terms ask that its results say they are Google's.
- **Shown text** (Interface settings, *My translation service* with *Also translate game text*; `UserConfig.MachineTranslation*`, the same
  service the player's own chat translation uses, [replication](../replication.md) "Chat translation"): `ShownTranslation` is `ShownText.Machine`, the
  engine's pass after every mod's source ([modding](../modding.md) "Shown text"). It translates a `Message` still its English `msgid` (no
  catalog or source translated it), a `Record` text and a `DialogueLine` no source changed (`ShownTextContext.Original`), never a `Name`, into
  the chosen language (the game's by default). A text shows as it is until its translation comes back (batched, off the asking thread), then
  `ShownText.Refresh` shows it; a dialogue line already said keeps its text. Translations are kept per service and language in
  `<data folder>/translations/<service>.<code>.jsonl` (one `{"s", "t"}` object a line, "" for a text kept as it is), so each text is sent once.
  Texts that differ only in their digits are sent `ShownTranslation.MaxVariants` (8) times at most, kept ones counting: a text built with a live
  number (a counter, a timer, the row's own hint) is a new text at each change, and was sent again each time. Google and Azure bill by the
  character, so they send no more a day (UTC) than `MachineTranslationDailyChars` (50,000 by default, 0 no limit; `TranslationAllowance`,
  counted per service in `<data folder>/translations/<service>.usage.json`, a refused request not counted); past it texts show as they are until
  the next day. The row's hint shows the characters sent, today's count against the limit and the last error. Each failed request (chat's
  or the game text's) shows an error notice on screen with its count against `MachineTranslators.MaxFailures` (6) and the error; the sixth in a
  row stops that translation, says so, and a red *Translation stopped* row under the service says it until a translation setting changes or the
  game restarts (the count is not kept); a service missing its key shows there too. The key is kept only in the user's settings file.

## Code mods' catalogues

- **Observed** (installed KenshiLib plugin mods BetterLooting, BuildingSearchBar, JobManagement, MapMarkers, SquadAutonomy, read with a
  scratch `.mo` dump): each ships its own gettext domain as `<mod>/locale/<code>/LC_MESSAGES/<domain>.mo` (some with the `.po` beside it),
  e.g. `better_looting`, `search_bar`, `kenshi_job_management`, `map_markers`, `SquadAutonomy`. Msgids are the English texts; an `en_GB`
  catalogue may reword them (MapMarkers), folder case varies (SquadAutonomy's `de_De`), and a `.mo` may hold less than its `.po`
  (BuildingSearchBar de_DE: the `.mo` has only "SEARCH", the `.po` also "Search").
- **Unknown**: how those plugins choose the catalogue's language (the plugin library's lookup was not read). Meitou's reader
  (`ModTranslations`, [modding](../modding.md) "Translations") takes the game's code ignoring case, else the same language part.
