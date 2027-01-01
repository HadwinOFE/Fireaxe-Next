# v0.8.11

2026-12-30

## 中文

- **修复自动推送暂停后无法通过手动推送恢复的问题。** 自动推送因“有其他改动未同步”、部署漂移或库内失效软链接而暂停时，直接点击顶部「推送」（或通知条上的「推送」、`Ctrl+P`、部署预览）现在会执行手动推送，同步完成后自动重新建立基准并恢复自动推送；不再需要手动关闭再重开自动推送。同时，导入或下载默认禁用的模组等不影响生效推送计划的库内改动不再误暂停自动推送，库内模组删除或移动产生的断链也会准确归类为待同步改动，不再误报“无法核验部署”。
- **导入 ZIP 选择文件名编码时默认勾选复用相同编码。** 拖入未声明编码的旧版 ZIP 压缩包时，编码选择弹窗中的「对此 ZIP 中其他兼容的未标记名称使用相同编码」选项现已默认勾选，减少多文件导入时的重复确认。

## English

- **Fixed paused Auto Push recovery via manual Push and false pauses on no-op library edits.** When Auto Push pauses for pending changes, external drift, or broken symlinks pointing inside the library, clicking Push (or the Push button on the warning notice, `Ctrl+P`, or Deployment Preview) now runs a manual Push and automatically re-anchors and resumes Auto Push upon success—without needing to disable and re-enable Auto Push in Settings. Library edits that do not change the effective push plan (such as importing or downloading disabled mods) no longer falsely pause Auto Push, and dangling links from deleted or moved library mods are now classified as pending changes instead of reporting inspection unavailable.
- **Defaulted ZIP filename encoding reuse to checked.** When importing legacy ZIP archives with unmarked filename encodings, the option to reuse the selected encoding for other compatible unmarked names in the same ZIP is now checked by default to reduce repetitive prompts.

# v0.8.10

2026-12-28

## 中文

- **修复自动推送因游戏改写清单而误暂停的问题（#28）。** 游戏启动或在游戏内点击「附加内容 → 确定」重写 `addonlist.txt` 时，只要受 FireAxe 管理的模组链接和启用状态未变，自动推送不再误报“部署或原文件已变更”并卡死；遇到真正的外部篡改时仍会安全暂停，且点击恢复后会重新建立基准，无需手动推送解锁。
- **改进非 VPK 压缩包类创意工坊物品的处理（#30）。** 下载后若检测到工坊物品实际为 ZIP、7Z 或 RAR 压缩包而非标准 VPK，会将原文件保留在对应 `.workshop` 文件夹中并记录状态，避免重复下载，同时在问题列表中合并为一条明确提示。属性面板新增安全风险提示，说明 FireAxe Next 对伪装为 VPK 的压缩包仅提供下载与轻量管理服务，提醒用户在解压或运行文件前确认作者与来源可信。仅有压缩包时，属性面板保留封面、提示和「另存为压缩包」「在文件夹中显示」「打开创意工坊页面」「从模组库移除」四项操作。另存为时会直接从本地快速原子复制并补全正确扩展名，保存后自动从模组库移除。
- **界面列表与渲染轻量化优化。** 为常用列表模板启用编译绑定，收窄主列表与推送预览的虚拟化缓存范围，并按需延迟初始化分组计数跟踪器，降低界面资源开销。

## English

- **Fixed Auto Push false pauses when the game rewrites `addonlist.txt` (#28).** Launching the game or confirming the in-game Add-ons menu no longer causes Auto Push to falsely report external drift or stay locked when managed mod links and enabled states are unchanged. Real external tampering still pauses Auto Push safely, and clicking resume now establishes a fresh baseline without requiring a manual Push.
- **Improved handling of non-VPK archive Workshop items (#30).** When a downloaded Workshop item is actually a ZIP, 7Z, or RAR archive instead of a standard VPK, FireAxe now keeps the original file in its `.workshop` folder and records its state to avoid repeated downloads, reporting a single clear problem entry. A security warning in the property panel explains that FireAxe Next only provides downloading and lightweight management for archives disguised as VPKs and reminds users to verify the author and source before extracting or running files. For archive-only items, the panel shows the cover, warnings, and four actions (Save as archive, Show in File Explorer, Open Workshop Page, and Remove from Library). Saving copies the retained local file atomically with the detected extension and removes the item from the library automatically.
- **Lightweight UI rendering optimizations.** Enabled compiled bindings (`x:DataType`) on hot list templates, tuned virtualization cache length on the Explorer grid and Deployment Preview lists, and made group count tracking lazy.

# v0.8.9

2026-12-26

## 中文

- **修复创意工坊标题中的斜杠丢失问题（#27）。** 导入模组、合集或依赖时，本地名称和新下载的 VPK 文件名会将 `/` 替换为 `-`。例如，`Part 1/5` 会变为 `Part 1-5`，Steam 原标题不变。模组名称自动设置器和创意工坊 VPK 查找器也遵循这一规则。升级不会自动重命名已有模组。
- **修复部分 ZIP 中的中文文件名乱码。** 拖入旧版 ZIP 时，如果文件名有多种可能的编码，可以预览路径并选择正确的编码。推送预览和游戏链接使用实际导入的文件路径。已有模组不会自动改名。
- **减少菜单和推送操作步骤（#28）。** 悬停可临时展开顶部菜单，单击后移开鼠标也会保持展开。再次单击、点击外部或按 Esc 即可关闭。主窗口新增 `Ctrl+P` 快捷键，与「推送」按钮执行相同操作。
- **新增可选的自动推送。** 默认关闭。开启后，主动启停模组、分组或依赖会合并推送，默认和推荐等待时间为 2000 ms，可调整为 200–5000 ms。成功通知显示已推送的模组总数和大小。点击推送左侧的图标可暂停或恢复。遇到缺失文件或其他未确认的变更时自动暂停。关闭自动推送后恢复手动预览和回退入口。
- **更新界面和运行依赖。** 升级至 Avalonia 12.2.2 和 Semi.Avalonia 12.2.0，更新依赖注入、Windows 凭据保护、Serilog 日志组件和测试 SDK。Windows x64 自包含程序随附 .NET 10.0.16。

## English

- **Fixed missing slashes in Workshop names (#27).** When importing mods, collections or dependencies, FireAxe now replaces `/` with `-` in local names and newly downloaded VPK filenames. For example, `Part 1/5` becomes `Part 1-5`. The original Steam title stays intact. Addon Name Auto Setter and Workshop VPK Finder follow the same rule. Upgrading leaves existing mod names untouched.
- **Fixed garbled Chinese filenames in some ZIP archives.** When a legacy ZIP filename has several possible encodings, you can preview the path and choose the correct encoding. Push previews and game links use the imported file’s actual path. Existing mods keep their names.
- **Added hover menus and a Push shortcut (#28).** Hover over a top menu to preview it. Click to keep it open when the pointer moves away. Click again, click outside, or press Esc to close it. Press `Ctrl+P` in the main window for the same action as the Push button.
- **Added optional Auto Push.** Off by default. Enable or disable mods, groups or dependencies to push the combined changes after a delay. The recommended default is 2000 ms, adjustable from 200 to 5000 ms. Success notifications show the number and combined size of deployed mods. Use the icon next to Push to pause or resume. Missing files or other unconfirmed changes pause Auto Push. Turn it off to restore manual preview and rollback.
- **Updated the UI framework and runtime dependencies.** Upgraded to Avalonia 12.2.2 and Semi.Avalonia 12.2.0 and updated dependency injection, Windows credential protection, Serilog logging components and the test SDK. The self-contained Windows x64 build includes .NET 10.0.16.

# v0.8.8

2026-12-25

## 中文

- **工坊依赖发现与核验（#20）。** 依赖检查按数据源优先级显示六阶段进度，实时显示依赖树并记录脱敏诊断信息。单个模组也会区分「已确认无依赖」和「依赖尚未确认」。下载信息不全时可先添加待补全条目，重试补齐后再下载。物品版本变化时会提示重新检查，深层扫描达到上限时会保留已核验的直接依赖并提示查看依赖树。
- **可选的 Steam 匿名查询。** 通过 SteamKit2 建立匿名 Steam3 会话，可补全旧版公开接口遗漏的未列出物品，无需个人 Steam 账号或 API 密钥。查询和连接测试沿用代理设置，VPK 仍只从 Steam 官方 CDN 下载。
  在设置中可调整数据源优先级、逐项测试连接并查看精简后的帮助。Steam API 密钥输入时以明文显示，通过测试后自动应用，已保存的密钥显示为 `[已隐藏]`。改进了查询失败时的回退和匿名会话复用。工坊元数据依次写入，切换来源后会丢弃过期结果，并重新核对进行中的下载。
- **VPK 资源占用分析。** 堆叠条显示各类资源的体积占比，结合纹理显存估算、LOD0 模型复杂度和综合评分，帮你找出占用较高的模组。支持多标签筛选、展开排行榜、定位或启停模组及复制摘要。
- **VPK 冲突内容对比与重复文件查找（#22）。** 可批量检查同一路径下的文件内容是否一致，复用已缓存的对比结果，也可选取两个冲突项，并排查看 `.txt`、`.cfg`、`.vmt` 等文本文件的逐行差异。重复 VPK 查找器按需扫描全库（含已禁用模组），以流式 SHA-256 校验整包内容，列出重复文件和冗余空间，方便定位原文件。两项检查均为只读。
- **推送预览与回退（#23）。** 推送前默认显示只读预览，对照磁盘现状列出计划变更和分组诊断信息。可点击缩略图定位模组、在文件管理器中查看链接或目标文件，也可关闭后续预览。
  点击「推送」左侧的回退按钮，可恢复上一次推送前的部署状态。仅保留一份快照，回退后即删除，模组库设置保持不变。
- **工坊添加与批量转换。** 添加前可核对条目 ID，检测到剪贴板中的工坊链接时会先请你确认。合集读取失败时，表单会说明原因。工坊转本地窗口支持手动选取模组、筛选和批量转换，资源管理器导航栏可直接刷新并导入新增模组。
- **后台更新与界面改进。** 应用更新可在后台下载，重开更新窗口即可查看进度或在下载完成后重启。改进了 GitHub 限流时的更新检查和提示，工坊更新对话框默认选择「稍后」。推送成功后会提示如何在游戏中刷新模组，窗口失焦时通知也会按时消失。
  统一顶部菜单样式，修复悬停高亮外侧圆角被裁切的问题，工具菜单可随宽度切换为双列。统一 Ursa 对话框控件并改进窗口尺寸限制，Markdown 许可证阅读器支持深色主题。
- **性能与发布。** 缩短 VPK 缓存的保留时间，优化动图预览、长列表渲染和垃圾回收，减少内存占用。更新圆角应用图标和中英文 GitHub 问题表单。正式版和预发布版均提供独立的 SteamKit2 LGPL 重新链接材料包及校验值。

## English

- **Workshop dependency discovery and verification (#20).** Track checks with a six-stage progress indicator, a live dependency tree, and sanitized diagnostic logs. The stages follow your source priorities. When you add a single mod, the review tells you whether it has no dependencies or the check was inconclusive. You can add pending entries and retry to fill in missing details before downloading. A version change prompts a fresh check. If a deeper scan hits its limit, the app keeps verified direct dependencies and points you to the tree.
- **Optional anonymous Steam queries.** SteamKit2 can retrieve unlisted items missing from the legacy public API through an anonymous Steam3 session. No personal Steam account or API key is required. Queries and connection tests use your proxy settings. VPK downloads still come exclusively from Steam’s official CDN.
  Settings now offers source priorities, individual connection tests, and shorter help text. The Steam API key is visible as you type and applies automatically after a successful test. Saved keys appear as `[Hidden]`. Improved fallback and anonymous session reuse make lookups more reliable. Workshop metadata writes now run in sequence. Switching sources discards stale results and rechecks downloads in progress.
- **VPK resource usage.** A stacked bar breaks down asset sizes by category. Estimated texture VRAM, LOD0 model complexity, and a composite score help identify demanding mods. Filter by multiple tags, expand the rankings, or copy a summary. You can also locate mods and toggle them on or off.
- **VPK conflict comparison and duplicate detection (#22).** Compare files at matching paths in bulk, reuse cached results, or select two conflicting entries for a side-by-side line diff of text files such as `.txt`, `.cfg`, and `.vmt`. The duplicate finder scans the library on demand, including disabled mods. It streams whole VPKs through SHA-256, reports redundant space, and lets you locate matching files. Both checks are read-only.
- **Push preview and rollback (#23).** A read-only preview is enabled by default. It compares planned changes with files on disk and groups diagnostics by issue. Click a thumbnail to locate a mod, reveal a link or its target in File Explorer, or turn off future previews.
  The rollback button to the left of Push restores the deployment from before the last push. Only one snapshot is kept. Rolling back consumes it and leaves your library settings unchanged.
- **Adding and converting Workshop mods.** Review item IDs before adding mods and confirm Workshop links detected on the clipboard. Collection errors now appear in the form with an explanation. Select, filter, and convert Workshop mods to local mods in one window. Refresh the current directory and import new mods from the explorer navigation bar.
- **Background updates and interface improvements.** App updates can download in the background. Reopen the update window to check progress or restart once the download finishes. Update checks handle GitHub rate limits more gracefully. The Workshop update dialog defaults to Later. Push notifications explain how to refresh mods in-game, and notices expire even when the window loses focus.
  Header menus now share a consistent design. Hover highlights keep their rounded corners, and the Tools menu switches to two columns when space allows. Ursa dialogs use consistent controls and improved size limits. The Markdown license viewer supports dark mode.
- **Performance and packaging.** Shorter VPK cache lifetimes, optimized animation previews, virtualized lists, and garbage collection tuning reduce memory use. The app has a new rounded icon, and the Chinese and English GitHub issue forms have been updated. Stable and pre-release builds both offer a separate archive of SteamKit2 LGPL relinking materials and its checksum.

# v0.8.7

2026-12-20

## 中文

- **应用内校验更新、下载加速与软件公告。** 启动时默认静默检查新版本并获取软件公告（可在设置中关闭），也可随时从「帮助」菜单手动检查更新或获取最新公告。发现新版本时，更新窗口会按当前语言展示本版亮点，并支持应用内下载、核对 SHA-256 后自动替换并重启。
  设置新增 GitHub 下载加速渠道（官方直连、`gh-proxy.com`、`ghfast.top` 与自定义 HTTPS 镜像前缀）。版本信息与 SHA-256 校验值优先从 GitHub 官方获取，仅在官方校验源不可达且经你确认后，才会改用所选镜像校验。顶部公告横幅支持手动重放、失败重试与「不再提示」。
- **主列表新增快捷筛选条、结果计数与多选批量面板。** 可按启用状态、模组类型，以及有问题、有更新、有冲突快速筛选并实时查看匹配数量，使用快捷筛选时会自动展开当前范围，筛选条的显隐会记住你的设置。
  选中多项后，右侧自动切换为批量操作面板，集中显示类型、启用状态与已知大小汇总，支持一次性启用/禁用（含仅操作分组）、设置优先级、补齐或移除标签、移动、创建引用、工坊转本地、切换 VPK 冲突检查以及移入回收站或永久删除。
- **双向模组依赖树与可选自动启用依赖。** 新增虚拟化的「模组依赖树」窗口，可在「前置依赖」与「被谁依赖」之间切换，按全部有关联、活跃启用链路或循环/缺失问题筛选，用方向键展开或折叠分支、点击缩略图定位模组，并支持解除依赖（含引用同步处理）与一键清理全库失效依赖。
  设置新增「检查时自动启用依赖项」（默认开启）；关闭后检查仅提示问题，不再自动启用已禁用的依赖项。
- **VPK 冲突忽略规则与冲突处理更顺手。** 新增「管理 VPK 冲突忽略规则」窗口，支持按整个模组（含其全部引用）忽略冲突，或按精确路径、`目录/`、`*.bik` 等通配符配置全局忽略路径规则，并支持 `.txt` 导入导出与旧单模组清单转换。
  VPK 冲突列表新增名称/路径搜索与文件分类筛选（模型、材质、音效、脚本、地图、其他），可直接针对生效入口执行「设为优先」「禁用」「全局忽略」或「仅此模组忽略」。
- **统一工具窗口体验与细节打磨。** 问题列表、标签管理、下载列表、已忽略工坊更新、VPK 冲突列表与忽略管理、模组依赖树、工坊 VPK 查找器、文件清理器、自动命名和文件名修复统一了顶部帮助说明、空状态提示、虚拟化列表与点击缩略图定位。文件清理器支持按大小、路径与修改时间实时排序；清除库缓存仅清理孤立工坊原图；工坊下载期间仍保持「立即更新」可用。
- **独立配置目录自动迁移。** FireAxe Next 现将设置与日志独立保存在 `Documents\FireAxe Next\`，不再与原版共用 `Documents\FireAxe\`。首次启动时若目标设置不存在，会自动从旧目录复制 `Settings.json` 与 VPK 冲突忽略清单，原目录保持不变，同机同账号下已加密的 Steam API 密钥和代理密码可直接沿用。
- **安全、可靠性与发布链全面加固。** 加固工坊重定向、下载限流、暂停/恢复与 VPK 解析，优化推送恢复、目录扫描、链接文件移动、冲突结果防陈旧与有界正则搜索。高版本目录打开提示、含子项的删除确认、带日志路径与一键复制的错误弹窗，以及键盘与屏幕阅读器无障碍支持也一并改进。CI 与发布工作流已锁定 Action 提交哈希，并新增依赖漏洞审计、单文件发布冒烟检查与发布包构建来源证明（Attestation）。

## English

- **Verified in-app updates, GitHub mirrors, and announcements.** FireAxe Next now checks for new versions and software announcements quietly on startup (can be disabled in Settings), and adds manual update and announcement checks in the Help menu. The update window shows localized release highlights and can download, verify the SHA-256 checksum, replace the executable, and restart automatically.
  Settings now includes a GitHub download mirror option (official direct, `gh-proxy.com`, `ghfast.top`, or a custom HTTPS prefix). Release metadata and SHA-256 checksums are fetched from official GitHub sources first; falling back to mirror checksum verification requires your explicit confirmation. Startup announcements support manual replay, retry, and dismissal.
- **Explorer quick filters, match counts, and a batch selection panel.** Filter the list by enable state, mod kind, problems, updates, or conflicts with live match counts and automatic flattening; quick filter bar visibility is remembered across sessions.
  Selecting multiple items switches the side panel to batch controls showing composition, state, and size summaries, with bulk actions for recursive enable/disable (including groups only), priority, tags, moving, creating references, converting Workshop items to local, toggling VPK conflict checks, and recycling or permanent deletion.
- **Bidirectional mod dependency tree and optional auto-enable on check.** A new virtualized Mod Dependency Tree window lets you switch between required dependencies and dependents, filter by all links, active chains, or cycles/missing mods, expand or collapse branches with arrow keys, click thumbnails to locate items, unlink edges (including synced references), and clean up broken dependencies across the library.
  A new "Auto-enable dependencies on check" setting (enabled by default) can be turned off so checks report issues without enabling disabled dependencies automatically.
- **VPK conflict ignore rules and richer conflict actions.** A new Conflict Ignore Manager lets you ignore whole mods (along with their references) or define global path rules using exact paths, `folder/`, and wildcards like `*.bik`, with `.txt` import/export and migration from legacy per-mod ignore lists.
  The VPK Conflict List adds name/path search, file category filters (models, materials, sounds, scripts, maps, other), and direct actions on effective entries to prefer, disable, ignore globally, or ignore for a single mod.
- **Unified tool windows and quality-of-life improvements.** Problem List, Tag Manager, Download List, Ignored Workshop Updates, VPK Conflict List & Ignore Manager, Dependency Tree, Workshop VPK Finder, File Cleaner, Auto Name Setter, and File Name Fixer now share consistent help headers, empty states, virtualized lists, and clickable thumbnail locate actions. File Cleaner supports live sorting by size, path, and modified time; clearing library caches prunes only orphaned Workshop originals; and Update Now stays available during Workshop downloads.
- **Automatic migration to a dedicated settings folder.** FireAxe Next now stores settings and logs under `Documents\FireAxe Next\` instead of sharing `Documents\FireAxe\`. On first launch without an existing target `Settings.json`, it copies settings and VPK conflict ignore lists from the legacy folder without altering it; DPAPI-encrypted Steam API keys and proxy passwords carry over on the same PC and Windows account.
- **Security, reliability, accessibility, and release pipeline hardening.** Hardened Workshop redirects, download limits, pause/resume handling, VPK parsing, push recovery, directory scans, linked file moves, stale conflict discarding, and bounded regex search. Improved higher-version directory warnings, descendant counts in delete confirmations, error dialogs with log paths and copy-details actions, and keyboard/screen-reader accessibility. CI and release workflows now pin Action commits and add vulnerable package checks, single-file CLI smoke checks, and build provenance attestations.

# v0.8.6

2026-12-18

## 中文

- **切换代理无需重启。** 直连、跟随系统和自定义 HTTP 代理（支持认证）可即时切换。连接测试分三行显示 Steam API、预览图 CDN 和模组文件 CDN 的结果，方便找出哪一路连不上。使用规则代理时，可参考分流说明，或运行 `--diagnose-routes` 诊断路由。
- **断点续传更可靠。** 下载内核升级至 Downloader 7.1.0，改进了分块续传和文件保存保护。取消下载时会自动清理临时文件。
- **工坊信息多了一个可选来源。** Steam API 访问受限时，可在设置中开启第三方公开工坊信息查询。此选项默认关闭，绝不会向第三方发送你的 Steam API 密钥。数据缺失或请求失败时会自动回退到官方 API。模组文件仍仅从官方 Steam CDN 下载。
- **属性面板能看动图，转本地也能留住封面。** GIF 和动态 WebP 在关闭界面动画后仍可播放。切换条目、窗口失焦或最小化时，当前动图会自动暂停。主列表和依赖窗口仍显示静态图。
  预览图按需流式下载，由 Windows WIC 缩放。200 MiB 的缓存上限只针对缩略图，清理时保留原图，刷新失败时继续显示旧图。
  工坊模组转本地会保留封面（`.jpg`、`.png`、`.webp`、`.gif`、`.bmp`），不会覆盖已有联动图。以前转为本地的模组找不到封面时，也能从旧缓存中读取。
- **推送状态一目了然。** 推送按钮变蓝表示已同步，橙色表示待推送，灰色加载环表示正在推送，红色表示失败。每次推送前都会写入恢复记录。若程序被强制关闭，下次推送会先校验，能恢复时自动恢复，否则安全暂停。
- **导入依次处理，删除失败保留条目。** 每个库按顺序处理拖放导入、分组扫描和全库扫描，三者都不区分 `.vpk` 扩展名的大小写。切库或退出前会先完成队列中的任务再保存。只有文件删除成功才移除条目，文件被占用时仍会保留。已忽略的工坊更新不再计入问题列表。
- **通知集中在右上角，小窗口也更好用。** 主窗口和选择窗口的通知都堆叠在推送按钮下方。检查和加载统一使用圆角旋转环。检查工坊依赖时，「放入新分组」和「关联到主项目」默认均不勾选。
  窗口最小可缩至 900×560 DIP，栏宽不足时部分操作会自动收进「更多」菜单。列表能更好地保持滚动位置，在不同 DPI 的显示器间切换或断开显示器后，窗口位置恢复也更准确。

## English

- **Switch proxies without restarting.** Switch instantly between a direct connection, system settings and a custom HTTP proxy with optional authentication. Three test rows show which connections work for the Steam API, preview CDN and mod file CDN. For rule-based proxies, see the routing guide or run `--diagnose-routes` to check your routes.
- **Resume downloads more reliably.** Downloader 7.1.0 improves how the app resumes chunked downloads and protects files during saves. Canceling a download automatically removes its temporary files.
- **Choose another source for Workshop details.** If Steam API access is limited, you can enable a third-party source for public Workshop information in Settings. It is off by default and never receives your Steam API key. Missing data or failed requests automatically fall back to the official API. Mod files still download exclusively from official Steam CDNs.
- **Play animated previews and keep Workshop artwork when converting to local.** The properties panel plays GIF and animated WebP even with interface animations off. Playback pauses automatically when you switch items or the window loses focus or is minimized. The main list and dependency window still show static images.
  Previews stream on demand and Windows WIC resizes them. The 200 MiB cache limit applies only to thumbnails. Cache cleanup keeps originals, and the previous image stays visible if a refresh fails.
  Converting a Workshop mod to local keeps its artwork (`.jpg`, `.png`, `.webp`, `.gif`, `.bmp`) without overwriting an existing companion image. Mods converted in earlier versions can fall back to cached artwork if the image is missing.
- **See Push status at a glance.** The Push button turns blue when synced, orange for pending changes and red on failure. A gray spinner shows that a Push is in progress. The app writes a recovery record before each Push. After a forced exit, the next Push checks the files and either recovers automatically or pauses safely.
- **Imports run in order, and failed deletions keep their entries.** Each library queues drag-and-drop imports, group scans and full library scans in order. All three accept any capitalization of `.vpk`. Before switching libraries or exiting, the app finishes queued tasks and saves. Entries are removed only after deletion succeeds, so files in use keep their entries. Ignored Workshop updates no longer count as problems.
- **Find notifications at the top right and work in smaller windows.** Notifications stack below Push in both the main and selection windows. Checks and loading use rounded spinners. When reviewing Workshop dependencies, creating a new group and linking dependencies to the main item are both unchecked by default.
  Windows can shrink to 900×560 DIP. Narrow columns automatically move some actions into the More menu. Lists retain their scroll position more reliably, and windows restore their position more accurately when you switch between monitors with different DPI settings or disconnect a display.

# v0.8.5

2026-12-16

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
