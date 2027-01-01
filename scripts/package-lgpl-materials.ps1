#requires -Version 7.0
[CmdletBinding()]
param(
    [Parameter(Mandatory)][ValidatePattern('^[A-Za-z0-9._+-]+$')][string] $Version,
    [string] $OutputDirectory = '.',
    [string] $ReleaseNotesPath,
    [string] $SteamKitArchivePath
)
$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
$output = $ExecutionContext.SessionState.Path.GetUnresolvedProviderPathFromPSPath($OutputDirectory)
if ($ReleaseNotesPath) { $ReleaseNotesPath = $ExecutionContext.SessionState.Path.GetUnresolvedProviderPathFromPSPath($ReleaseNotesPath) }
if ($SteamKitArchivePath) { $SteamKitArchivePath = (Resolve-Path -LiteralPath $SteamKitArchivePath).ProviderPath }
$name = "FireAxe-Next-${Version}-lgpl-relink-materials.zip"
$zip = Join-Path $output $name
$utf8 = [Text.UTF8Encoding]::new($false)
$stage = [IO.Path]::GetFullPath((Join-Path $output ("relink-" + [guid]::NewGuid().ToString('N'))))
Push-Location $root
try {
    [IO.Directory]::CreateDirectory($stage) | Out-Null
    $archive = Join-Path $stage 'SteamKit-3.5.0.tar.gz'
    if ($SteamKitArchivePath) {
        Copy-Item -LiteralPath $SteamKitArchivePath -Destination $archive
    } else {
        Invoke-WebRequest 'https://github.com/SteamRE/SteamKit/archive/refs/tags/3.5.0.tar.gz' -OutFile $archive
    }
    if ((Get-FileHash -LiteralPath $archive -Algorithm SHA256).Hash -ne '148C83545DA8D583C5AFB7FE3579CA55749CA85587E7CCF0CC694C54A96CB121') {
        throw 'Unexpected SteamKit 3.5.0 source hash.'
    }

    $projects = 'FireAxe.GUI', 'FireAxe.Core'
    $guiAssets = 'FireAxe.GUI/obj/project.assets.json'
    if (!(Test-Path $guiAssets) -or !(Test-Path 'FireAxe.Core/obj/project.assets.json') -or
        !((Get-Content $guiAssets -Raw -Encoding utf8 | ConvertFrom-Json -AsHashtable).targets.Keys -like '*/win-x64')) {
        # A RID-less solution build omits the release target. Keep Debug-only DevTools out.
        dotnet restore FireAxe.GUI/FireAxe.GUI.csproj -r win-x64 -p:Configuration=Release
        if ($LASTEXITCODE) { throw 'NuGet restore failed.' }
    }
    # Snapshot each original graph separately. A replacement DLL changes the direct dependencies.
    $graphs = [ordered]@{}
    foreach ($project in $projects) {
        $assets = Get-Content "$project/obj/project.assets.json" -Raw -Encoding utf8 | ConvertFrom-Json -AsHashtable
        $direct = foreach ($framework in $assets.project.frameworks.Values) { $framework.dependencies.Keys }
        $graphs[$project] = @(foreach ($entry in $assets.libraries.GetEnumerator()) {
            if ($entry.Value.type -ne 'package') { continue }
            $id, $resolved = $entry.Key.Split('/')
            if (!$entry.Value.sha512) { throw "Missing package hash for $($entry.Key)" }
            [ordered]@{ id = $id; version = $resolved; direct = $id -in $direct; sha512 = $entry.Value.sha512 }
        })
    }
    if ('SteamKit2' -notin $graphs['FireAxe.Core'].id) { throw 'Restore the standard SteamKit2 package before packaging.' }
    [IO.File]::WriteAllText((Join-Path $stage 'nuget-dependency-lock.json'), ($graphs | ConvertTo-Json -Depth 6), $utf8)
    $sdk = dotnet --version
    if ($LASTEXITCODE) { throw 'Cannot determine SDK version.' }
    [IO.File]::WriteAllText((Join-Path $stage 'dotnet-sdk.txt'), "$sdk`n", $utf8)

    # Read the NUL-delimited UTF-8 stream directly to preserve non-ASCII paths and newlines.
    $start = [Diagnostics.ProcessStartInfo]::new('git', 'ls-files -z')
    $start.WorkingDirectory = $root
    $start.UseShellExecute = $false
    $start.RedirectStandardOutput = $true
    $start.StandardOutputEncoding = $utf8
    $git = [Diagnostics.Process]::Start($start)
    try {
        $tracked = $git.StandardOutput.ReadToEnd().Split([char]0, [StringSplitOptions]::RemoveEmptyEntries)
        $git.WaitForExit()
        if ($git.ExitCode -or !$tracked.Count) { throw 'Cannot enumerate tracked files.' }
    } finally { $git.Dispose() }
    $source = [IO.Compression.ZipFile]::Open((Join-Path $stage 'FireAxe-Next-source.zip'), 'Create')
    try {
        $pointer = 'version https://git-lfs.github.com/spec/v1'
        $prefix = [byte[]]::new($pointer.Length)
        foreach ($path in $tracked) {
            $file = Join-Path $root $path
            $stream = [IO.File]::OpenRead($file)
            try {
                if ($stream.Read($prefix, 0, $prefix.Length) -eq $prefix.Length -and $utf8.GetString($prefix) -ceq $pointer) {
                    throw "Unresolved Git LFS pointer in $path"
                }
                $stream.Position = 0
                $target = $source.CreateEntry($path).Open()
                try { $stream.CopyTo($target) } finally { $target.Dispose() }
            } finally { $stream.Dispose() }
        }
    } finally { $source.Dispose() }
    foreach ($path in 'Directory.Packages.props', 'Directory.Build.props', 'AwAUI.Compiler.props', 'NOTICE', 'LICENSE',
             'scripts/relink-steamkit2.ps1', 'docs/LGPL-RELINKING.md', 'FireAxe.GUI/ExportedAssets/LGPL-2.1.txt') {
        $dest = Join-Path $stage $path
        [IO.Directory]::CreateDirectory((Split-Path $dest)) | Out-Null
        Copy-Item -LiteralPath $path -Destination $dest
    }
    [IO.Compression.ZipFile]::CreateFromDirectory($stage, $zip)
    $hash = (Get-FileHash -LiteralPath $zip -Algorithm SHA256).Hash.ToLowerInvariant()
    [IO.File]::WriteAllText("$zip.sha256", "$hash  $name`n", $utf8)
    if ($ReleaseNotesPath) {
        [IO.File]::AppendAllText($ReleaseNotesPath, "`nSteamKit2 3.5.0 (LGPL 2.1 §6) · Source and relinking materials / 源码及重新链接材料 — $name and $name.sha256`n", $utf8)
    }
    Write-Output "$hash  $name"
} finally {
    Pop-Location
    if ([IO.Path]::GetRelativePath($output, $stage) -match '^relink-[a-f0-9]{32}$' -and (Test-Path -LiteralPath $stage)) {
        Remove-Item -LiteralPath $stage -Recurse -Force
    }
}
