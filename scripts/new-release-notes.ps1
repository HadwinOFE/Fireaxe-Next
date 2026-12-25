#requires -Version 7.0
[CmdletBinding()]
param(
    [Parameter(Mandatory)][ValidatePattern('^\d+\.\d+\.\d+$')][string] $Version,
    [Parameter(Mandatory)][string] $Tag,
    [string] $ServerUrl = $env:GITHUB_SERVER_URL,
    [string] $Repository = $env:GITHUB_REPOSITORY
)
$ErrorActionPreference = 'Stop'
if ($Tag -cnotmatch ('^v' + [regex]::Escape($Version) + '(-pre\.\d+)?$')) {
    throw "Unexpected release tag '$Tag' for version '$Version'."
}
if (!$ServerUrl -or !$Repository) { throw 'Missing GITHUB_SERVER_URL or GITHUB_REPOSITORY.' }

$portable = "FireAxe-Next-$Version-win-x64.zip"
$materials = "FireAxe-Next-$Version-lgpl-relink-materials.zip"
$sizes = @{}
foreach ($name in $portable, $materials) {
    $zip = Get-Item -LiteralPath $name
    $checksum = Get-Item -LiteralPath "$name.sha256"
    if ($zip.Name -cne $name -or $checksum.Name -cne "$name.sha256" -or !$zip.Length) {
        throw "Invalid asset pair for $name."
    }
    $hash = (Get-FileHash -LiteralPath $zip.FullName -Algorithm SHA256).Hash.ToLowerInvariant()
    if ((Get-Content -LiteralPath $checksum.FullName -Raw) -cne "$hash  $name`n") {
        throw "Checksum or filename mismatch in $name.sha256."
    }
    $sizes[$name] = ($zip.Length / 1MB).ToString('F1', [Globalization.CultureInfo]::InvariantCulture) + ' MB'
}

$archive = [IO.Compression.ZipFile]::OpenRead((Join-Path $PWD $portable))
try {
    if (!$archive.GetEntry('FireAxeNext.exe').Length) { throw "Missing FireAxeNext.exe in $portable." }
} finally { $archive.Dispose() }

# Keep the source notes intact, including the appended LGPL notice, on every run.
$notes = Get-Content -LiteralPath release-notes.md -Raw -Encoding utf8
if ($notes -match '(?m)^## 📥 下载 / Download\s*$') { throw 'Unexpected download table in release-notes.md.' }

$repoUrl = "$($ServerUrl.TrimEnd('/'))/$Repository"
# The repository's compact CHANGELOG has only a date and two lists. Leave full notes alone.
if ($notes -cnotmatch '(?m)^## (本版亮点|Highlights)\s*$') {
    $date, $body = $notes -csplit '(?m)^## 中文[ \t]*\r?\n', 2
    $zh, $rest = $body -csplit '(?m)^## English[ \t]*\r?\n', 2
    $en, $footer = $rest -csplit '(?m)(?=^\*\*Full Changelog\*\*)', 2
    foreach ($part in $date, $zh, $en, $footer) {
        if ([string]::IsNullOrWhiteSpace($part)) { throw 'Incomplete bilingual CHANGELOG section.' }
    }
    $template = Get-Content -LiteralPath "$PSScriptRoot/release-notes-template.md" -Raw -Encoding utf8
    $values = @{
        tag = $Tag; repo = $repoUrl; portable = $portable; materials = $materials
        date = $date.Trim(); zh = $zh.Trim(); en = $en.Trim(); footer = $footer.TrimEnd()
    }
    $notes = $template -creplace '\{\{(\w+)\}\}', { $values[$_.Groups[1].Value] }
}
if ($notes -cnotmatch '(?m)^## 本版亮点\s*$' -or $notes -cnotmatch '(?m)^## Highlights\s*$') {
    throw 'Missing bilingual release highlights.'
}

$base = "$repoUrl/releases/download/$Tag"
$table = @"
## 📥 下载 / Download

| 文件 / Package | 下载 / Download | SHA-256 | 大小 / Size |
|---|---|---|---:|
| **Windows x64 便携版 / Portable（推荐 / Recommended）** | [立即下载 / Download]($base/$portable) | [校验文件 / Checksum]($base/$portable.sha256) | $($sizes[$portable]) |
| LGPL 重新链接材料 / Relinking materials | [下载 / Download]($base/$materials) | [校验文件 / Checksum]($base/$materials.sha256) | $($sizes[$materials]) |

> 普通用户只需下载 Windows x64 便携版，解压并运行 ``FireAxeNext.exe``，无需安装 .NET。LGPL 重新链接材料并非软件正常运行所必需。
>
> For regular users, download the Windows x64 portable package, extract it and run ``FireAxeNext.exe``. No separate .NET installation is required. LGPL relinking materials are not required to run the app.
"@
"$table`n`n$notes" | Set-Content -LiteralPath final-release-notes.md -Encoding utf8NoBOM -NoNewline
