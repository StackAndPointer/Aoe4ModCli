#requires -Version 7.0
[CmdletBinding()]
param(
    [string] $GameDirectory = 'E:\DATA\steam\steamapps\common\Age of Empires IV',
    [switch] $QueriesOnly,
    [switch] $UseFixture
)

$ErrorActionPreference = 'Stop'
if ($UseFixture -and !$QueriesOnly) { throw '-UseFixture requires -QueriesOnly.' }
$cli = (Resolve-Path -LiteralPath (Join-Path $GameDirectory 'Aoe4ModCli.exe')).ProviderPath
$work = Join-Path $env:TEMP "aoe4-mode-smoke-$([guid]::NewGuid().ToString('N'))"
if ($UseFixture) {
    $bin = Join-Path $work 'bin'
    $null = New-Item -ItemType Directory -Path $bin
    Copy-Item -LiteralPath $cli, "$cli.config" -Destination $bin
    Copy-Item -LiteralPath (Join-Path $PSScriptRoot 'fixtures/scardocs') -Destination $bin -Recurse
    $cli = Join-Path $bin 'Aoe4ModCli.exe'
}
$assets = Join-Path $work 'data'
$manifest = Join-Path $work 'Mode.aoe4mod'
$descriptor = Join-Path $assets 'scar/winconditions/mode.rdo'
$commands = Join-Path $work 'commands.json'
$plan = Join-Path $work 'plan.json'
$id = '56f52ba6-0287-4170-8a72-ecb693de6a09'
$null = New-Item -ItemType Directory -Path (Split-Path $descriptor)
@"
<Mod xmlns="http://schemas.datacontract.org/2004/07/Essence.Editor.Modding">
  <DataGenericPath>data</DataGenericPath><ID>$id</ID><Type>Extension</Type>
</Mod>
"@ | Set-Content -LiteralPath $manifest -Encoding utf8NoBOM
@'
<DataWarehouse>
  <DataObject Type="WinCondition" Id="1">
    <DataProperty Name="m_name" Value="smoke_mode" />
    <DataProperty Name="m_scarWinConditionFile" Value="mode" />
    <DataProperty Name="m_optionsUIDescriptor" Type="Object">
      <DataObject Type="WinCondition::OptionsUIDescriptor" Id="2" OwnerId="1">
        <DataProperty Name="m_optionSections" Type="Object">
          <DataObject Type="WinCondition::OptionSectionUIDescriptor" Id="3" OwnerId="2">
            <DataProperty Name="m_key" Value="economy" />
          </DataObject>
        </DataProperty>
      </DataObject>
    </DataProperty>
  </DataObject>
</DataWarehouse>
'@ | Set-Content -LiteralPath $descriptor -Encoding utf8NoBOM
$good = 'scar/winconditions/mode.scar'
$bad = 'scar/invalid.lua'
@('local v = 1', 'error("must not execute")', 'return v') |
    Set-Content -LiteralPath (Join-Path $assets $good) -Encoding utf8NoBOM
@('local v = 1', 'local =') | Set-Content -LiteralPath (Join-Path $assets $bad) -Encoding utf8NoBOM

function Invoke-Cli([string[]] $Words, [int] $ExitCode = 0, [switch] $NoHost) {
    $log = Join-Path $work ('cli-' + $Words[0] + '.log')
    $output = @(& $cli @Words 2> $log)
    if ($LASTEXITCODE -ne $ExitCode) { throw "$($Words -join ' ') failed: $(Get-Content -Raw -LiteralPath $log)" }
    if ($NoHost -and (Get-Item -LiteralPath $log).Length -ne 0) {
        throw "Unexpected stderr from read-only query: $log"
    }
    foreach ($line in $output) { $line | ConvertFrom-Json }
}
function Check([bool] $Passed, [string] $Name) {
    if (!$Passed) { throw "$Name failed. Workspace: $work" }
    Write-Host "Passed: $Name"
}
function Snapshot {
    (Get-ChildItem -LiteralPath $assets -Recurse -File | Sort-Object FullName |
        Get-FileHash | ForEach-Object Hash) -join '|'
}
$before = Snapshot

@{ commands = @(
    @('scar-api', 'Rule_AddInterval', '--exact', '--kind', 'function'),
    @('scar-api', 'Setup_GetWinConditionOptions', '--exact'),
    @('scar-api', 'GE_ConstructionComplete', '--exact', '--kind', 'constant'),
    @('scar-api', 'rule_add', '--limit', '1'),
    @('scar-api', 'rule_add', '--offset', '1', '--limit', '1'),
    @('scar-api', 'rule_addinterval', '--exact'),
    @('mode-inspect', $manifest, '--match', 'winconditions', '--limit', '1'),
    @('mode-inspect', $manifest, '--match', 'winconditions', '--offset', '1', '--limit', '1'),
    @('scar-read', $manifest, $good, '--start-line', '2', '--line-count', '1')
) } | ConvertTo-Json -Depth 6 | Set-Content -LiteralPath $commands -Encoding utf8NoBOM
$rows = @(Invoke-Cli @('batch', $commands) -NoHost)
Check ($rows.Count -eq 9 -and (($rows.index -join ',') -ceq '0,1,2,3,4,5,6,7,8')) 'ordered no-host batch'
$resolvedManifest = $rows[8].result.project
Check ($rows[0].result.results[0].documentation[0].source -like '*function_list.htm#Rule_AddInterval') 'Lua wrapper from HTML'
Check (@($rows[1].result.results[0].documentation.source -like '*.api').Count -ge 1) 'engine signature from completion database'
Check ($rows[2].result.results[0].kind -ceq 'constant') 'event constant from completion database'
Check ($rows[3].result.next_offset -eq 1 -and $rows[3].result.results[0].name -cne $rows[4].result.results[0].name) 'stable API pagination'
Check ($rows[5].result.total -eq 0) 'case-sensitive exact lookup'
Check ($rows[6].result.mod_id -ceq $id -and $rows[6].result.next_offset -eq 1) 'manifest root and inventory pagination'
$paged = @($rows[6].result.entries[0], $rows[7].result.entries[0])
Check (($paged.kind -join ',') -ceq 'rdo,script') 'stable project pagination'
$mode = ($paged | Where-Object kind -CEQ 'rdo').win_conditions[0]
Check ($mode.scar_win_condition_file -ceq 'mode' -and @($mode.script_candidates | Where-Object exists).path -ceq $good) 'WinCondition script binding candidate'
Check ($mode.option_objects[1].fields[0].value -ceq 'economy') 'saved option fields'
Check ($rows[8].result.lines[0].text -ceq 'error("must not execute")' -and $rows[8].result.next_start_line -eq 3) 'script line range'
$null = Invoke-Cli @('scar-read', $manifest, '../bogus.scar') -ExitCode 2
$null = Invoke-Cli @('scar-read', $manifest, 'C:\bogus.scar') -ExitCode 2
$null = Invoke-Cli @('scar-read', $manifest, 'scar/winconditions/mode.rdo') -ExitCode 2
Write-Host 'Passed: traversal, absolute paths and non-script files rejected'

$relativeBatch = @{
    commands = @(
        @('scar-read', 'Mode.aoe4mod', $good),
        @('scar-read', 'Mode.aoe4mod', '../bogus.scar'),
        @('scar-read', 'Mode.aoe4mod', $good)
    )
}
$relativeBatch | ConvertTo-Json -Depth 6 | Set-Content -LiteralPath $commands -Encoding utf8NoBOM
Push-Location $work
try { $partial = @(Invoke-Cli @('batch', 'commands.json') -ExitCode 2) }
finally { Pop-Location }
Check ($partial.Count -eq 1 -and $partial[0].index -eq 0 -and $partial[0].result.project -ceq $resolvedManifest) `
    'caller-relative paths and completed rows retained after a batch row fails'

$relativeBatch.commands[1] = @('batch', 'other.json')
$relativeBatch | ConvertTo-Json -Depth 6 | Set-Content -LiteralPath $commands -Encoding utf8NoBOM
$nested = @(Invoke-Cli @('batch', $commands) -ExitCode 2)
Check ($nested.Count -eq 0) 'nested batch rejected before executing any row'

Set-Content -LiteralPath $plan -Value '{"changes":[' -Encoding utf8NoBOM
$null = Invoke-Cli @('apply', $manifest, $plan, '--dry-run') -ExitCode 2
$diagnostics = Get-Content -Raw -LiteralPath (Join-Path $work 'cli-apply.log')
Check ($diagnostics -like '*Invalid JSON in Edit plan*' -and $diagnostics -notlike '*load assemblies*') `
    'malformed edit plan rejected without the Bridge'

@{ lists = @(@{ instance = 'upgrade/smoke'; field = 'example'; expect_count = 1; donor_instance = 'upgrade/donor' }) } |
    ConvertTo-Json -Depth 6 | Set-Content -LiteralPath $plan -Encoding utf8NoBOM
$output = Join-Path $work 'invalid-composition'
$null = Invoke-Cli @('compose', $manifest, $plan, '--out', $output) -ExitCode 2
$diagnostics = Get-Content -Raw -LiteralPath (Join-Path $work 'cli-compose.log')
Check ($diagnostics -like '*A donor requires donor_instance, donor_field and donor_index*' -and
    $diagnostics -notlike '*load assemblies*' -and !(Test-Path -LiteralPath $output)) `
    'invalid composition rejected before starting the Bridge or staging a write'

if ($QueriesOnly) {
    Check ((Snapshot) -ceq $before) 'source assets unchanged'
    Write-Host "Game mode queries passed: $work"
    # Expected-failure cases leave a nonzero native exit code in the caller.
    exit 0
}

@{ commands = @(
    @('scar-validate', $manifest, $good),
    @('scar-validate', 'Mode.aoe4mod', $bad),
    @('scar-read', 'Mode.aoe4mod', $good)
) } | ConvertTo-Json -Depth 6 | Set-Content -LiteralPath $commands -Encoding utf8NoBOM
Push-Location $work
try { $syntax = @(Invoke-Cli @('batch', $commands)) }
finally { Pop-Location }
Check ($syntax.Count -eq 3 -and $syntax[0].result.valid -and !$syntax[1].result.valid -and
    $syntax[1].result.line -eq 2 -and $syntax[1].result.error) 'official parser diagnostics without execution'
Check ($syntax[2].result.project -ceq $resolvedManifest) 'caller-relative paths after Bridge startup'
Check ((Snapshot) -ceq $before) 'source assets unchanged'
Write-Host "Game mode smoke passed: $work"
