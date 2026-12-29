#requires -Version 7.0
[CmdletBinding()]
param(
    [string] $GameDirectory,
    [switch] $BuildOnly
)
$ErrorActionPreference = 'Stop'
if (!$BuildOnly) {
    if ([string]::IsNullOrWhiteSpace($GameDirectory)) {
        throw 'Pass -GameDirectory with the game installation directory, or use -BuildOnly.'
    }
    $GameDirectory = (Resolve-Path -LiteralPath $GameDirectory).ProviderPath
    foreach ($name in 'EssenceEditor.exe', 'Essence.Editor.Bridge.dll', 'Essence.Editor.Core.dll',
        'Essence.Editor.Attributes.dll', 'Essence.Editor.Localization.dll', 'Essence.Editor.Localization.Core.dll', 'Essence.Editor.Modding.dll',
        'cardinal/attrib/attributes.xml') {
        if (!(Test-Path -LiteralPath (Join-Path $GameDirectory $name) -PathType Leaf)) {
            throw "Missing installed Content Editor file: $name"
        }
    }
}
$project = Join-Path $PSScriptRoot 'src/Aoe4ModCli/Aoe4ModCli.csproj'
$output = Join-Path $PSScriptRoot 'artifacts/cli'
dotnet build $project -c Release -o $output
if ($LASTEXITCODE -ne 0) { throw "CLI build failed ($LASTEXITCODE)." }
if (!$BuildOnly) {
    foreach ($name in 'Aoe4ModCli.exe', 'Aoe4ModCli.exe.config') {
        Copy-Item -LiteralPath (Join-Path $output $name) -Destination $GameDirectory
    }
    Write-Host "Deployed $(Join-Path $GameDirectory 'Aoe4ModCli.exe')"
}
