#requires -Version 7.0
[CmdletBinding()]
param(
    [string] $GameDirectory = 'E:\DATA\steam\steamapps\common\Age of Empires IV'
)
$ErrorActionPreference = 'Stop'
$cli = (Resolve-Path -LiteralPath (Join-Path $GameDirectory 'Aoe4ModCli.exe')).ProviderPath
$work = Join-Path $env:TEMP "aoe4-tuning-compose-$([Guid]::NewGuid().ToString('N'))"
New-Item -Path $work -ItemType Directory | Out-Null
$source = Join-Path $work 'source'
$destination = Join-Path $work 'edited'
$project = Join-Path $source 'compose_smoke.aoe4mod'
$edited = Join-Path $destination 'compose_smoke.aoe4mod'
$planPath = Join-Path $work 'composition.json'
$request = Join-Path $work 'commands.json'
$results = Join-Path $work 'results.jsonl'
$diagnostics = Join-Path $work 'editor.log'
$stockBuilding = 'ebps\races\chinese\buildings\building_unit_ranged_chi\building_unit_ranged_control_chi'
$stockUpgrade = 'upgrade\races\chinese\research\upgrade_gunpowder_damage_chi'
$building = 'ebps\races\chinese\buildings\building_compose_smoke_chi'
$upgrade = 'upgrade\races\chinese\research\upgrade_compose_smoke_chi'
$stockUnit = 'ebps\races\chinese\units\unit_repeater_crossbowman_4_chi'
$unit = 'ebps\races\chinese\units\unit_compose_smoke_chi'
$unitTypes = 'extensions\type_ext[0]\unit_type_list'
$newType = "$unitTypes\unit_type[12]"
$name = 'upgrade_bag\ui_info\screen_name'
$buildingName = 'extensions\ui_ext[0]\screen_name'
$standard = 'extensions\upgrade_ext[0]\standard_upgrades'
$guard = 'upgrade_bag\requirements\required_player_upgrade[1]\upgrade_name'
$title = '试验科技'

@{
    copies = @(@{ source=$stockBuilding; instance=$building }, @{ source=$stockUpgrade; instance=$upgrade },
        @{ source=$stockUnit; instance=$unit })
    lists = @(
        @{ instance=$building; field=$standard; expect_count=6; reference=$upgrade },
        @{ instance=$building; field=$standard; expect_count=7; remove_index=5 },
        @{ instance=$stockBuilding; field=$standard; expect_count=6;
            donor_instance=$building; donor_field=$standard; donor_index=5 }
        @{ instance=$unit; field=$unitTypes; expect_count=12 }
    )
    changes = @(@{ instance=$upgrade; field=$guard; expected=$stockUpgrade; value=$upgrade },
        @{ instance=$unit; field=$newType; expected=$null; value='sp_intel' })
    texts = @(@{ instance=$upgrade; field=$name; text=$title })
} | ConvertTo-Json -Depth 8 | Set-Content -LiteralPath $planPath -Encoding utf8NoBOM
@{ commands = @(
    @('create', $source, 'compose_smoke', '--locale', 'zh-cn'),
    @('describe', $stockBuilding),
    @('describe', $stockUpgrade),
    @('texts', $stockBuilding, '--match', $buildingName),
    @('compose', $project, $planPath, '--out', $destination),
    @('describe', $building, $edited),
    @('describe', $upgrade, $edited),
    @('references', $building, $edited, '--match', $standard),
    @('references', $upgrade, $edited, '--match', $guard),
    @('texts', $building, $edited, '--match', $buildingName),
    @('texts', $upgrade, $edited, '--match', $name),
    @('describe', $stockBuilding, $edited),
    @('references', $stockBuilding, $edited, '--match', $standard),
    @('fields', $unit, $edited, '--match', $newType),
    @('inspect', $project)
) } | ConvertTo-Json -Depth 8 | Set-Content -LiteralPath $request -Encoding utf8NoBOM

Write-Host "Composition workspace: $work"
if (Get-Process -Name EssenceEditor,RelicCardinal -ErrorAction SilentlyContinue) {
    throw 'Close the game and Content Editor before running the smoke test.'
}
& $cli batch $request 1> $results 2> $diagnostics
if ($LASTEXITCODE -ne 0) { throw "CLI failed ($LASTEXITCODE): $diagnostics" }
$rows = @(Get-Content -LiteralPath $results | ConvertFrom-Json)
if ($rows.Count -ne 15) { throw "Incomplete readback: $results" }
if (@(Select-String -LiteralPath $diagnostics -SimpleMatch '[aoe4mod] load tuning overlay').Count -ne 5) {
    throw "The batch did not reuse the consecutive same-project queries: $diagnostics"
}
$r = @($rows.result)
if ($r[4].change.texts -ne 1 -or $r[4].change.list_edits -ne 4 -or $r[14].instances -ne 0) {
    throw 'Composition did not publish the expected edits or changed the source.'
}
$enumChange = @($r[4].change.changes | Where-Object field -CEQ $newType)
$enumReadback = @($r[13].fields | Where-Object field -CEQ $newType)
if ($enumChange.Count -ne 1 -or $null -ne $enumChange[0].before -or
    $enumReadback.Count -ne 1 -or $enumReadback[0].value -cne 'sp_intel') {
    throw 'Initializing an empty enum in a new list row did not persist.'
}
foreach ($manifest in @($project, $edited)) {
    $mod = [xml](Get-Content -Raw -LiteralPath $manifest)
    $overlay = [xml](Get-Content -Raw -LiteralPath (Join-Path (Split-Path -Parent $manifest) 'assets/attrib/compose_smoke.xml'))
    $id = [Guid]$mod.DocumentElement.SelectSingleNode("*[local-name()='ID']").InnerText
    if ($id -eq [Guid]::Empty -or $id -ne [Guid]$overlay.DocumentElement.GetAttribute('guid')) {
        throw "Tuning overlay GUID differs from the mod manifest ID: $manifest"
    }
}
$ids = @($r[1].pbg_id, $r[2].pbg_id, $r[5].pbg_id, $r[6].pbg_id)
if ($null -in $ids -or @($ids | Sort-Object -Unique).Count -ne $ids.Count) {
    throw "Expected distinct PBG IDs: $ids"
}
if ($r[11].source -cne 'mod' -or $r[11].pbg_id -ne $r[1].pbg_id -or
    $r[12].references.Count -ne 7 -or $r[12].references[-1].target -cne $upgrade) {
    throw 'Same-name override did not preserve the stock PBG ID or the row copied from another instance.'
}
$roster = @($r[7].references)
if ($roster.Count -ne 6 -or $roster[5].target -cne $upgrade -or $stockUpgrade -cin $roster.target -or
    $r[8].references[0].target -cne $upgrade) { throw 'Research references did not persist.' }
$stockText = $r[3].texts | Where-Object field -CEQ $buildingName
$copyText = $r[9].texts | Where-Object field -CEQ $buildingName
$localText = $r[10].texts | Where-Object field -CEQ $name
if (!$stockText.key -or $stockText.key -ne $copyText.key -or $stockText.database -cne $copyText.database -or
    !$localText.key -or [Guid]$localText.database -eq [Guid]::Empty -or $localText.text -cne $title) {
    throw 'Stock or mod-owned text binding did not persist.'
}
Write-Host 'Passed: independent and stock PBG IDs, research lists, self-reference, localization and newly initialized enum persist; source unchanged.'
