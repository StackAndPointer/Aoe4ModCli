# Aoe4ModCli

Aoe4ModCli provides AI with the capability to create AoE4 tuning packs and develop game modes. It edits and builds Extension projects and inspects their game-mode and SCAR assets. Commands that need the Content Editor load its installed assemblies in-process via `Bridge.Initialize(true)`, without opening an editor window, starting the game, or using MCP. Keep the installed editor files and game data intact.

For map development, install [StackAndPointer/AoE4MapCLI](https://github.com/StackAndPointer/AoE4MapCLI) separately.

## Installation

Download the `win-x64.zip` asset and its `.sha256` file from [GitHub Releases](https://github.com/StackAndPointer/Aoe4ModCli/releases). Compare the ZIP's `Get-FileHash -Algorithm SHA256` result with the checksum file. Extract the archive and place `Aoe4ModCli.exe` and `Aoe4ModCli.exe.config` next to the installed `EssenceEditor.exe` in the Age of Empires IV game directory. Leave the editor files in place; the release does not ship them.

To build from source, run `build-deploy.ps1` with PowerShell 7. Pass `-GameDirectory` with your Age of Empires IV installation directory to deploy, or use `-BuildOnly` to build without deploying. Building requires a .NET SDK and the .NET Framework 4.7.2 targeting pack. The script builds only the CLI and deploys its EXE and config; it neither builds nor replaces the editor.

## Tuning Packs

```powershell
# Run from the repository root. Use output directories that do not yet exist.
$gameDirectory = Read-Host 'Enter the Age of Empires IV installation directory without quotes'
$cli = Join-Path $gameDirectory 'Aoe4ModCli.exe'
$plan = Join-Path $PWD 'examples/spearman.json'
$source = Join-Path $env:TEMP 'MyTuningSource'
$edited = Join-Path $env:TEMP 'MyTuningEdited'
$packed = Join-Path $env:TEMP 'MyTuningBuild'
$project = Join-Path $source 'MyTuning.aoe4mod'

& $cli probe
& $cli list 'weapon_spearman' --limit 20
& $cli templates --match weapon
& $cli schema weapon --match damage
& $cli fields 'weapon\races\common\melee\weapon_spearman_1' --match 'damage'
& $cli search 'weapon\races\common\melee\weapon_spearman_1' --match 'weapon_bag\damage' --min 7 --max 9
& $cli search '*' --match 'weapon_bag\damage\max' --value 7 --limit 100
& $cli referrers 'weapon\races\common\melee\weapon_spearman_1' --scope 'ebps\races\chinese\units\unit_spearman_1_chi'
& $cli create $source MyTuning
& $cli inspect $project
& $cli apply $project $plan --dry-run
& $cli apply $project $plan --out $edited
& $cli diff 'weapon\races\common\melee\weapon_spearman_1' (Join-Path $edited 'MyTuning.aoe4mod')
& $cli build (Join-Path $edited 'MyTuning.aoe4mod') --preview
& $cli build (Join-Path $edited 'MyTuning.aoe4mod') --out $packed
```

Put related queries in one UTF-8 JSON file to run them in a single process:

```json
{
  "commands": [
    ["list", "unit_spearman_1_chi"],
    ["fields", "ebps\\races\\chinese\\units\\unit_spearman_1_chi", "--match", "cost"],
    ["references", "ebps\\races\\chinese\\units\\unit_spearman_1_chi", "--match", "weapon"]
  ]
}
```

```powershell
$commandsPath = Join-Path $PWD 'commands.json' # The JSON file above.
$resultsPath = Join-Path $env:TEMP 'aoe4-results.jsonl'
$logPath = Join-Path $env:TEMP 'aoe4-editor.log'
& $cli batch $commandsPath 1> $resultsPath 2> $logPath
```

`batch` resolves relative paths from the caller's working directory and runs up to 50 commands in order. It writes one JSON line per completed command and stops on failure without discarding previous rows. Attribute commands share the stock tree and consecutive reads of the same project reuse its overlay. Do not edit the project externally during the batch. A real build releases the tuning session first because the burner may load its own stock tree. Batching avoids repeated loads; it does not reduce the memory needed for a full attribute tree.

Keep query requests, JSONL results, and logs under the Git-ignored `artifacts/queries/` directory. Reuse them for the same game build and project snapshot, and use `expected` with `apply --dry-run` to check live values before editing. See the [tuning-pack skill](.agents/skills/aoe4-tuning-pack-development/SKILL.md) for complete workflows and examples.

- `list` and `fields` accept an optional `.aoe4mod` path and prefer project overrides. Use `next_offset` to page through `list` results; `fields` accepts `--variant`, which defaults to `default`.
- `templates` and `schema` describe the installed templates, field types, defaults, enum choices, and reference targets. `search` scans effective instances by name substring or `*`, text or numeric range, and optional field and variant filters. `referrers` scans in the opposite direction: it finds fields that reference an instance. Both support pagination.
- Use `describe` for an instance's template, PBG ID, and variants; `references` and `lists` for links and ordered rows; `texts` for LocString paths, database IDs, keys, and resolved text; and `diff` for stock-to-project value changes.
- A same-name override preserves the stock PBG ID. `instance-copy` and `compose.copies` create independent IDs. If an older CLI gave a same-name override a new ID, replay the edits from a clean source project.
- Use exact paths from `fields` or `references` in edit plans. Supported field values include floats, integers, booleans, strings, enums, and exact instance-reference names or `null`. `expected` must match the effective value.
- `apply --dry-run` checks targets and old values without cloning or saving them. Writes copy the project directory (excluding `.git` directories), preserve the project and overlay IDs, and save and reopen the copy. Use a dedicated project directory and a new output directory outside both the source and game directories. Failure leaves diagnostic staging files but does not publish the destination.
- `compose` runs `copies`, `lists`, `changes`, then `texts` in one staged write. Use `donor_instance`, `donor_field`, and `donor_index` together to copy a row from another instance. `expect_count` is the list length before each edit; field paths use indices after all list edits. Test in a disposable destination because `compose` has no `--dry-run`.
- `create` uses the installed Extension template for the build configuration and icon and creates metadata and a localization database. Set optional metadata with `--display-name`, `--description`, and `--locale`.
- `build` calls the official `BurnPlan` to create PC archives under the output's `archives` directory. Use trusted projects with standard build rules. `--preview` does not build an archive or enumerate the RGD outputs. Use `install --dry-run` to check the proposed local install path; `install` does not replace an existing archive.

Results go to stdout as JSON; progress and errors go to stderr. Exit code `0` means completed, `2` means invalid arguments, and `1` means an operation failed. Stock data loads on demand and may take several minutes. Set `AOE4_MOD_TRACE=1` to include exception stacks; the old `AOE4_TUNING_TRACE=1` still works. Run `--help` for the complete command list.

## Game Modes and SCAR

```powershell
$mode = Read-Host 'Enter the path to your saved game-mode .aoe4mod file without quotes'
& $cli scar-api Rule_AddInterval --exact
& $cli scar-api GE_ --kind constant --limit 20
& $cli scar-api Setup_GetWinConditionOptions --exact
& $cli mode-inspect $mode --match winconditions
& $cli scar-read $mode 'scar/winconditions/MyMode.scar' --start-line 1 --line-count 80
& $cli scar-validate $mode 'scar/winconditions/MyMode.scar'
```

| Command | Purpose |
| --- | --- |
| `scar-api` | Search the installed `.api` and ScarDoc HTML files for functions, constants, and their sources. The default is a case-insensitive substring; `--exact` is case-sensitive, and `*` lists the catalog. |
| `mode-inspect` | Read the saved manifest, SCAR inventory, and WinCondition descriptors. Report candidate entry scripts, LocString database/key pairs, the tuning-pack GUID, and saved lobby options. A candidate is not proof of an in-match binding. |
| `scar-read` | Read a project-relative `.scar` or `.lua` file. Lines are one-based; use `next_start_line` to continue and request at most 200 lines. |
| `scar-validate` | Call the installed `LuaParser.Validate` without executing the script. A syntax error returns exit code `0` with `valid: false`, an error message, and a line number when available. |

All four commands work in `batch`. Follow `next_offset` for `scar-api` and `mode-inspect`. Only `scar-validate` starts the Bridge, and it does not load the tuning attribute tree. An unlisted name may be a project function or undocumented Lua wrapper. Use the actual paths from `mode-inspect` rather than assuming the example layout.

See the [game-mode skill](.agents/skills/aoe4-game-mode-development/SKILL.md) for development, packaging, and in-match verification.

## Scope and Testing

The CLI supports tuning packs with one `override_instances` overlay. It inspects and validates saved game-mode projects and can build standard Extensions containing WinCondition and SCAR assets. It does not replace the WinCondition wizard, author lobby settings, or simulate matches. A successful build is not an in-match test.

- `tests/game-mode-smoke.ps1` covers API lookups, pagination, project inspection, path restrictions, and official Lua syntax diagnostics. Pass `-QueriesOnly` to run the checks that do not require the Bridge.
- `tests/smoke.ps1` checks project creation, dry runs, edits, fresh-process readback, and unchanged source files. Pass `-WithBuild` to verify preview and archive output too.
- `tests/compose-smoke.ps1` checks independent PBG IDs, preserved stock IDs, list references, new localized text, and retained stock text.

For tests against an installed game, pass `-GameDirectory` with the directory containing the deployed CLI and Content Editor. Close the editor and game before running tests that start the Bridge. The smoke tests write their projects to temporary directories.

GitHub Actions builds and runs the headless query smoke tests for pull requests and pushes to `main`. To run the same tests without an installed game:

```powershell
./build-deploy.ps1 -BuildOnly
./tests/game-mode-smoke.ps1 -GameDirectory ./artifacts/cli -QueriesOnly -UseFixture
```

Push a `vMAJOR.MINOR.PATCH` tag matching the CLI project version to publish a release. The tag build must pass the same tests before CI publishes its ZIP and checksum.
