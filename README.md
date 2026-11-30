# FireAxe Next

A modernized fork of [FireAxe](https://github.com/HadwinOFE/FireAxe), an open-source addon manager for Left 4 Dead 2. FireAxe Next continues the same goals: organize Workshop items and local VPKs, detect conflicts, manage priorities and dependencies, and push the selected set to the game with symbolic links.

**English | [简体中文](#简体中文)**

## Features

- Hierarchical group management
- Workshop item and collection downloads with parallel chunked transfer
- Enable/disable, tags, priority, and dependency management
- VPK conflict detection
- Problem scanning
- `.addonroot` import/export
- Local VPK information
- Workshop item information
- Search and filtering
- Reference addons for switching play schemes

## Build

Requirements: .NET 10 SDK.

```powershell
dotnet build FireAxe.sln
dotnet run --project FireAxe.GUI
```

Windows pushes require an NTFS filesystem so the app can create symbolic links.

## License

[Apache License 2.0](LICENSE)

---

## 简体中文

FireAxe Next 是 [FireAxe](https://github.com/HadwinOFE/FireAxe) 的现代化延续，用于管理《求生之路 2》创意工坊模组与本地 VPK 文件，支持层级分组、冲突检测、优先级与依赖管理、`.addonroot` 导入导出以及一键推送到游戏。构建需要 .NET 10 SDK，运行 `dotnet build FireAxe.sln` 后通过 `dotnet run --project FireAxe.GUI` 启动。Windows 推送依赖 NTFS 符号链接。许可证为 Apache License 2.0。