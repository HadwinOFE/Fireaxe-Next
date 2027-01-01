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

    $invalid = Start-Process -FilePath $exe -ArgumentList '--test-steam-anonymous --invalid' -WindowStyle Hidden -Wait -PassThru
    if ($invalid.ExitCode -ne 2) { throw "Expected anonymous CLI exit 2, got $($invalid.ExitCode)." }

    $temp = if ($env:RUNNER_TEMP) { $env:RUNNER_TEMP } else { [IO.Path]::GetTempPath() }
    $work = New-Item -ItemType Directory -Path (Join-Path $temp "fireaxe-smoke-$([guid]::NewGuid())") -ErrorAction Stop
    try {
        # SandboxProfilePaths requires an empty profile. Keep both streams beside it.
        $smokeDir = Join-Path $work.FullName 'profile'
        $stdout = Join-Path $work.FullName 'stdout.txt'
        $stderr = Join-Path $work.FullName 'stderr.txt'
        $smoke = Start-Process -FilePath $exe -WindowStyle Hidden -Wait -PassThru `
            -ArgumentList "--renderer software --smoke-exit-ms 400 --synthetic-count 50 --data-dir `"$smokeDir`"" `
            -RedirectStandardOutput $stdout -RedirectStandardError $stderr
        $text = [IO.File]::ReadAllText($stdout)
        Write-Host $text
        if ($smoke.ExitCode -ne 0 -or (Get-Item -LiteralPath $stderr).Length -ne 0) {
            throw "GUI smoke exited $($smoke.ExitCode). stderr: $([IO.File]::ReadAllText($stderr))"
        }
        if (!$text.Contains('"renderer":"Software"') -or !$text.Contains('"first_frame_ms"')) {
            throw 'Missing Software renderer or first frame.'
        }
        if (Get-ChildItem -LiteralPath $smokeDir -File -Recurse -Force | Where-Object Name -like 'Crash-*') {
            throw 'Crash log found in smoke profile.'
        }
    } finally {
        Remove-Item -LiteralPath $work.FullName -Recurse -Force
    }
    Write-Output "Smoke test passed: $exe (SDK $sdk)"
}
finally { Pop-Location }
