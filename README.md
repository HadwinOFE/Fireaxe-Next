<div align="center">
  <img src="Images/readme-hero.svg" width="100%" alt="FireAxe Next: the Left 4 Dead 2 addon manager, continued">
  <br><br>
  <p><strong>Manage Left 4 Dead 2 addons in groups, not in chaos</strong></p>
  <p>Workshop downloads, conflict detection and one-click Push, in a single-file app.</p>
  <p>
    <a href="https://github.com/HadwinOFE/Fireaxe-Next/releases/latest"><img src="Images/button-download.svg" width="168" height="45" alt="Download the latest release"></a>
    <a href="https://github.com/HadwinOFE/Fireaxe-Next/releases"><img src="Images/button-releases.svg" width="168" height="45" alt="Browse all releases"></a>
    <a href="https://github.com/HadwinOFE/Fireaxe-Next/issues"><img src="Images/button-issues.svg" width="168" height="45" alt="Report an issue"></a>
    <a href="https://github.com/ktxiaok/FireAxe"><img src="Images/button-upstream.svg" width="168" height="45" alt="Visit the original FireAxe project"></a>
  </p>
  <p>
    <a href="LICENSE"><img src="https://img.shields.io/badge/License-Apache_2.0-F0762B?labelColor=101725" alt="Apache-2.0 License"></a>
    <img src="https://img.shields.io/badge/.NET-10.0-512BD4?labelColor=101725" alt=".NET 10">
    <img src="https://img.shields.io/badge/Avalonia-11.3-8CA7FF?labelColor=101725" alt="Avalonia 11.3">
    <a href="https://github.com/HadwinOFE/Fireaxe-Next/releases"><img src="https://img.shields.io/github/v/release/HadwinOFE/Fireaxe-Next?include_prereleases=true&label=Release&color=68E0CB&labelColor=101725" alt="Latest release"></a>
  </p>
</div>

<p align="center">
  <strong>English</strong> · <a href="README.zh-Hans.md">简体中文</a> · <a href="#features">Features</a> · <a href="#screenshots">Screenshots</a> · <a href="#getting-started">Getting Started</a> · <a href="#questions-and-answers">Q&amp;A</a> · <a href="CHANGELOG.md">Changelog</a>
</p>

## A modern continuation of FireAxe

FireAxe Next (formerly L4D2AddonAssistant) is an open-source GUI tool for managing Left 4 Dead 2 addons, continued from [FireAxe](https://github.com/ktxiaok/FireAxe) by ktxiaok. It keeps the original's group-based workflow and adds a modernized UI, a virtualized addon list that stays smooth with large libraries, single-file releases, and a workshop check that only reports updates instead of silently downloading files in the background.

<table>
  <tr>
    <td width="50%" valign="top">
      <h3>01 · Groups, tags and schemes</h3>
      <p>Organize addons in nested groups that map to real folders. Tag, prioritize and declare dependencies per addon, and use reference addons to switch between whole play schemes in one click.</p>
    </td>
    <td width="50%" valign="top">
      <h3>02 · Workshop downloads and honest checks</h3>
      <p>Download workshop items and collections with parallel chunks and resume. Checks are read-only: items are marked "download required", "update available" or "details unavailable", and downloads start only when you say so. An optional Steam API key makes checks reliable for items the public endpoint misreports.</p>
    </td>
  </tr>
  <tr>
    <td width="50%" valign="top">
      <h3>03 · Conflict detection</h3>
      <p>FireAxe reads the file lists of your enabled VPKs and reports same-priority file conflicts before the game does something unexpected. Results are cached, so repeat checks stay fast.</p>
    </td>
    <td width="50%" valign="top">
      <h3>04 · One-click Push</h3>
      <p>Push links the enabled addons into the game with NTFS symbolic links and rewrites <code>addonlist.txt</code> by global priority. No copying gigabytes around, and un-pushing is just as clean.</p>
    </td>
  </tr>
</table>

## Features

- Hierarchical group management for addons (groups are real directories)
- Workshop item and collection downloads (parallel chunks, resumable)
- Read-only update checks with clear per-item status, plus manual "download update now"
- Optional Steam API key support for reliable workshop details
- Addon enablement state, tag, priority and dependency management
- VPK conflict check system with entry caching
- Addon problem check system (missing files, updates, unavailable details, and more)
- Import and export of addon sets (`.addonroot` files)
- Local VPK file management and VPK information display
- Workshop item information display
- Search and filters
- Reference addons to quickly switch between different play schemes
- Virtualized lists for large addon libraries
- Single-file Windows release, no installer

## Screenshots

![Main Window](Images/MainWindow.png)

<p align="center"><sub>The main window: group tree, addon list and details in one place.</sub></p>

<details>
<summary><strong>More screenshots: download list and VPK conflict list</strong></summary>

### Download list

![Main Window and Download List Window](Images/MainWindowAndDownloadListWindow.png)

### VPK conflict list

![VPK Conflict List Window](Images/VpkConflictListWindow.png)

</details>

## Getting Started

1. **Download** the latest release and run the single `FireAxe.exe`. It asks for administrator rights, which it needs to create symbolic links when pushing.
2. **Prepare a storage directory** for your addons. (NOTE: This directory is NOT `left4dead2/addons` or `left4dead2/addons/workshop`!)
3. **Open the directory** in FireAxe with "File → Open Directory".
4. **Set the game path** under "File → Settings". In the same place you can optionally enter a Steam API key to make workshop checks more reliable.
5. **Add addons**:
   - Local VPK files: put them into the directory, then use "File → Import".
   - Workshop items: right-click and choose "New → Workshop Addon", then enter the item id or link. FireAxe downloads what you need.
6. **Organize** addons into groups, enable the ones you want, and click **Push** to apply them to the game.
7. **Check** with the check button to refresh statuses. If an item shows an available update, use its "Download update now" button — checking alone never downloads anything.

<details>
<summary><strong>Build from source</strong></summary>

## Build from Source

- Install the .NET 10 SDK.
- Run `dotnet build FireAxe.sln`.
- Run `dotnet run --project FireAxe.GUI`.

The GUI project targets Avalonia 11 and Semi.Avalonia. Windows builds use NTFS symbolic links at runtime when pushing addons.

</details>

# Questions and Answers

## Why can't I see my addons in the game?
Please ensure that your addon itself is enabled and all groups containing the addon are enabled. Ensure you have clicked the push button.
If the game is already running before the push, you need to refresh the addons in the game menu after the push.

## What's the best way to migrate my subscribed Workshop addons to FireAxe?
You can use the Workshop VPK Finder in the Tools menu.

## Do I need to unsubscribe from the Workshop addons after migration?
Yes. FireAxe will not manage the subscribed Workshop addons.

## How to troubleshoot push failures?
Please ensure your file system is NTFS or any other file system capable of creating symbolic links.

## How does the priority system work?
For files with identical names existing across multiple VPKs, the game will ultimately load the one with the highest priority.
Each addon has its own individual priority and a global priority.
The global priority is the sum of the addon's own priority and the priorities of all groups containing the addon.
It is the global priority that ultimately takes effect.
For example, if you want to add a collection of new addons and override the current addons, you can place these addons into a group and assign the group a higher priority.

## How do I use reference addons?
A reference addon is a reference to another addon, with its own enablement state and priority.
For example, you can create reference addons based on a collection of addons, which essentially configures another play scheme and allows for quick switching between different schemes.

## What's the purpose of importing/exporting .addonroot files?
.addonroot is a file format used by FireAxe to store addon information (such as enablement state, Workshop ID, etc.).
For example, you can export a collection of Workshop addons as an .addonroot file and share it with friends.
Your friend can then import this file to get all the addons you exported just by a one click.

## Acknowledgements and License

FireAxe Next is maintained by [HadwinOFE](https://github.com/HadwinOFE) and builds on [FireAxe](https://github.com/ktxiaok/FireAxe) by ktxiaok and its contributors.

Apache-2.0 license. See [LICENSE](LICENSE).

<p align="center"><sub>FireAxe Next · Built on FireAxe.</sub></p>
