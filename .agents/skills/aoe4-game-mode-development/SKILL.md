---
name: aoe4-game-mode-development
description: Develop and verify Age of Empires IV game modes with Aoe4ModCli. Use for installed SCAR or Lua API lookup, WinCondition and lobby option inspection, game lifecycle rules, script syntax checking, and packaging existing Extension game modes.
---

# Age of Empires IV Game Mode Development

Use PowerShell 7, the installed game data, and `Aoe4ModCli.exe` deployed beside the Content Editor. This skill requires no companion scripts, editor window, or MCP. For map development, install [StackAndPointer/AoE4MapCLI](https://github.com/StackAndPointer/AoE4MapCLI) separately; terrain, markers, and scenario placement are outside this tool's scope.

## Inspect the Project and Installed APIs

1. Run `mode-inspect <project.aoe4mod>` for the asset root, project ID, WinCondition, `scar_win_condition_file`, `tuning_mod_guid`, and lobby option objects. Check `script_candidates`: the entry may be under `scar/` or `scar/winconditions/`. A candidate is not proof that the engine loads it. Treat the option listing as incomplete when `options_truncated` is true.
2. Read the saved entry and its dependencies with `scar-read <project.aoe4mod> <asset-relative-path>` and continue at `next_start_line`. Unsaved editor buffers are not included.
3. Use `scar-api <name> --exact` to check case, signatures, and sources. Use `--kind constant` for names such as `GE_` events. The `.api` files serve code completion; ScarDoc HTML also records wrappers such as `Rule_AddInterval`. If the installed catalog has no hit, look for working usage in the project or shipped examples instead of guessing arguments or callback behavior.

Batch related queries and keep the request, results, and diagnostics together under the Git-ignored `artifacts/queries/` directory. Record the game build, CLI binary hash, and project snapshot. Refresh affected results after a project or game update.

```powershell
# $cli is the deployed EXE; $project is the absolute path to the .aoe4mod.
$run = Join-Path $PWD "artifacts/queries/mode-$(Get-Date -Format 'yyyyMMdd-HHmmss-fff')"
$null = New-Item -ItemType Directory -Path $run
$commands = @(
    @('mode-inspect', $project),
    @('scar-api', 'Setup_GetWinConditionOptions', '--exact'),
    @('scar-api', 'Rule_AddGlobalEvent', '--exact'),
    @('scar-api', 'GE_ConstructionComplete', '--exact', '--kind', 'constant')
)
$request = Join-Path $run 'commands.json'
$results = Join-Path $run 'results.jsonl'
@{commands=$commands} | ConvertTo-Json -Depth 5 |
    Set-Content -LiteralPath $request -Encoding utf8NoBOM
& $cli batch $request 1> $results 2> (Join-Path $run 'editor.log')
if ($LASTEXITCODE -ne 0) { throw 'Query failed. Check editor.log; do not use partial results.' }
$rows = @(Get-Content -LiteralPath $results | ConvertFrom-Json)
if ($rows.Count -ne $commands.Count) { throw 'Incomplete query results.' }
for ($i = 0; $i -lt $rows.Count; $i++) {
    if ($rows[$i].index -ne $i -or $rows[$i].command -cne $commands[$i][0]) { throw 'Results do not match the request order.' }
}
```

Follow `next_offset` for `mode-inspect` and `scar-api`. Batch exact lookups to reuse the ScarDoc catalog within one process. Saved query results are snapshots, not cached editor objects.

## Develop and Verify

- Make an isolated copy of a working mode or an Extension created with the official WinCondition wizard. `create` makes a basic Extension without a WinCondition. Follow the installed template: the blank template uses `winconditions\<name>` in `m_scarWinConditionFile` and `assets/scar/winconditions/<name>.scar` on disk. Other templates may place the entry under `scar/`. Inspect consumers before changing mode names or descriptions that may share localization keys with `mod.rdo`. The CLI cannot edit these bindings or lobby options.
- Prefix lifecycle callbacks with the actual registered module name. Check `_OnGameSetup`, `_PreInit`, `_OnInit`, `_Start`, and end callbacks against the template. Use `import` for modules. Pair registration with cleanup and avoid duplicate rules on reload, save restoration, or repeated initialization.
- Separate lobby settings from match-state changes. Pass an empty table and the verified section and item keys to `Setup_GetWinConditionOptions` according to its installed signature, then read the structure for that option type. Compare the selected enum value with known choices. Do not assume the default is the host's selection or that all option types share one representation.
- When reusing the standard mode, verify its lobby keys and defaults against the installed WinCondition. The standard script unloads victory modules based on booleans only when the victory section exists; omitting the section does not switch off Regicide by default. Special FFA rules have separate branches. For engine-backed options such as starting age and resources, check the actual units, age, and resources in a fresh match.
- Look up `Rule_AddOneShot`, `Rule_AddInterval`, and `Rule_AddGlobalEvent` for delayed, periodic, and event-driven work. Confirm the event name, scope, and `context` in a working script; do not invent names such as `GE_ConstructionComplete` from a description. Keep resource, unit, and victory changes deterministic across clients. Use `Game_GetLocalPlayer` only for local presentation. Integrate victory and cleanup with the mode's end flow.
- Pass a uniquely named global callback to rule registration such as `Rule_AddEntityEvent`, not an anonymous function or local closure. Use a global forwarding callback for private state, and unregister it with the same callback. A failure can surface on the first dispatch. Diagnose it from the installed script's reported line and stack rather than the player's last action.
- To show a dynamic cap, use `ConquestObjectiveTemplate` with `COUNTER_CountUpTo`, `Obj_SetCounterCount`, and `Obj_SetCounterMax`. Reuse settled counts, update only when they change, and clamp progress separately without clipping the displayed count or dividing by zero. Clean up with `Obj_Delete`. Mock tests can verify arguments; test actual `0 / 0` and over-cap rendering in a match.
- Construct calculated `ScarPosition` values with `World_Pos(x,y,z)`, not plain Lua tables. Use that type for the position passed to `Entity_CalculatePassableSpawnPosition` and for the spawn point and facing of `Squad_CreateAndSpawnToward`. Make mocks reject plain tables and exercise the spawn paths after research and conversion.
- Do not infer weapon-modifier isolation from a successful call or from mocks that key handles by weapon and entity. Prefer a once-only native additive technology for a fixed damage bonus. For a scripted modifier, test actual health lost per strike with one unit and then with many copies, with overlapping bonuses active. Watch for increases after repeated ticks, regrouping, or age transitions. Remove the script's damage path if scope or stacking cannot be confirmed.
- Run `scar-validate` separately on the entry and each new dependency. Require `valid: true` for each result. The parser does not execute scripts, follow `import`, or check runtime APIs, event payloads, embedded UI, or multiplayer synchronization.
- Build a trusted, saved copy of a standard Extension with `build <project.aoe4mod> --out <new-directory>`. Inspect the WinCondition `.bin`, entry `.scar`, and localization in the `.sga`. Keep an empty `PathOverride` empty: a newline inserted by an XML formatter becomes a path value. Neither `--preview` nor archive discovery proves the mode ran.
- Test in a fresh match. Confirm the mode is visible, selected, and initialized. Check default and alternative option values, eligible and ineligible players, rule cleanup, and victory. Report file and reference checks, syntax, archive verification, and match results separately.

## Modes with a Companion Tuning Pack

1. Package the mode and tuning pack separately with distinct GUIDs, display names, and install directories. When splitting a combined pack, keep the tuning overlay GUID and localization so existing attribute references survive. Give the mode's own localization and archive a new GUID, and point WinCondition `m_tuningModGUID` at the companion pack. Audit the mode descriptor and SCAR separately from the attribute payload; the presence of both payloads in one archive does not prove both load.
2. In one new match block in `warnings.log`, check the two `GAME -- Mod Pack` entries (`WinConditionExtensionPackPart` and `TuningExtensionPackPart`), IDs, versions, faction, and active `Tuning Variant`. A successful `LoadWinCondition` and custom starting units prove only the descriptor and tuning payload, not SCAR execution. Retail builds may omit `print`; verify a script-only action or counter. Fix a missing lobby selection or binding before changing stock units.
3. Filter eligible players before looking up custom blueprints. Check essential entities and squads with `EBP_Exists` and `SBP_Exists`; when missing, report the problem and skip dependent rules and state changes. `BP_Get*Blueprint` can pause SCAR on a missing name, so checking its return for `nil` is not sufficient. For `FATAL SCAR ERROR: Cannot find`, locate the line in the **installed archive** from the log stack. Even when both packs are selected, custom upgrades and weapons may need the exact `tuning-pack-GUID:short-name` from the consumer's `$PBGNAME`, not the mode GUID or a bare stock-style name.
4. Do not assume every blueprint type has `*_Exists`. Follow the zero-based example in shipped `scar/ai/combat_fitness_util.scar`: use `BP_GetPropertyBagGroupCount` and `BP_GetPropertyBagGroupPathName` to enumerate the type once, confirm the registration by full path or owner and short name, then call the typed getter. Disable only the affected feature for a missing optional asset. Audit the type, path, and references in the archive. Test a missing companion, a version mismatch, and normal initialization with mocks that reject unregistered names and bare custom short names.
5. For a garrison trigger, read the target building with `Entity_GetSquadsHeld`. Reuse a temporary SGroup, clear it before each read, and destroy it during cleanup. Held squads may be absent from ordinary player enumeration; deduplicate by squad ID when combining counts. Make initialization, rule attachment, and accepted or refused orders observable. Local counters and floating text report simulation results, never decide them.
6. For age checks, follow `scar/gameplay/currentageui.scar` in the installed `cardinal/archives/Data.sga`: check `Player_HasUpgrade` from `imperial_age` down through `castle_age` and `feudal_age`, and share that mapping across modules. Do not mock an age API that the game does not provide.
7. Pass the `Player` object as the second argument to `EBP_PopulationCost`. The installed docs label it `PlayerID`, but the retail runtime rejects the number returned by `Player_GetID`; mocks should reject it too.
8. When native research charges for a repeatable order, audit the active variant's price, queue time, and completion marker in the archive. Queue time is per building, not a shared cooldown. Consume each marker once, do not charge again on success, and refund only rejected orders that were paid for. Test simultaneous completion, repeat ordering, insufficient funds before queuing, and refunds when the cap is reached.
9. For several garrison conversions on one producer, share one queue for occupancy, resource reservations, and caps. An order checks only resources it consumes; reservations must not block a free order. Recheck squad ownership, actual host building, required landmark, and the target's additional population before completion. Spawn first, then remove the source and charge; roll back the spawn if removal fails. Mock zero balances, cancellation, landmark loss, population pressure, and competing orders for the last slot.
10. For recurring income, reuse the simulation snapshot of owned, completed, surviving buildings. Use `World_GetGameTime` per player and source. If buildings of one type do not stack, track presence by type and clear the timer on loss of the last one. Do not back-pay on rebuilding. Route recurring income and one-off rewards through the same accounting function so balance, lifetime total, tiers, and HUD agree. Test foundations, destruction, rebuilding, duplicates, and tier crossings.
11. For a single-slot order, confirm the occupant and owner, unload, and confirm it is out before removing it. Removing the occupant while held can leave the slot stuck. Do not use unload-all indiscriminately on a multi-slot building. Test two consecutive orders in the same building. For a dynamic cap, audit both acquisitions and actions that shrink its basis; recalculate before settling.
