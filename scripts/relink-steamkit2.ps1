[CmdletBinding()]
param(
    [Parameter(Mandatory)][string] $SteamKit2AssemblyPath,
    [string] $OutputDirectory = (Join-Path $PSScriptRoot '../publish/relinked-win-x64')
)
$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
$assembly = (Resolve-Path -LiteralPath $SteamKit2AssemblyPath).ProviderPath
if (-not (Test-Path -LiteralPath $assembly -PathType Leaf)) { throw 'Expected a SteamKit2.dll file.' }
$output = [IO.Path]::GetFullPath($OutputDirectory)
if ((Test-Path -LiteralPath $output) -and (Get-ChildItem -LiteralPath $output -Force)) {
    throw 'Choose an empty output directory with -OutputDirectory.'
}
Push-Location $root
try {
    $sdk = dotnet --version
    if ($LASTEXITCODE -ne 0 -or $sdk -notmatch '^10\.') { throw 'Select the .NET 10 SDK.' }
    dotnet publish FireAxe.GUI -c Release -r win-x64 --self-contained true `
        -p:PublishSingleFile=true -p:PublishReadyToRun=true `
        "-p:CustomSteamKit2AssemblyPath=$assembly" -o $output
    if ($LASTEXITCODE -ne 0) { throw 'Relink publish failed.' }
    Rename-Item -LiteralPath (Join-Path $output 'FireAxe.exe') -NewName 'FireAxeNext.exe'
    $exe = Join-Path $output 'FireAxeNext.exe'
    if (Get-ChildItem -LiteralPath $output -Recurse -File -Filter '*.pdb') {
        throw 'Unexpected PDB files in relink output.'
    }
    $help = & $exe --diagnose-routes --help | Out-String
    if ($LASTEXITCODE -ne 0 -or [string]::IsNullOrWhiteSpace($help)) { throw 'Relink smoke test failed.' }
    Write-Output "Smoke test passed: $exe (SDK $sdk)"
}
finally { Pop-Location }
