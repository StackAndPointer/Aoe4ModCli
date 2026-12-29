#requires -Version 7.0
[CmdletBinding()]
param(
    [Parameter(Mandatory)]
    [ValidatePattern('^v[0-9]+\.[0-9]+\.[0-9]+$')]
    [string] $Tag,
    [string] $OutputDirectory
)

$ErrorActionPreference = 'Stop'
$root = (Resolve-Path -LiteralPath (Join-Path $PSScriptRoot '../..')).ProviderPath
if (!$OutputDirectory) { $OutputDirectory = Join-Path $root 'artifacts/release' }
$entries = [ordered]@{
    'Aoe4ModCli.exe' = 'artifacts/cli/Aoe4ModCli.exe'
    'Aoe4ModCli.exe.config' = 'artifacts/cli/Aoe4ModCli.exe.config'
    'README.md' = 'README.md'
    'examples/spearman.json' = 'examples/spearman.json'
    '.agents/skills/aoe4-game-mode-development/SKILL.md' = '.agents/skills/aoe4-game-mode-development/SKILL.md'
    '.agents/skills/aoe4-tuning-pack-development/SKILL.md' = '.agents/skills/aoe4-tuning-pack-development/SKILL.md'
}
foreach ($name in @($entries.Keys)) {
    $entries[$name] = (Resolve-Path -LiteralPath (Join-Path $root $entries[$name])).ProviderPath
}
$version = [Diagnostics.FileVersionInfo]::GetVersionInfo($entries['Aoe4ModCli.exe']).FileVersion
if ($Tag -cne ('v' + ([version]$version).ToString(3))) {
    throw "Tag $Tag does not match the built CLI file version $version."
}

$output = New-Item -ItemType Directory -Path $OutputDirectory -Force
$name = "Aoe4ModCli-$Tag-win-x64.zip"
$zip = Join-Path $output.FullName $name
if (Test-Path -LiteralPath $zip) { throw "Release archive already exists: $zip" }
$archive = [IO.Compression.ZipFile]::Open($zip, [IO.Compression.ZipArchiveMode]::Create)
try {
    foreach ($entry in $entries.GetEnumerator()) {
        $null = [IO.Compression.ZipFileExtensions]::CreateEntryFromFile(
            $archive, $entry.Value, $entry.Key, [IO.Compression.CompressionLevel]::Optimal)
    }
}
finally { $archive.Dispose() }
$hash = (Get-FileHash -LiteralPath $zip -Algorithm SHA256).Hash.ToLowerInvariant()
"$hash  $name" | Set-Content -LiteralPath "$zip.sha256" -Encoding ascii -NoNewline
Add-Content -LiteralPath "$zip.sha256" -Value "`n" -Encoding ascii -NoNewline
Write-Host "Packaged $zip"
