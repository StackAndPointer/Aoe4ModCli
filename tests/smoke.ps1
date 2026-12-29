#requires -Version 7.0
[CmdletBinding()]
param(
    [string] $GameDirectory = 'E:\DATA\steam\steamapps\common\Age of Empires IV',
    [ValidateRange(60, 1800)] [int] $TimeoutSeconds = 420,
    [switch] $WithBuild
)
$ErrorActionPreference = 'Stop'
$exe = (Resolve-Path -LiteralPath (Join-Path $GameDirectory 'Aoe4ModCli.exe')).ProviderPath
$work = Join-Path $env:TEMP "aoe4-tuning-smoke-$([Guid]::NewGuid().ToString('N'))"
New-Item -Path $work -ItemType Directory | Out-Null
$example = Join-Path $PSScriptRoot '../examples/spearman.json'
$plan = Join-Path $work 'plan.json'
$instance = 'weapon\races\common\melee\weapon_spearman_1'
$field = 'weapon_bag\damage\max'
$villager = 'ebps\races\chinese\units\unit_villager_1_chi'
$villagerField = 'extensions\cost_ext[0]\time_cost\cost\food'
$villagerSquad = 'sbps\races\chinese\unit_villager_1_chi'
$townCenter = 'ebps\races\chinese\buildings\building_town_center_chi\building_town_center_chi'
$changes = (Get-Content -Raw -LiteralPath $example | ConvertFrom-Json).changes + @(
    @{ instance = $villager; field = $villagerField; expected = 50; value = 45 }
)
@{ changes = $changes } | ConvertTo-Json -Depth 6 | Set-Content -LiteralPath $plan -Encoding utf8NoBOM

function Assert-NoEditor {
    if (Get-Process -Name EssenceEditor,RelicCardinal -ErrorAction SilentlyContinue) {
        throw 'Close the game and Content Editor before running the no-window smoke test.'
    }
}
function Invoke-Tuning([string[]] $CliArguments) {
    Assert-NoEditor
    $info = [Diagnostics.ProcessStartInfo]::new($exe)
    $info.UseShellExecute = $false
    $info.CreateNoWindow = $true
    $info.RedirectStandardOutput = $true
    $info.RedirectStandardError = $true
    $info.StandardOutputEncoding = [Text.Encoding]::UTF8
    foreach ($arg in $CliArguments) { $info.ArgumentList.Add($arg) }
    $process = [Diagnostics.Process]::Start($info)
    try {
        $stdout = $process.StandardOutput.ReadToEndAsync()
        $stderr = $process.StandardError.ReadToEndAsync()
        $deadline = [DateTime]::UtcNow.AddSeconds($TimeoutSeconds)
        while (!$process.WaitForExit(500)) {
            Assert-NoEditor
            $process.Refresh()
            if ($process.MainWindowHandle -ne [IntPtr]::Zero) { throw 'CLI opened a window.' }
            if ([DateTime]::UtcNow -gt $deadline) { throw "CLI timed out: $($CliArguments[0])" }
        }
        Assert-NoEditor
        $diagnostics = $stderr.GetAwaiter().GetResult()
        if ($process.ExitCode -ne 0) { throw "CLI failed ($($process.ExitCode)): $diagnostics" }
        $output = $stdout.GetAwaiter().GetResult()
        if ($CliArguments[0] -ceq 'batch') {
            $output -split '\r?\n' | Where-Object { $_ } | ConvertFrom-Json
        } else {
            $output | ConvertFrom-Json
        }
    } finally {
        if (!$process.HasExited) {
            $process.Kill()
            $process.WaitForExit()
        }
        $process.Dispose()
    }
}
function Snapshot([string] $Directory) {
    @(Get-ChildItem -LiteralPath $Directory -File -Recurse | Sort-Object FullName |
        ForEach-Object { "$($_.FullName):$((Get-FileHash -LiteralPath $_.FullName).Hash)" }) -join "`n"
}

Write-Host "Smoke workspace: $work"
$source = Join-Path $work 'source'
$destination = Join-Path $work 'edited'
$created = Invoke-Tuning @('create', $source, 'tuning_smoke')
foreach ($asset in 'assets/_default.burnproj', 'assets/mod.rdo', 'assets/mod.png', 'assets/locdb/tuning_smoke.locdb') {
    if (!(Test-Path -LiteralPath (Join-Path $source $asset) -PathType Leaf)) {
        throw "Missing generated asset: $asset"
    }
}
$before = Snapshot $source
$dryRun = Invoke-Tuning @('apply', $created.project, $plan, '--dry-run')
if (!$dryRun.dry_run -or $dryRun.changes[0].before -ne 7 -or $dryRun.changes[1].before -ne 50 -or
    (Snapshot $source) -cne $before) {
    throw 'Dry run did not preserve the source.'
}
$applied = Invoke-Tuning @('apply', $created.project, $plan, '--out', $destination)
if ($applied.dry_run -or @($applied.changes | Where-Object changed).Count -ne 2 -or (Snapshot $source) -cne $before) {
    throw 'Apply failed or changed the source.'
}
$readBatch = Join-Path $work 'readback.json'
@{ commands = @(
    @('fields', $instance, $applied.project, '--match', $field),
    @('fields', $villager, $applied.project, '--match', 'time_cost'),
    @('references', $townCenter),
    @('referrers', $villagerSquad, '--scope', $townCenter)
) } | ConvertTo-Json -Depth 6 | Set-Content -LiteralPath $readBatch -Encoding utf8NoBOM
$rows = @(Invoke-Tuning @('batch', $readBatch))
if ($rows.Count -ne 4) { throw 'Fresh-process batch did not return all four results.' }
$read = $rows[0].result
$actual = @($read.fields | Where-Object field -CEQ $field)
if ($read.source -cne 'mod' -or $actual.Count -ne 1 -or $actual[0].value -ne 9.5) {
    throw 'Fresh-process readback did not find the persisted override.'
}
$readVillager = $rows[1].result
$food = @($readVillager.fields | Where-Object field -CEQ $villagerField)
if ($readVillager.source -cne 'mod' -or $food.Count -ne 1 -or $food[0].value -ne 45) {
    throw 'Fresh-process readback did not find the inherited villager cost override.'
}
if ($villagerSquad -cnotin $rows[2].result.references.target -or
    $null -cnotin $rows[2].result.references.target -or
    $townCenter -cnotin $rows[3].result.matches.instance) {
    throw 'Forward/reverse reference queries did not handle both resolved and empty references.'
}
Write-Host 'Passed: direct and inherited fields, fresh-process readback, forward/reverse references, source unchanged, no editor process/window.'
if ($WithBuild) {
    $editedBefore = Snapshot $destination
    $preview = Invoke-Tuning @('build', $applied.project, '--preview')
    $sources = $preview.outputs.PSObject.Properties.Value
    if (!$preview.preview -or $preview.includes_attribute_outputs -or
        'info:mod.bin' -cnotin $sources -or 'locale:en-US\en-US.ucs' -cnotin $sources) {
        throw 'Official preview did not report the expected metadata and localization.'
    }
    $build = Invoke-Tuning @('build', $applied.project, '--out', (Join-Path $work 'archive'))
    if ($build.archives.Count -ne 1 -or $build.archives[0].bytes -le 0 -or
        !(Test-Path -LiteralPath $build.archives[0].path -PathType Leaf) -or
        (Snapshot $destination) -cne $editedBefore) {
        throw 'Official build produced no archive or changed the input.'
    }
    Write-Host "Passed: official preview and archive build, source unchanged, no editor process/window: $($build.archives[0].path)"
}
