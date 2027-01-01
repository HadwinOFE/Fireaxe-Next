# 参与 FireAxe Next / Contributing to FireAxe Next

感谢你帮助改进 FireAxe Next。提交问题前请搜索已有 [Issues](https://github.com/HadwinOFE/Fireaxe-Next/issues)。报告故障时请提供版本、复现步骤和脱敏后的日志片段。请勿在公开 Issue 或 PR 中披露未修复的漏洞、凭据或完整日志。

Thanks for helping improve FireAxe Next. Search [existing issues](https://github.com/HadwinOFE/Fireaxe-Next/issues) first. For bugs, include the version, reproduction steps and a redacted log excerpt. Keep unpatched vulnerabilities, credentials and full logs out of public issues and pull requests.

## 本地开发 / Local development

在 Windows x64 上安装 .NET 10 SDK 和 Git LFS。在仓库根目录用 PowerShell 运行以下命令。涉及推送或删除时，请使用单独的测试模组库。

Install the .NET 10 SDK and Git LFS on Windows x64. Run these commands in PowerShell from the repository root. Use a separate test library when testing Push or deletion.

```powershell
git lfs pull
dotnet build FireAxe.sln --configuration Release
dotnet test FireAxe.Core.Tests --configuration Release
dotnet test FireAxe.GUI.Tests --configuration Release
dotnet run --project FireAxe.GUI
```

## 提交前验证 / Before submitting

构建解决方案后，运行 Core 和 GUI 两套测试，再试发布单文件。请选用空的输出目录。发布结果应包含 `FireAxe.exe`，且没有 `.pdb`。打包时工作流会将程序重命名为 `FireAxeNext.exe`。

After building the solution, run both Core and GUI tests, then try a single-file publish. Use an empty output directory. Expect `FireAxe.exe` and no `.pdb` files. The packaging workflow renames the executable to `FireAxeNext.exe`.

```powershell
dotnet test FireAxe.Core.Tests --configuration Release
dotnet test FireAxe.GUI.Tests --configuration Release
dotnet publish FireAxe.GUI --configuration Release --runtime win-x64 --self-contained true --property:PublishReadyToRun=true --property:PublishSingleFile=true --output FireAxe.GUI/bin/publish-check
```

## 项目约定 / Project conventions

- 每个 PR 聚焦一个问题。说明验证步骤和结果，等待 CI 全部通过后再合并。
- 行为改动请同步更新 `FireAxe.Core.Tests`。界面改动请附中英文截图，隐去个人信息。
- 界面文案同步修改 `FireAxe.GUI/Resources/Texts.resx` 和 `Texts.zh-Hans.resx`。文档同步修改 `README.md` 与 `README.en.md`。
- `Directory.Build.props` 必须恰好保留一个 `PropertyGroup`。发布工作流通过它读取版本。正式版标签需要对应的 `CHANGELOG.md` 一级标题，例如 `# v0.8.4`。
- 在 `Directory.Packages.props` 集中维护依赖版本，核对已发布包的 API 和许可证，并同步更新 `NOTICE`。图片按 `.gitattributes` 使用 Git LFS，提交前用 `git lfs status` 检查。

---

- Keep each PR focused. Describe your checks and results. Wait for all CI checks to pass before merging.
- Update `FireAxe.Core.Tests` for behavior changes. Include redacted screenshots in both languages for UI changes.
- Keep `FireAxe.GUI/Resources/Texts.resx` and `Texts.zh-Hans.resx` in sync, along with `README.md` and `README.en.md`.
- Keep exactly one `PropertyGroup` in `Directory.Build.props`. Release workflows read the version from it. Give each stable tag a matching top-level heading in `CHANGELOG.md`, such as `# v0.8.4`.
- Manage versions in `Directory.Packages.props`. Check the published package's API and license, and update `NOTICE`. Follow `.gitattributes` for image files and check `git lfs status` before committing.
