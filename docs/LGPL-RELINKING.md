# SteamKit2 3.5.0 · LGPL 2.1 §6

Copyright (C) 2018 Ryan Stecker & SteamRE Team

## 中文

正式版（Release）和预发布版（Pre-release）均附带重新链接材料。材料中的 nuget-dependency-lock.json 按项目记录原始构建的直接和传递 NuGet 依赖、解析版本及 SHA-512，可用于还原时核对版本和完整性。自定义 DLL 会改变依赖图，因此该快照不会强制锁定替换后的还原。请使用 Windows 自带的 tar.exe，避免 Git Bash 中的同名工具。

FireAxe Next 使用 Apache-2.0。SteamKit2 按 LGPL-2.1-only 分发，允许为个人使用修改程序及为调试这些修改进行逆向工程。应用不校验替换库的签名或哈希。请只运行你信任的代码。

在 https://github.com/HadwinOFE/Fireaxe-Next/releases 选择与“关于”版本一致的标签（含应用内更新），下载对应的 lgpl-relink-materials.zip 和 .sha256。解压材料包后，在其根目录用 PowerShell 7 执行下方命令。需要 Windows x64、.NET 10 SDK（上游 global.json 使用 10.0.100 和 latestMinor，本地验证使用 10.0.405，发布版本见 dotnet-sdk.txt）以及 NuGet 还原所需的网络或本地缓存。

FireAxe Next v0.9.0 使用 AwAUI 0.4.2。材料包和 `FireAxe-Next-source.zip` 都包含 `AwAUI.Compiler.props`。重新链接脚本发布时，NuGet 自动还原 Roslyn 编译器包 `Microsoft.Net.Compilers.Toolset 5.12.0`。该包仅用于编译。

解开两个源码包后，可修改 SteamKit2 源码，保留程序集名 SteamKit2 和接口兼容性。协议代码已生成。请保留下方隔离集中包版本配置的步骤，避免 NU1008。编译未签名的 DLL 后，在解压出的 FireAxe 源码目录运行脚本，输出目录须为空。

脚本生成自包含、部分裁剪、ReadyToRun 的单文件 EXE，离线检查诊断帮助、匿名查询参数错误（`--test-steam-anonymous --invalid` 应返回 2）和隔离的 Software 首帧。最后一条已注释的命令可选，取消注释会联网测试实际查询。更新后如需保留修改，请基于新版本材料重新链接。

## English

Both Release and Pre-release builds include relinking materials. The nuget-dependency-lock.json snapshot lists direct and transitive NuGet packages by project with resolved versions and SHA-512 hashes for restore verification. Replacing SteamKit2 changes the dependency graph, so custom DLL restores do not enforce the original graph. Use Windows built-in tar.exe to avoid Git Bash path conversion.

FireAxe Next is Apache-2.0. SteamKit2 is distributed under LGPL-2.1-only. Modification for personal use and reverse engineering for debugging those modifications are permitted. There is no application-level signature or hash check on the replacement. Run only trusted code.

Download the matching lgpl-relink-materials.zip and .sha256 from https://github.com/HadwinOFE/Fireaxe-Next/releases using the version in About, including after in-app updates. Extract the materials and run the commands below from that directory in PowerShell 7 on Windows x64. Use the .NET 10 SDK (upstream global.json selects 10.0.100 with latestMinor, tested with 10.0.405, exact release SDK in dotnet-sdk.txt). Restore needs NuGet access or a populated cache.

FireAxe Next v0.9.0 uses AwAUI 0.4.2. Both the materials package and `FireAxe-Next-source.zip` include `AwAUI.Compiler.props`. When the relinking script publishes the app, NuGet automatically restores the Roslyn compiler package `Microsoft.Net.Compilers.Toolset 5.12.0` for compilation only.

Extract both source archives. Edit the SteamKit2 source as desired, keeping the assembly name and ABI compatible. Generated protocol sources are included. Keep the central package version isolation step below to avoid NU1008. Build an unsigned DLL and run the script inside the extracted FireAxe tree. Choose an empty output directory.

The script publishes a self-contained, partially trimmed ReadyToRun single file. It checks diagnostic help, invalid anonymous query arguments (`--test-steam-anonymous --invalid` must exit with 2) and the first frame in an isolated Software session offline. Uncomment the optional last command for a live query. Relink again after updates to retain local changes.

## PowerShell 7

```powershell
Expand-Archive ./FireAxe-Next-source.zip ./FireAxe
& "$env:SystemRoot\System32\tar.exe" -xf ./SteamKit-3.5.0.tar.gz
if ($LASTEXITCODE) { throw 'SteamKit extraction failed' }
# Edit SteamKit-3.5.0 here / 在这里修改 SteamKit 源码
Push-Location ./SteamKit-3.5.0
# Block inheritance of FireAxe's central package versions (NU1008).
# 隔离材料包根目录中的 NuGet 集中版本配置，避免 SteamKit 还原报 NU1008。
if (!(Test-Path Directory.Packages.props)) {
    New-Item -ItemType File -Path Directory.Packages.props -Value '<Project />' | Out-Null
}
dotnet build SteamKit2/SteamKit2/SteamKit2.csproj -c Release -f net10.0 -p:TargetFrameworks=net10.0 -p:SignAssembly=false
if ($LASTEXITCODE) { throw 'SteamKit2 build failed' }
$dll = (Resolve-Path ./SteamKit2/SteamKit2/bin/Release/net10.0/SteamKit2.dll).Path
Pop-Location
Set-Location ./FireAxe
./scripts/relink-steamkit2.ps1 -SteamKit2AssemblyPath $dll
./publish/relinked-win-x64/FireAxeNext.exe --diagnose-routes --help | Out-String
# Optional online check / 可选联网验证
# ./publish/relinked-win-x64/FireAxeNext.exe --test-steam-anonymous | Out-String
```

[SteamKit 3.5.0 source / 上游源码](https://github.com/SteamRE/SteamKit/archive/refs/tags/3.5.0.tar.gz) · [LGPL 2.1](../FireAxe.GUI/ExportedAssets/LGPL-2.1.txt) · [NOTICE](../NOTICE)
