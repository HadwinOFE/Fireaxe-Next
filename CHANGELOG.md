# v0.8.5

未发布 / Unreleased
<!-- 正式发布时将上一行替换为发布日期。Replace the line above with the release date (YYYY-MM-DD). -->

## 中文

- 适配 ValveKeyValue 0.80。读取模组信息时仍忽略字段名大小写，推送时保留手动模组的启用状态和链接优先级。
- Windows 10/11 x64 普通启动无需管理员权限。推送会在移动旧链接前检查建链权限，若权限不足，可查看开发者模式指南或以管理员身份重启后再次推送。重启会重新打开当前库。
- 再次启动时会唤醒已有窗口。Windows 崩溃提示会显示日志路径，程序不再生成临时脚本。
- 可通过 GitHub 私密报告安全漏洞。提交前请先移除日志中的敏感信息。

## English

- Updated to ValveKeyValue 0.80. Mod metadata keys remain case-insensitive. Push preserves manual mod enablement and link priority.
- On Windows 10/11 x64, FireAxe Next starts without requesting elevation. Push checks permission before moving old links. If needed, open the Developer Mode guide or restart as administrator and retry Push in the reopened library.
- Launching again requests activation of the existing window. Windows crash messages show the log path. Crash reporting no longer generates temporary scripts.
- You can now report vulnerabilities privately on GitHub. Remove sensitive information from logs before submitting a report.

# v0.8.4

2026-12-15

- Show routine results in up to three notifications. When space is tight or you are dragging items, the status bar shows them one at a time. Hover or focus a notification to pause its timer.
- Undo permanent deletion within 8 seconds. Dismissing the notification, switching libraries or exiting commits the deletion. Moving files to the Recycle Bin takes effect immediately.
- Cancel slow app update checks from the toolbar or Help menu. Retry failed checks and view error details from the notification.
- Open the destination folder after exporting an `.addonroot` file and review import details from the completion notification.
- Fix overlapping English settings labels and flickering help tips. Add icons to the File, Tools, Operations and Help menus.

> Version 0.8.3 was intentionally skipped. The next release after v0.8.2 was v0.8.4.

# v0.8.2

2026-12-15

- Review required Workshop items when adding a mod or checking it from the properties panel. Select missing map parts, reuse existing items across the library, and optionally group new items or link them to the main mod.
- Check public Workshop pages when dependency data is incomplete. Warn when the list cannot be verified or reaches the limit of 5 levels or 100 items.
- Send the Steam API key in a request header only to the Steam API over HTTPS, with redirects disabled for these requests.
- Prevent repeated update requests from starting the same download again, including requests from the update summary and ignored updates list.
- Choose between toggling groups only and toggling all items recursively. Undo the latest change from the bottom-right notification within 8 seconds.
- Add icons to 13 property panel actions and left-align the name editor and enable switch.
- Add hover and keyboard help in English and Simplified Chinese for source badges, group counts, tile virtualization, the Steam API key, file backups, and custom file managers.

# v0.8.1

2026-12-14

- Keep the current library open if the next library cannot be loaded or its original save cannot be backed up before conversion.
- Protect Settings.json from being overwritten after a read or backup failure, including during shutdown and restart.
- Offer Retry, Cancel and Discard changes when saving fails during a directory switch, close, exit or restart. Cancel is the default.
- Restore previous mod links if all new links fail or addonlist.txt cannot be replaced. Report partial successes and warn if recovery is incomplete.

# v0.8.0

2026-12-13

- change: unify application branding, window titles, assembly product metadata, localization strings, refreshed Fluent application icon, and GitHub Release names/archives (`FireAxeNext.exe`) under FireAxe Next (preserving Documents/FireAxe for seamless upgrades)
- improve: move archive VPK extraction and secret protection state into FireAxe.Core with zip-bomb extraction quotas, stricter archive path traversal guards, unit tests, and NuGet Central Package Management
- add: welcome onboarding card when no directory is open, empty-group quick-action card with drag-and-drop hints, and a one-click clear button when search/tag filters return no matches
- add: dismissible warning banner when the game path is missing or invalid, plus a direct "Open Settings" action from the invalid-game-path Push prompt
- add: "Open Log Directory" entry in Help, Settings, and About (with log path in crash reports), 10 MB per-file Serilog size rolling, and clearer bilingual explanations for symlink privilege, file-in-use, access-denied, and network/proxy errors
- improve: accessibility names and tooltips on icon-only buttons, menu shortcut labels, and keyboard navigation (`Ctrl+O`, `Ctrl+,`, `Enter` to open selected group, `Alt+Left` to go to parent, `Shift+Delete` for permanent delete)
- improve: deeper light-theme semantic text colors (`color_success`, `color_warning`, `color_danger`) meeting WCAG AA (>= 4.5:1) contrast
- fix: restrict `OpenWebsite` to `http://`/`https://` URIs, normalize non-Chinese/English system locales cleanly to English (and Traditional Chinese to `zh-Hans`) to prevent mixed-language UI, and add `win-x64` single-file publish dry run to CI plus `.sha256` checksums and formal `v*` release workflow
- improve: coalesce Steam workshop detail checks into batches of up to 50 items (with deterministic full-pass `DeferFlush` batching) with HTTP compression, connection pooling, transient 429/5xx backoff (without rejecting valid API keys), and 64 KB streaming page existence checks
- improve: share a bounded VPK directory cache across validity checks and conflict scans, reduce conflict scan memory allocations, move periodic autosaves to serialized background IO (skipping unchanged saves), bound image reads/thumbnail LRU touches, and tighten DownloadService concurrency and cancellation guards
- fix: restrict .addonroot deserialization with a strict type allowlist binder, guard Push against corrupted addonlist.txt with atomic writes and per-item failure reporting, roll back failed workshop-to-local conversions, and surface file-deletion errors
- improve: validate downloaded workshop VPK integrity (file size and VPK directory header) before updating metadata, harden async/backup error handling, and add a prominent restart banner and button when web proxy settings change
- fix: point app update checks and repository links to HadwinOFE/Fireaxe-Next with SemVer comparison, optional pre-release update toggle, and bilingual upstream attribution in About
- improve: atomic file writes and corruption/lossy-load backup quarantine for .addonroot, Settings.json, workshop metadata and backups, plus path-traversal guards on persisted relative paths
- improve: default danger delete confirmations to No on Enter, fix read-only workshop problem explanations, and fix the English addons/workshop path typo
- upgrade: GUI stack to Avalonia 12.1.6, Semi.Avalonia 12.1.0.2, Irihi.Ursa 2.3.2 (with Ursa.Themes.Semi) and ReactiveUI.Avalonia 12.1.9 on .NET 10
- add: workshop update summary after opening a directory or checking all (update all / later / ignore this version), plus an ignored-updates manager in the Tools menu (issue #52)
- add: convert a workshop addon to a local addon in place, keeping its group, identity and preview image, with the former workshop ID shown in the details panel (issue #48)
- add: Steam source badges on workshop addons and optional recursive group counts (enabled/total), each with its own settings toggle (issue #39)
- fix: workshop collection links are recognized and routed to the collection flow instead of being downloaded as fake VPKs (issue #4)
- add: drag-and-drop import of .vpk files and archives (zip/rar/7z)
- add: box selection in the addon explorer (Ctrl/Shift extends the selection, Esc restores it), with a neighbour-aware selection outline
- add: UI animation throughout (selection, hover, dialogs, panels and view switches) with a master switch and a separate property-panel switch
- improve: read-only workshop checks that only mark items as download required / update available / details unavailable, with downloads started manually; optional Steam API key for items the public endpoint misreports
- improve: the Steam API key and proxy password are stored DPAPI-encrypted (Windows, current user) with masked entry; a decryption failure preserves the stored ciphertext instead of silently clearing it
- improve: faster startup and large-library handling (deferred initial check, addoninfo and thumbnail caching, background image decoding, virtualized list and tile views)
- improve: Push now reports the number of linked files and their total size on success
- add: permanent delete as a separate, separately confirmed operation next to the recycle-bin delete
- improve: secondary windows and dialogs unified on the Semi/Ursa theme, with semantic enable-state icon colours
- improve: tolerant addoninfo parsing that logs the VPK path and distinguishes recovered from failed parses
- improve: single-file Windows release slimmed from about 185 MB to about 90 MB (partial trimming, no composite ReadyToRun)
- add: FireAxe.Core.Tests test project, and check/import/conflict/workshop-check logic split into scan/apply stages
- fix: jumping/locating an addon clears search, tag filter and flatten synchronously and scrolls the target into view
- fix: explorer hotkeys (Delete, Ctrl+X, Ctrl+V, F2) no longer trigger while editing or selecting text
- fix: regex search respects Ignore Case, and DownloadService size probes honor the configured web proxy
- fix: pass the verified Steam API key in New Workshop Collection and Workshop VPK Finder, and preserve maximized window state across minimize
- fix: convert-to-local now returns to the root TaskScheduler before mutating the node tree, and proxy password uses masked draft entry
- improve: unified 16/10-12/8 corner-radius hierarchy across panels, cards, expanders, combo boxes, text boxes and buttons, with symmetric menu popup padding and segmented action cards in the property panel
- improve: smoother property-panel transitions (render-thread micro-slide settle with rapid-keystroke debounce, fixed-height preview slot without false "?" flash, and an empty-selection hint) and embedded non-jumping search bar controls
- improve: container-scoped file-drop highlight overlay with smooth fade-in/out and zero tile flicker, subtle 50%-opacity tile badges, secondary list-window ListFrame virtualization fixes, and master animation toggle coverage for popup menus
# v0.7.3
- change: UI Appearance (use Semi Theme) (thanks @TiO2EvoLve)
- add: new operation: Delete Addons with Missing Files
- add: AppImage support (thanks @ycna07)
- improve: UI of addon move
- improve: the width, height and maximized state of the MainWindow will be saved into the AppSettings
- fix: the VPK conflict check system doesn't take into account reference addons
- fix: the game path validity checker doesn't recognize Left 4 Dead 2 Dedicated Server
- fix: clicking the check button in Problem List will cause the application to crash in some cases (issue #37)
- bugfixes
# v0.7.2
- fix: addon preview image customization doesn't work in some cases
- fix: VPK conflict check will fail if there're invalid VPKs (issue #30)
- add: VPK file validity check
- add: new shortcut keys: F2 to rename addon, Enter to submit editing and Esc to cancel editing (issue #29)
- add: new context menu item: Open Workshop Page (issue #29)
- add: Linux support (issue #27)
- add: process file customization settings
- improve: shorten the pushed link VPK file name to avoid problems caused by long file name (issue #27)
- bugfixes
# v0.7.1
- add: new context menu item: create reference addons based on selected addons
- add: new tool: File Name Fixer (this tool might help you solve the problem of missing addon files)
- add: web proxy credential settings (issue #19)
- improve: import of addons
- improve: addon problem check system
- improve: the backup file won't be created if it's the same as the latest one
- improve: GUI appearance
- bugfixes
# v0.7.0
- add: VPK conflict checking system
- add: new addon type: reference addon (you can use this type to operate the same addon in different groups)
- add: addon dependency management
- add: new tool: Problem List
- add: new tool: Addon Name Auto Setter
- add: new tool: File Cleaner (supports deleting redundant VPK files for workshop items, download temp files and empty directories)
- add: new tool: Workshop VPK Finder
- add: .addonroot file backup function
- add: support import and export for .addonroot files
- add: addon deletion progress window
- add: mechanism of addon linked files: all files with the same name as the addon file will follow the addon when it is moved
- add: alternative method of customizing addon preview image: place an image file with the same name next to the addon file (issue #17)
- add: web proxy address setting (issue #19)
- add: Addon Advanced Panel
- add: singleton mode: only one app instance is allowed to run at the same time
- fix: deletion of addons doesn't delete the corresponding files in some cases
- improve: better download logic of WorkshopVpkAddon
- improve: move the addon priority setting to the AddonNode view and support addon global priority (now AddonGroups have priority too)   
- remove: Flat VPK List (you can enable the Flatten option of the search options to realize this function approximately) 
- add: Path and Parent Group to AddonNodeView
- add: hotkeys "Ctrl+F" to focus the search text box, "Delete" to delete the selected addons and "Enter" to confirm operations in confirmation dialog boxes
- add: app color theme settings (supporting Light and Dark)
- add: addon sort method and addon view kind will be memorized
- add: new addon sort methods: Sort by Tags, Sort by Priority, Sort by Global Priority, Sort by Problem Count
- add: game path auto finding
- change: rename "Default Order" to "No Sort"
- improve: improve the addon problem checking system
- upgrade: .NET from 8.0 to 10.0
- upgrade: upgrade dependent packages
- bugfixes
# v0.6.1
- add: addon preview image customization (issue #11)
- upgrade: update dependent packages
- add: workshop preview image cache (issue #11)
- fix: hotkeys conflict with TextBox (issue #12)
- bugfixes
# v0.6.0
- change: rename L4D2AddonAssistant to FireAxe
- add: addon tag management
- add: add the ability to apply tags from workshop
- add: add some menu items to AddonNodeExplorerView
- fix: push will fail if there're files with the same name
- improve: improve performance
- improve: add version check when opening directory
- improve: auto remove WorkshopVpkFileNotLoadProblem when the download completes
- change: rename the menu item "File->Open" to "File->Open Directory"
- add: add menu item "File->Close Directory"
- bugfixes
# v0.5.1
- fix: too many download tasks will crash the program (issue #7)
- fix: cancelling a workshop collection creation will crash the program
- fix: avoid circular references in linked workshop collections
- add: moving addons display
- add: support Ctrl+X and Ctrl+V to move addons and support mouse side button to goto the parent group
# v0.5.0
- add: workshop collection creation
- add: auto set the name of the workshop addon after download
- add: auto redownload items (disabled by default)
- add: flat vpk list window
- add: open workshop page button
# v0.4.1
- improve: select all text when edit text
- fix: some workshop links can't be parsed
- improve: auto refresh images after downloading
- fix: add try/catch block on opening clipboard
- fix: "Single" strategy of enablement problem
# v0.4.0
- fix: renaming bug
- improve: change the deletion behavior from direct deletion to move to recycle bin (Windows only)
- add: show in the file explorer (Windows only)
- add: auto detect workshop item link in the clipboard
- add: vpk priority setting
# v0.3.0
- add: creation time display
- add: sort by creation time
- add: randomly select
- fix: fix some bugs
- add: download list window
- add: an error dialog box will pop up if the user opens the directory "left4dead2/addons"
# v0.2.0
- improve: AddonNodeView
- fix: WorkshopVpkAddon.FullVpkFilePath is sometimes not updated
- improve: WorkshopVpkAddonSectionView
- improve: check addons after import and check addons before push
- add: check for updates
- add: addon problems display
