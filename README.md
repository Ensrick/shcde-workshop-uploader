# shcde-workshop-uploader

Steam Workshop uploader CLI for Stronghold Crusader Definitive Edition (Steam app 3024040; works for any app id).
It is a drop-in replacement for `pdengine.steamugc.tool.exe` 1.0.2 (the uploader shipped with the SHCDE Script
Extender): same flags, same meaning, so existing scripts only change the exe path.

## Why it exists

pdengine prints `Updating Item: ... As <title>` through Spectre.Console markup without escaping it. SHCDE Script
Extender mods are titled `[SE] <name>`, and Spectre reads `[SE]` as a style tag: the tool throws
`Could not find color or style 'SE'` and hangs, both when setting such a title and on every later update of an item
that already has one. This tool prints with plain `Console.WriteLine`; titles, descriptions and change notes are
printed and sent verbatim and never pass through a markup engine or a format string.

Other differences from pdengine:

- Exit code 0 only when Steam answers `k_EResultOK`; the last line is always `Result: ...`.
- Paths are checked before Steam is touched: a missing `-s` folder, `-o` image or `-z` file is an error (exit 2),
  not a silent skip. An empty `-s` folder is an error too.
- `-z` is read as strict UTF-8 (a BOM is fine) and refused over 8000 characters or 8000 UTF-8 bytes.
- Unknown `-h` values are an error (pdengine silently used Unlisted). `-d` and `-z` together are an error.
- `-u` and `-r` first run a read-only details query: the item must exist, belong to `-a`, and be owned by the
  logged-in account. The current title is printed.
- If Steam refuses any field (for example a title over 128 UTF-8 bytes), nothing is submitted.
- `-w` dependencies are added after the update succeeds, and each result is checked.
- `--query` lists your published items for the app (read-only). `--selftest` checks parsing and printing offline.

## Build

```
dotnet publish ShcdeWorkshopUploader.csproj -c Release
```

Output: `bin\Release\publish\shcde-workshop-uploader.exe` plus `Steamworks.NET.dll` and `steam_api64.dll`
(framework-dependent; needs the .NET 8 runtime, x64). Steam must be running and logged in for every mode except
`--selftest`.

## Flags

| Flag | Meaning |
|---|---|
| `-a, --appid <id>` | Steam app id (required except `--selftest`) |
| `-i, --item <id>` | Workshop item id (`-u`, `-r`) |
| `-u, --update` | update item `-i` |
| `-n, --insert` | create a new item (`Created item <id>`), then apply the fields below to it |
| `-r, --delete` | delete item `-i` |
| `--query` | list the logged-in user's published items for `-a`: id, visibility, title |
| `--selftest` | offline parser / validation / printing checks; never initializes Steam |
| `--dry-run` | with `-u`/`-n`/`-r`: validate, init Steam, run the read-only item check, then stop before CreateItem / StartItemUpdate / DeleteItem (`Result: DryRun ...`, exit 0) |
| `-k, --specify-name <text>` | title |
| `-d, --specify-desc <text>` | description |
| `-z, --specify-desc-file <file>` | description from a UTF-8 file |
| `-s, --source-dir <dir>` | content folder; omit for a metadata-only update (no SetItemContent) |
| `-o, --source-icon <file>` | preview image |
| `-h, --specify-visibility <v>` | `Public`, `Private`, `FriendsOnly`, `Unlisted` (case-insensitive) |
| `-c, --specify-change <text>` | change note |
| `-t, --specify-tags <t,...>` | tags: a comma list and/or several values (`-t Units,Stats Maps`) |
| `-w, --specify-depends <id,...>` | required items to add as dependencies |
| `-l, --specify-lang <lang>` | language of this update (Steam API name, e.g. `english`) |
| `-m, --specify-metadata <text>` | item metadata string |
| `-v, --verbose` | also print the full description |
| `--help`, `--version` | |

Values may be given as `-k value`, `-kvalue`, `--specify-name value` or `--specify-name=value`. A value option
always takes the next argument as-is, even one starting with `-`.

## Examples

```
shcde-workshop-uploader -a 3024040 --query
shcde-workshop-uploader -a 3024040 -u -i 3726034964 -k "[SE] Unit Stat Editor" --dry-run
shcde-workshop-uploader -a 3024040 -u -i 3726034964 -k "[SE] Unit Stat Editor" -z desc.txt
shcde-workshop-uploader -a 3024040 -u -i 3726034964 -s upload -o preview.png -c "1.2.0: fixes"
shcde-workshop-uploader -a 3024040 -n -k "[SE] New Mod" -z desc.txt -s upload -o preview.png -h Private
```

## Exit codes

| Code | Meaning |
|---|---|
| 0 | Steam answered `k_EResultOK` (`Result: OK ...`) |
| 1 | Steam answered anything else, refused a field, or the item check failed (`Result: <EResult> item <id>`) |
| 2 | bad arguments or paths; Steam was never initialized |
| 3 | SteamAPI init failed (Steam not running or not logged in, or steam_api64.dll missing) |
| 4 | Steam did not answer in time (2 min per call, 15 min for an upload); it may still finish |
| 10 | unexpected error |
| 130 | interrupted (Ctrl+C); Steam may still finish a submitted call |

Ground truth for a content upload remains `Steam\logs\workshop_log.txt` (`Uploaded new content ... for item <id>`).

## Third-party files (lib/)

- `Steamworks.NET.dll` 2024.8.0: Steamworks.NET by Riley Labrecque, MIT licence,
  https://github.com/rlabrecque/Steamworks.NET (the win-x64 build from the NuGet package, as shipped with
  pdengine.steamugc.tool 1.0.2).
- `steam_api64.dll` (Steamworks SDK 1.60 redistributable, Valve), copied from the same pdengine 1.0.2 folder.
