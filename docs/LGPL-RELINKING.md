# SteamKit2 3.5.0 · LGPL 2.1 §6

Copyright (C) 2018 Ryan Stecker & SteamRE Team

## 中文

正式版（Release）和预发布版（Pre-release）均附带重新链接材料。材料中的 nuget-dependency-lock.json 按项目记录原始构建的直接和传递 NuGet 依赖、解析版本及 SHA-512，可用于还原时核对版本和完整性。自定义 DLL 会改变依赖图，因此该快照不会强制锁定替换后的还原。请使用 Windows 自带的 tar.exe，避免 Git Bash 中的同名工具。

FireAxe Next 使用 Apache-2.0。SteamKit2 按 LGPL-2.1-only 分发，允许为个人使用修改程序及为调试这些修改进行逆向工程。应用不校验替换库的签名或哈希。请只运行你信任的代码。

在 https://github.com/HadwinOFE/Fireaxe-Next/releases 选择与“关于”版本一致的标签（含应用内更新），下载对应的 lgpl-relink-materials.zip 和 .sha256。解压材料包后，在其根目录用 PowerShell 7 执行下方命令。需要 Windows x64、.NET 10 SDK（上游 global.json 使用 10.0.100 和 latestMinor，本地验证使用 10.0.102，发布版本见 dotnet-sdk.txt）以及 NuGet 还原所需的网络或本地缓存。

先解开两个源码包。可修改 SteamKit2 源码，保持程序集名 SteamKit2 和接口兼容。已包含生成的协议代码，常规编译无需重新生成。然后编译无需签名的 DLL，并在解压出的 FireAxe 源码目录中运行脚本。使用空输出目录。脚本会构建自包含、部分裁剪、ReadyToRun 的单文件 EXE，并检查诊断帮助命令。启动 EXE，打开“设置 → 创意工坊 → Steam 匿名查询 → 测试连接”验证实际查询。更新后如需保留修改，请基于新版本材料重新链接。

## English

Both Release and Pre-release builds include relinking materials. The nuget-dependency-lock.json snapshot lists direct and transitive NuGet packages by project with resolved versions and SHA-512 hashes for restore verification. Replacing SteamKit2 changes the dependency graph, so custom DLL restores do not enforce the original graph. Use Windows built-in tar.exe to avoid Git Bash path conversion.

FireAxe Next is Apache-2.0. SteamKit2 is distributed under LGPL-2.1-only. Modification for personal use and reverse engineering for debugging those modifications are permitted. There is no application-level signature or hash check on the replacement. Run only trusted code.

Download the matching lgpl-relink-materials.zip and .sha256 from https://github.com/HadwinOFE/Fireaxe-Next/releases using the version in About, including after in-app updates. Extract the materials and run the commands below from that directory in PowerShell 7 on Windows x64. Use the .NET 10 SDK (upstream global.json selects 10.0.100 with latestMinor, tested with 10.0.102, exact release SDK in dotnet-sdk.txt). Restore needs NuGet access or a populated cache.

Extract both source archives. Edit the SteamKit2 source as desired, keeping the assembly name and ABI compatible. Generated protocol sources are included. Build an unsigned DLL and run the script inside the extracted FireAxe tree. Choose an empty output directory. The script publishes a self-contained, partially trimmed ReadyToRun single file and checks CLI help. Launch the EXE and use Settings → Workshop → Steam anonymous query → Test connection to exercise a real query. Relink again after updates to retain local changes.

## PowerShell 7

```powershell
Expand-Archive ./FireAxe-Next-source.zip ./FireAxe
& "$env:SystemRoot\System32\tar.exe" -xf ./SteamKit-3.5.0.tar.gz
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
./publish/relinked-win-x64/FireAxeNext.exe --diagnose-routes --help
# Optional online check / 可选联网验证
./publish/relinked-win-x64/FireAxeNext.exe --test-steam-anonymous | Out-String
```

[SteamKit 3.5.0 source / 上游源码](https://github.com/SteamRE/SteamKit/archive/refs/tags/3.5.0.tar.gz) · [LGPL 2.1](../FireAxe.GUI/ExportedAssets/LGPL-2.1.txt) · [NOTICE](../NOTICE)
