using AwAUI;
using AwAUI.Css;
using AwAUI.Platform;
using AwAUI.Themes.Fluent;
using AwAUI.UI;

namespace FireAxe.AwAUIApp.Theme;

internal static class FireAxeTheme
{
    public const string Css = """
        .fa-root {
            width: 100%;
            height: 100%;
            position: relative;
            overflow: hidden;
            display: flex;
            flex-direction: column;
            font-family: "Segoe UI", "Microsoft YaHei UI", sans-serif;
            font-size: 13.5px;
            color: var(--fa-text);
            background: var(--fa-surface);
            user-select: none;
        }

        .fa-selectable {
            user-select: text;
        }

        /* Exact Light tokens from FireAxe.GUI/Assets/CommonResources.axaml */
        .fa-root.light {
            --fa-dialog-danger: #E53E3E;
            --fa-dialog-danger-hover: #F25555;
            --fa-dialog-danger-active: #C92E2E;
            --fa-text: #1D2129;
            --fa-text-secondary: #4E5969;
            --fa-text-disabled: #C9CDD4;
            --fa-text-on-accent: #FFFFFF;
            --fa-surface: #FFFFFF;
            --fa-surface-panel: #FAFAFC;
            --fa-surface-2: #F7F8FA;
            --fa-surface-3: #F2F3F5;
            --fa-border: #E5E6EB;
            --fa-border-subtle: #E5E6EB;
            --fa-accent: #3370FF;
            --fa-accent-hover: #4C82FF;
            --fa-accent-active: #2B60E0;
            --fa-accent-subtle: #E8F0FF;
            --fa-accent-subtle-hover: #D6E4FF;
            --fa-accent-pill-bg: #EEF3FE;
            --fa-accent-pill-text: #3370FF;
            --fa-item-hover: rgba(46, 50, 56, 0.055);
            --fa-item-pressed: rgba(46, 50, 56, 0.095);
            --fa-success: #007A1E;
            --fa-success-subtle: #E8FFEA;
            --fa-warning: #B85000;
            --fa-warning-subtle: #FFF3E8;
            --fa-warning-btn: #B34B00;
            --fa-danger: #C91F1F;
            --fa-danger-subtle: #FFECE8;
            --fa-danger-btn: #BF2637;
            --fa-auto-push: #7041D5;
            --fa-auto-push-hover: #6033C4;
            --fa-auto-push-paused: #735698;
            --fa-marquee-bg: rgba(232, 240, 255, 0.60);
            --fa-scroll-thumb: rgba(29, 33, 41, 0.24);
            --fa-scroll-track: transparent;
            --fa-badge-overlay: rgba(255, 255, 255, 0.5);
        }

        /* Exact Dark tokens from FireAxe.GUI/Assets/CommonResources.axaml */
        .fa-root.dark {
            --fa-dialog-danger: #E84C47;
            --fa-dialog-danger-hover: #F76965;
            --fa-dialog-danger-active: #CF3B36;
            --fa-text: #E5E6EB;
            --fa-text-secondary: #9DA3AE;
            --fa-text-disabled: #5E626E;
            --fa-text-on-accent: #FFFFFF;
            --fa-surface: #232324;
            --fa-surface-panel: #1E1E1F;
            --fa-surface-2: #2A2A2B;
            --fa-surface-3: #323234;
            --fa-border: #484849;
            --fa-border-subtle: #3C3C3D;
            --fa-accent: #4C82FF;
            --fa-accent-hover: #6699FF;
            --fa-accent-active: #3370FF;
            --fa-accent-subtle: #2B3A5E;
            --fa-accent-subtle-hover: #34466E;
            --fa-accent-pill-bg: #2A3140;
            --fa-accent-pill-text: #6AA1FF;
            --fa-item-hover: rgba(255, 255, 255, 0.12);
            --fa-item-pressed: rgba(255, 255, 255, 0.16);
            --fa-success: #23C343;
            --fa-success-subtle: #1F3D29;
            --fa-warning: #FF9A2E;
            --fa-warning-subtle: #3D3020;
            --fa-warning-btn: #B34B00;
            --fa-danger: #F76965;
            --fa-danger-subtle: #3D2424;
            --fa-danger-btn: #BF2637;
            --fa-auto-push: #8050DB;
            --fa-auto-push-hover: #8959DF;
            --fa-auto-push-paused: #785D9C;
            --fa-marquee-bg: rgba(43, 58, 94, 0.60);
            --fa-scroll-thumb: rgba(255, 255, 255, 0.24);
            --fa-scroll-track: transparent;
            --fa-badge-overlay: rgba(35, 35, 36, 0.5);
        }

        :root[data-aw-fluent]:not([data-theme="high-contrast"]),
        :root:not([data-theme="high-contrast"]) .fa-root {
            --aw-font-family: "Segoe UI", "Microsoft YaHei UI", sans-serif;
            --aw-font-size: 13.5px;
            --aw-radius: 8px;
        }

        :root[data-aw-fluent]:not([data-theme="high-contrast"]),
        :root:not([data-theme="high-contrast"]) .fa-root.light {
            --aw-bg: #F7F8FA;
            --aw-surface: #FFFFFF;
            --aw-text: #1D2129;
            --aw-text-muted: #4E5969;
            --aw-border: #E5E6EB;
            --aw-accent: #3370FF;
            --aw-accent-hover: #4C82FF;
            --aw-accent-pressed: #2B60E0;
            --aw-accent-text: #FFFFFF;
            --aw-focus: #3370FF;
            --aw-danger: #C91F1F;
            --aw-success: #007A1E;
            --aw-warning: #B85000;
            --aw-control: #FFFFFF;
            --aw-control-hover: #F2F3F5;
            --aw-control-pressed: #E5E6EB;
            --aw-control-edge: #E5E6EB;
            --aw-input-edge: #C9CDD4;
            --aw-disabled-surface: #F2F3F5;
            --aw-disabled-border: #E5E6EB;
            --aw-disabled-text: #C9CDD4;
        }

        :root[data-aw-fluent][data-theme="dark"],
        :root:not([data-theme="high-contrast"]) .fa-root.dark {
            --aw-bg: #232324;
            --aw-surface: #2A2A2B;
            --aw-text: #E5E6EB;
            --aw-text-muted: #9DA3AE;
            --aw-border: #484849;
            --aw-accent: #4C82FF;
            --aw-accent-hover: #6699FF;
            --aw-accent-pressed: #3370FF;
            --aw-accent-text: #FFFFFF;
            --aw-focus: #4C82FF;
            --aw-danger: #F76965;
            --aw-success: #23C343;
            --aw-warning: #FF9A2E;
            --aw-control: #323234;
            --aw-control-hover: #3C3C3E;
            --aw-control-pressed: #464648;
            --aw-control-edge: #484849;
            --aw-input-edge: #5E626E;
            --aw-disabled-surface: #2A2A2B;
            --aw-disabled-border: #3C3C3D;
            --aw-disabled-text: #5E626E;
        }

        :root[data-aw-fluent] .aw-combobox-popup,
        :root[data-aw-fluent] .aw-menu-flyout-content,
        :root[data-aw-fluent] .aw-menu-content { border-radius: 10px; padding: 4px; }
        :root[data-aw-fluent] .aw-combobox-item,
        :root[data-aw-fluent] .aw-menu-flyout-item,
        :root[data-aw-fluent] .aw-menu-item { border-radius: 6px; }

        .aw-popup.fa-tip-popup[part="content"] {
            padding: 0;
            border: 0;
            border-radius: 0;
            background-color: transparent;
            box-shadow: none;
            pointer-events: none;
        }

        .fa-action.fa-key-link { color: var(--fa-accent); background: transparent; border: 0; }
        .fa-tool-muted.fa-text-danger { color: var(--fa-danger); }

        .fa-root.no-motion * {
            transition: none !important;
        }

        /* AwAUI inherits scrollbar-color, but width must be set on each scroll owner. */
        .fa-root, .fa-library-repeater, .fa-inspector, .fa-options, .fa-filter-drawer,
        .fa-menu-content, .fa-breadcrumbs, .fa-moving-chips, .fa-moving-repeater,
        .fa-modal-card, .fa-import-detail, .fa-picker-items, .fa-tool-scroll {
            scrollbar-width: thin;
            scrollbar-color: var(--fa-scroll-thumb) var(--fa-scroll-track);
        }

        .fa-stage-card, .fa-single-entry, .fa-tool-scroll.fa-tool-log {
            background: var(--fa-surface-2); border: 1px solid var(--fa-border); border-radius: 8px; padding: 6px 8px;
        }
        .fa-stage-card { display: flex; flex-direction: row; flex-shrink: 0; }
        .fa-stage { display: flex; flex-direction: column; flex: 1; min-width: 0; gap: 4px; align-items: center; color: var(--fa-text-secondary); }
        .fa-stage.clickable { cursor: pointer; border-radius: 6px; }
        .fa-stage.clickable:hover { background: var(--fa-item-hover); }
        .fa-stage-track { display: flex; flex-direction: row; align-items: center; width: 100%; height: 18px; }
        .fa-stage-link { flex: 1; height: 2px; }
        .fa-stage-link.visible { background: var(--fa-border); }
        .fa-stage-link.filled { background: var(--fa-accent); }
        .fa-stage-dot { display: flex; align-items: center; justify-content: center; width: 18px; height: 18px; border-radius: 9px; border: 2px solid currentColor; box-sizing: border-box; }
        .fa-stage.inactive { color: var(--fa-text-disabled); }
        .fa-stage.active, .fa-stage.swept .fa-stage-dot { color: var(--fa-accent); }
        .fa-stage.done { color: var(--fa-success); }
        .fa-stage.failed { color: var(--fa-danger); }
        .fa-stage.warning { color: var(--fa-warning); }
        .fa-stage.warning .fa-stage-dot { border: none; }
        .fa-stage.active .fa-stage-dot, .fa-stage.done .fa-stage-dot, .fa-stage.failed .fa-stage-dot { background: currentColor; }
        .fa-stage-title { width: 100%; height: 32px; padding: 0 3px; font-size: 12px; line-height: 16px; font-weight: 600; text-align: center; white-space: normal; overflow: hidden; }
        .fa-stage-state { font-size: 10.5px; line-height: 14px; color: var(--fa-text-secondary); white-space: nowrap; }
        .fa-tree-space { width: 24px; flex-shrink: 0; }
        .fa-unverified { display: flex; flex-direction: row; gap: 10px; background: var(--fa-warning-subtle); border: 1px solid var(--fa-warning); border-radius: 8px; padding: 10px 12px; color: var(--fa-text); }
        .fa-retry-error { color: var(--fa-warning); }
        .fa-single-entry, .fa-tool-row.fa-entry { display: flex; flex-direction: column; align-items: stretch; gap: 8px; min-width: 0; }
        .fa-single-entry { border-radius: 12px; padding: 14px; }
        .fa-entry-main { display: flex; flex-direction: row; align-items: center; gap: 10px; min-width: 0; }
        .fa-entry-check, .fa-entry-meta, .fa-entry-choice { flex-shrink: 0; }
        .fa-entry-choice, .fa-entry-choice > * { width: 100%; min-width: 0; }
        .fa-entry-caption, .fa-entry-meta { display: flex; flex-direction: column; gap: 3px; }
        .fa-entry-meta { align-items: flex-end; text-align: right; white-space: nowrap; }
        .fa-entry-status, .fa-log-line { white-space: normal; overflow-wrap: anywhere; flex-shrink: 0; }
        .fa-workshop-preview { background: var(--fa-surface-3); overflow: hidden; display: flex; align-items: center; justify-content: center; flex-shrink: 0; }
        .fa-tool-split { display: flex; flex-direction: row; gap: 10px; min-height: 0; flex: 1; }
        @keyframes fa-discovery-enter { from { opacity: 0; } to { opacity: 1; } }
        .fa-discovery-fade { animation: fa-discovery-enter 400ms ease-out; }
        .fa-property-fade { animation: fa-discovery-enter 150ms ease-out; }
        .fa-license-code { font-family: Consolas, "Cascadia Mono", "Courier New", monospace; font-size: 13px; white-space: pre-wrap; }
        .fa-tool-body { padding: 16px; gap: 10px; }
        .fa-tool-title { font-size: 16px; font-weight: 600; }
        .fa-tool-icon, .fa-help-ring, .fa-tool-locate { display: flex; align-items: center; justify-content: center; flex-shrink: 0; }
        .fa-tool-icon { width: 32px; height: 32px; border-radius: 9px; background: var(--fa-accent-subtle); }
        .fa-help-caption { min-width: 0; flex-shrink: 1; }
        .fa-help-card { pointer-events: none; padding: 12px 14px; border-radius: 12px; background: var(--fa-surface, var(--aw-surface)); border: 1px solid var(--fa-border, var(--aw-border)); box-shadow: 0 2px 8px 1px rgba(0, 0, 0, 0.20); display: flex; flex-direction: column; gap: 8px; box-sizing: border-box; }
        :root[data-theme="dark"] .fa-help-card, .fa-root.dark .fa-help-card { box-shadow: 0 4px 14px rgba(0, 0, 0, 0.42); }
        .fa-help-title { font-size: 14px; font-weight: 600; color: var(--fa-text, var(--aw-text)); white-space: normal; overflow-wrap: anywhere; }
        .fa-help-body { font-size: 13px; line-height: 20px; color: var(--fa-text-secondary, var(--aw-text-muted)); white-space: pre-wrap; overflow-wrap: anywhere; }
        .aw-tooltip[part="content"] { max-width: 320px; white-space: pre-wrap; overflow-wrap: anywhere; word-break: break-word; line-height: 18px; }
        .fa-help-ring { width: 18px; height: 18px; border: 1px solid var(--fa-text-secondary); border-radius: 8px; }
        .fa-help-ring:hover, .fa-help-ring:focus-visible { border-color: var(--fa-accent); }
        .fa-tool-locate { width: 44px; height: 44px; padding: 3px; border-radius: 10px; overflow: hidden; cursor: pointer; }
        .fa-tool-locate:hover { background: var(--fa-accent-subtle); }
        .fa-tool-badge { font-size: 12px; font-weight: 600; border-radius: 10px; padding: 3px 8px; background: var(--fa-accent-subtle); color: var(--fa-accent); }
        .fa-tool-muted { font-size: 12px; color: var(--fa-text-secondary); }
        .fa-tool-error { color: var(--fa-danger); background: var(--fa-danger-subtle); padding: 8px; border-radius: 8px; }
        .fa-tool-warning { color: var(--fa-warning); background: var(--fa-warning-subtle); padding: 5px; border-radius: 8px; }
        .fa-tool-ok { color: var(--fa-success); background: var(--fa-success-subtle); padding: 5px; border-radius: 8px; }
        .fa-tool-list { flex: 1; min-height: 0; min-width: 0; background: var(--fa-surface-2); border: 1px solid var(--fa-border); border-radius: 12px; padding: 8px; }
        .fa-tool-list [part="item"] { display: flex; flex-direction: row; align-items: stretch; width: 100%; min-width: 0; padding: 1px 4px; box-sizing: border-box; }
        .fa-tool-row { flex: 1; width: 100%; min-width: 0; display: flex; flex-direction: row; gap: 8px; align-items: center; padding: 6px 10px; border-radius: 10px; box-sizing: border-box; }
        .fa-dependency-focus { padding: 8px 12px; border-radius: 10px; background: var(--fa-accent-subtle); border: 1px solid var(--fa-accent); }
        .fa-missing-preview { width: 44px; height: 44px; border-radius: 10px; background: var(--fa-warning-subtle); border: 1px solid var(--fa-warning); color: var(--fa-warning); display: flex; align-items: center; justify-content: center; flex-shrink: 0; cursor: default; box-sizing: border-box; }
        .fa-dependency-caption { display: flex; flex-direction: column; gap: 2px; }
        .fa-dependency-heading, .fa-dependency-actions { display: flex; flex-direction: row; align-items: center; gap: 6px; min-width: 0; }
        .fa-dependency-title { font-size: 13.5px; font-weight: 600; }
        .fa-dependency-actions, .fa-dependency-actions > * { flex-shrink: 0; }
        .fa-action.fa-row-action { min-height: 28px; padding: 4px 8px; border-radius: 8px; white-space: nowrap; flex-shrink: 0; }
        .fa-badge { display: inline-flex; flex-direction: row; gap: 4px; align-items: center; justify-content: center; border-radius: 10px; padding: 2px 8px; font-size: 11.5px; font-weight: 600; line-height: 16px; white-space: nowrap; flex-shrink: 0; }
        .fa-badge .fa-spinner { width: 12px; height: 12px; }
        .fa-badge.status-on { background: var(--fa-success-subtle); color: var(--fa-success); }
        .fa-badge.status-off { background: var(--fa-surface-3); color: var(--fa-text-secondary); }
        .fa-badge.status-blocked { background: var(--fa-warning-subtle); color: var(--fa-warning); }
        .fa-badge.status-missing, .fa-badge.badge-danger { background: var(--fa-danger-subtle); color: var(--fa-danger); }
        .fa-badge.badge-accent { background: var(--fa-accent-subtle); color: var(--fa-accent); }
        .fa-badge.badge-neutral { background: var(--fa-surface-3); color: var(--fa-text); }
        .fa-tool-row:hover { background: var(--fa-surface-3); }
        .fa-tool-footer { display: flex; flex-direction: row; gap: 8px; align-items: center; justify-content: flex-end; flex-wrap: wrap; }
        .fa-tool-page { display: flex; flex-direction: column; gap: 10px; min-height: 0; flex: 1; }
        .fa-tool-clipped { white-space: nowrap; text-overflow: ellipsis; overflow: hidden; min-width: 0; }
        .fa-tool-field { flex: 1; min-width: 64px; min-height: 32px; padding: 6px 8px; background: var(--fa-surface); border: 1px solid var(--fa-border); border-radius: 6px; }
        .fa-action.unavailable { color: var(--fa-text-disabled); cursor: default; }
        .fa-tool-tip { min-width: 0; flex-shrink: 1; overflow: hidden; }
        .fa-tool-scroll.fa-tool-log { height: 100px; flex: none; min-height: 50px; display: flex; flex-direction: column; gap: 4px; }
        .fa-tool-scroll { flex: 1; min-height: 0; overflow: auto; }
        .fa-selected-row, .fa-tool-row.fa-selected-row:hover { background: var(--fa-accent-subtle); border-radius: 8px; }
        .fa-branch { display: flex; width: 24px; height: 24px; flex-shrink: 0; align-items: center; justify-content: center; cursor: pointer; border-radius: 6px; }
        .fa-branch.expanded { color: var(--fa-accent); }
        .fa-branch:hover { background: var(--fa-item-hover); }
        .fa-dependency-guide { flex-shrink: 0; height: 100%; border-right: 1px solid var(--fa-border); }
        .fa-depth-1 { width: 22px; }
        .fa-depth-2 { width: 44px; }
        .fa-depth-3 { width: 66px; }
        .fa-depth-4 { width: 88px; }
        .fa-depth-5 { width: 110px; }
        .fa-depth-6 { width: 132px; }
        .fa-depth-7 { width: 154px; }
        .fa-depth-8 { width: 176px; }
        .fa-depth-9 { width: 198px; }
        .fa-side-actions, .fa-side-actions.fa-tool-scroll { width: 170px; flex: none; min-height: 0; }
        .fa-rule-input.fa-tool-scroll { height: 72px; min-height: 68px; max-height: 110px; }
        .fa-legacy-list.fa-tool-scroll { max-height: 170px; }
        .fa-asset-list.fa-tool-scroll { flex: none; height: 210px; }
        .fa-usage-tags { height: 280px; width: 270px; }
        .fa-leaderboard.fa-tool-scroll { flex: 1.2; }
        .fa-usage-off { background: var(--fa-surface-panel); }
        .fa-usage-off.fa-selected-row { background: var(--fa-accent-subtle); }
        .fa-usage-legend { width: 47%; min-width: 0; }
        .fa-usage-bar { display: flex; flex-direction: row; overflow: hidden; height: 10px; flex-shrink: 0; gap: 1px; background: var(--fa-surface-3); border-radius: 5px; }
        .fa-usage-dot { width: 9px; height: 9px; border-radius: 3px; flex-shrink: 0; }
        .fa-usage-part { flex-basis: 0; min-width: 3px; height: 10px; }
        .fa-usage-segment { height: 10px; width: 100%; min-width: 3px; }
        .fa-conflict-participant { height: 60px; min-height: 60px; gap: 4px; padding: 4px; background: var(--fa-surface-panel); border-radius: 8px; }
        .fa-conflict-participant .fa-action { padding: 5px; }
        .fa-diff-line { width: 100%; height: 64px; align-items: stretch; gap: 2px; }
        .fa-diff-line > .fa-inline { min-height: 0; padding: 4px; align-items: flex-start; }
        .fa-diff-line .fa-tool-scroll { max-height: 54px; }
        .fa-diff-empty { background: var(--fa-surface-3); }
        /* FireAxe.GUI/Assets/CommonResources.axaml color_usage_* */
        .fa-root.light .fa-cat0 { background: #3370FF; }
        .fa-root.light .fa-cat1 { background: #722ED1; }
        .fa-root.light .fa-cat2 { background: #009A7A; }
        .fa-root.light .fa-cat3 { background: #E06E00; }
        .fa-root.light .fa-cat4 { background: #D93678; }
        .fa-root.light .fa-cat5 { background: #86909C; }
        .fa-root.dark .fa-cat0 { background: #4C82FF; }
        .fa-root.dark .fa-cat1 { background: #9E6BFF; }
        .fa-root.dark .fa-cat2 { background: #2AC9A5; }
        .fa-root.dark .fa-cat3 { background: #FF9A2E; }
        .fa-root.dark .fa-cat4 { background: #F26B9E; }
        .fa-root.dark .fa-cat5 { background: #7A828E; }

        /* ========== Header ========== */
        .fa-header {
            display: flex;
            flex-direction: row;
            align-items: center;
            padding: 8px 12px;
            gap: 4px;
            background: var(--fa-surface-2);
            border-bottom: 1px solid var(--fa-border);
            flex-shrink: 0;
        }

        .fa-brand {
            display: flex;
            flex-direction: row;
            align-items: center;
            gap: 8px;
            margin-right: 16px;
        }

        .fa-brand-title {
            font-size: 16px;
            font-weight: 600;
            color: var(--fa-text);
            white-space: nowrap;
        }

        .fa-header-btn {
            display: flex;
            flex-direction: row;
            align-items: center;
            gap: 6px;
            padding: 6px 10px;
            border-radius: 8px;
            background: transparent;
            color: var(--fa-text-secondary);
            font-size: 13px;
            cursor: pointer;
            transition: background-color 100ms ease, color 100ms ease;
            white-space: nowrap;
        }
        .fa-header-btn:hover, .fa-header-btn.open {
            background: var(--fa-surface-3);
            color: var(--fa-text);
        }

        .fa-header.compact .fa-brand-title { display: none; }
        .fa-header.compact .fa-brand { margin-right: 0; }
        .fa-update-pill {
            display: flex;
            flex-direction: row;
            align-items: center;
            height: 30px;
            min-width: 0;
            gap: 6px;
            padding: 0 10px;
            font-size: 12px;
            white-space: nowrap;
            border-radius: 15px;
            background: var(--fa-accent-subtle);
            color: var(--fa-accent);
        }
        .fa-update-label { min-width: 0; overflow: hidden; text-overflow: ellipsis; }
        .fa-update-link, .fa-update-cancel { cursor: pointer; }
        .fa-update-cancel { flex-shrink: 0; padding: 4px; border-radius: 8px; }
        .fa-update-link:hover, .fa-update-link:focus, .fa-update-cancel:hover, .fa-update-cancel:focus { background: var(--fa-accent-subtle-hover); }

        .fa-icon-btn {
            display: flex;
            align-items: center;
            justify-content: center;
            width: 34px;
            height: 32px;
            border-radius: 8px;
            background: var(--fa-surface-3);
            border: 1px solid var(--fa-border-subtle);
            color: var(--fa-text-secondary);
            cursor: pointer;
            transition: background-color 100ms ease, color 100ms ease;
        }
        .fa-icon-btn:hover {
            background: var(--fa-item-hover);
            color: var(--fa-text);
        }

        .fa-push-split {
            display: flex;
            flex-direction: row;
            align-items: stretch;
            border-radius: 8px;
            overflow: hidden;
            margin-left: 6px;
        }

        .fa-push-side {
            display: flex;
            align-items: center;
            justify-content: center;
            width: 36px;
            height: 32px;
            background: var(--fa-accent);
            color: #FFFFFF;
            cursor: pointer;
            transition: background-color 120ms ease;
        }
        .fa-push-side:hover { background: var(--fa-accent-hover); }
        .fa-push-side.auto-tone { background: var(--fa-auto-push); }
        .fa-push-side.auto-tone:hover { background: var(--fa-auto-push-hover); }

        .fa-push-divider {
            width: 1px;
            background: var(--fa-border);
        }

        .fa-push-main {
            display: flex;
            flex-direction: row;
            align-items: center;
            justify-content: center;
            gap: 6px;
            height: 32px;
            padding: 0 16px;
            background: var(--fa-accent);
            color: #FFFFFF;
            font-size: 13.5px;
            font-weight: 500;
            cursor: pointer;
            transition: background-color 120ms ease;
            white-space: nowrap;
        }
        .fa-push-main:hover { background: var(--fa-accent-hover); }
        .fa-push-main.auto-tone { background: var(--fa-auto-push); }
        .fa-push-main.auto-tone:hover { background: var(--fa-auto-push-hover); }

        /* ========== Menus & Context Menus ========== */
        .fa-menu-backdrop {
            position: absolute;
            top: 0;
            left: 0;
            right: 0;
            bottom: 0;
            background: transparent;
        }

        .fa-menu-flyout {
            position: absolute;
            min-width: 240px;
            padding: 12px;
            border-radius: 12px;
            border: 1px solid var(--fa-border);
            background: var(--fa-surface-2);
            box-shadow: 0 6px 20px rgba(0, 0, 0, 0.42);
            display: flex;
            flex-direction: column;
            gap: 2px;
            transition: opacity 140ms ease;
        }
        .fa-menu-flyout.two-col {
            min-width: 480px;
            flex-direction: row;
            gap: 12px;
        }
        .fa-context-menu {
            position: absolute;
            min-width: 216px;
            padding: 6px;
            border-radius: 10px;
            border: 1px solid var(--fa-border);
            background: var(--fa-surface-2);
            box-shadow: 0 6px 20px rgba(0, 0, 0, 0.42);
            display: flex;
            flex-direction: column;
            gap: 1px;
        }
        .fa-menu-col {
            flex: 1;
            display: flex;
            flex-direction: column;
            gap: 2px;
        }
        .fa-menu-group-header {
            font-size: 12px;
            font-weight: 600;
            color: var(--fa-text-secondary);
            padding: 2px 10px 4px 10px;
        }
        .fa-menu-divider {
            height: 1px;
            background: var(--fa-border);
            margin: 6px 8px;
        }
        .fa-menu-entry {
            min-height: 34px;
            padding: 6px 10px;
            border-radius: 8px;
            background: transparent;
            color: var(--fa-text);
            display: flex;
            flex-direction: row;
            align-items: center;
            justify-content: space-between;
            gap: 14px;
            font-size: 13.5px;
            cursor: pointer;
            transition: background-color 100ms ease;
        }
        .fa-menu-entry:hover { background: var(--fa-item-hover); }
        .fa-menu-entry.danger { color: var(--fa-danger); }
        .fa-menu-entry-left {
            display: flex;
            flex-direction: row;
            align-items: center;
            gap: 10px;
        }
        .fa-menu-gesture {
            font-size: 12px;
            color: var(--fa-text-secondary);
        }

        /* ========== Main Body & Splitter ========== */
        .fa-body, .fa-root > .fa-inspector-empty { position: relative; }
        .fa-body {
            flex: 1;
            min-height: 0;
            display: flex;
            flex-direction: row;
            padding: 12px;
            gap: 0;
            background: var(--fa-surface);
        }

        .fa-explorer {
            flex: 1;
            min-width: 300px;
            min-height: 0;
            display: flex;
            flex-direction: column;
            gap: 6px;
        }

        .fa-splitter {
            width: 4px;
            margin: 0;
            cursor: col-resize;
            display: flex;
            align-items: center;
            justify-content: center;
            flex-shrink: 0;
            border-radius: 4px;
            transition: background-color 120ms ease;
        }
        .fa-splitter:hover, .fa-splitter.dragging {
            background: var(--fa-item-hover);
        }
        .fa-splitter-grip {
            width: 2px;
            height: 36px;
            border-radius: 1px;
            background: var(--fa-border);
        }
        .fa-splitter.dragging .fa-splitter-grip {
            background: var(--fa-accent);
        }

        /* Row 1: Nav Bar */
        .fa-nav-bar {
            display: flex;
            flex-direction: row;
            align-items: center;
            gap: 6px;
            padding: 2px 2px;
            flex-shrink: 0;
        }

        .fa-nav-btn {
            width: 36px;
            height: 34px;
            border-radius: 8px;
            background: transparent;
            color: var(--fa-text);
            display: flex;
            align-items: center;
            justify-content: center;
            cursor: pointer;
            transition: background-color 100ms ease;
        }
        .fa-nav-btn:hover { background: var(--fa-item-hover); }
        .fa-nav-btn.disabled {
            color: var(--fa-text-disabled);
            cursor: default;
        }
        .fa-nav-btn.disabled:hover { background: transparent; }

        .fa-crumb {
            padding: 3px 8px;
            border-radius: 6px;
            font-size: 13px;
            color: var(--fa-text-secondary);
            cursor: pointer;
            transition: background-color 100ms ease;
        }
        .fa-crumb:hover { background: var(--fa-item-hover); color: var(--fa-text); }
        .fa-crumb.current { color: var(--fa-text); font-weight: 600; }

        /* Row 2: Search & Sort Bar */
        .fa-search-row {
            display: flex;
            flex-direction: row;
            align-items: center;
            justify-content: space-between;
            gap: 8px;
            flex-shrink: 0;
            padding: 0 2px;
        }

        .fa-search-left {
            display: flex;
            flex-direction: row;
            align-items: center;
            gap: 6px;
        }

        .fa-search-right {
            display: flex;
            flex-direction: row;
            align-items: center;
            gap: 6px;
        }

        .fa-search-box {
            width: 220px;
            height: 32px;
            border-radius: 6px;
            background: var(--fa-surface-3);
            border: 1px solid var(--fa-border-subtle);
            display: flex;
            flex-direction: row;
            align-items: center;
            padding: 0 8px;
            gap: 6px;
        }

        .fa-search-input {
            flex: 1;
            min-width: 0;
            background: transparent !important;
            border: 0 !important;
            padding: 0 !important;
            min-height: 0 !important;
            height: 24px;
            font-size: 13px;
            color: var(--fa-text);
            user-select: text;
        }

        .fa-more-btn {
            width: 30px;
            height: 30px;
            border-radius: 6px;
            display: flex;
            align-items: center;
            justify-content: center;
            color: var(--fa-text);
            cursor: pointer;
            transition: background-color 100ms ease;
        }
        .fa-more-btn:hover { background: var(--fa-surface-3); }
        .fa-more-btn.active {
            background: var(--fa-accent-subtle);
            color: var(--fa-accent);
        }
        .fa-more-btn.active:hover { background: var(--fa-accent-subtle-hover); }

        .fa-sort-dir-btn {
            height: 30px;
            padding: 0 12px;
            border-radius: 6px;
            background: var(--fa-accent-subtle);
            color: var(--fa-accent-pill-text);
            font-size: 13px;
            font-weight: 500;
            display: flex;
            align-items: center;
            justify-content: center;
            cursor: pointer;
            transition: background-color 100ms ease;
            white-space: nowrap;
        }
        .fa-sort-dir-btn:hover { background: var(--fa-accent-subtle-hover); }

        .fa-dropdown-btn {
            height: 30px;
            padding: 0 10px;
            border-radius: 6px;
            background: var(--fa-surface-3);
            border: 1px solid var(--fa-border-subtle);
            color: var(--fa-text);
            font-size: 13px;
            display: flex;
            flex-direction: row;
            align-items: center;
            gap: 6px;
            cursor: pointer;
            transition: background-color 100ms ease;
            white-space: nowrap;
        }
        .fa-dropdown-btn:hover, .fa-dropdown-btn.open {
            background: var(--fa-item-hover);
            border-color: var(--fa-border);
        }

        /* Row 3: Quick Filter Bar */
        .fa-quick-filter-row {
            display: flex;
            flex-direction: row;
            align-items: center;
            justify-content: space-between;
            gap: 6px;
            padding: 0 2px;
            flex-shrink: 0;
        }

        .fa-qchip-group {
            display: flex;
            flex-direction: row;
            align-items: center;
            flex-wrap: wrap;
            gap: 5px;
        }

        .fa-qchip {
            padding: 3px 10px;
            border-radius: 14px;
            border: 1px solid transparent;
            background: var(--fa-accent-pill-bg);
            color: var(--fa-accent-pill-text);
            font-size: 12px;
            line-height: 18px;
            cursor: pointer;
            transition: background-color 100ms ease, border-color 120ms ease;
            white-space: nowrap;
        }
        .fa-qchip:hover { background: var(--fa-accent-subtle); }
        .fa-qchip.active {
            background: var(--fa-accent-subtle);
            border-color: var(--fa-accent);
            font-weight: 600;
        }

        .fa-count-label {
            font-size: 12px;
            color: var(--fa-text-secondary);
            white-space: nowrap;
        }

        /* ========== Main Explorer Panel ========== */
        .fa-panel-frame {
            flex: 1;
            min-height: 0;
            position: relative;
            border-radius: 16px;
            border: 1px solid var(--fa-border-subtle);
            background: var(--fa-surface-panel);
            display: flex;
            flex-direction: column;
            overflow: hidden;
        }

        .fa-panel-body {
            flex: 1;
            min-height: 0;
            position: relative;
            display: flex;
            flex-direction: row;
            overflow: hidden;
        }

        .fa-moving-bar {
            background: var(--fa-surface-2);
            border-bottom: 1px solid var(--fa-border);
            padding: 6px 10px;
            display: flex;
            flex-direction: row;
            align-items: center;
            gap: 6px;
            flex-wrap: wrap;
            flex-shrink: 0;
        }
        .fa-moving-chip {
            display: flex;
            flex-direction: row;
            align-items: center;
            gap: 6px;
            padding: 3px 8px;
            border-radius: 8px;
            background: var(--fa-surface);
            border: 1px solid var(--fa-border);
            font-size: 12px;
        }

        .fa-filter-drawer {
            width: 248px;
            flex-shrink: 0;
            background: var(--fa-surface-2);
            border-right: 1px solid var(--fa-border);
            padding: 10px;
            display: flex;
            flex-direction: column;
            gap: 8px;
            overflow: auto;
        }
        .fa-filter-drawer.overlay {
            position: absolute;
            top: 0;
            left: 0;
            bottom: 0;
            border: 1px solid var(--fa-border);
            box-shadow: 0 6px 20px rgba(0, 0, 0, 0.42);
        }

        .fa-toggle-row {
            display: flex;
            flex-direction: row;
            align-items: center;
            justify-content: space-between;
            padding: 5px 4px;
            font-size: 13px;
            cursor: pointer;
            border-radius: 6px;
        }
        .fa-toggle-row:hover { background: var(--fa-item-hover); }

        .fa-check-box {
            width: 18px;
            height: 18px;
            border-radius: 4px;
            border: 1px solid var(--fa-border);
            background: var(--fa-surface-3);
            display: flex;
            align-items: center;
            justify-content: center;
            flex-shrink: 0;
        }
        .fa-check-box.checked {
            background: var(--fa-accent);
            border-color: var(--fa-accent);
        }

        .fa-list-viewport {
            flex: 1;
            min-height: 0;
            width: 100%;
            position: relative;
            overflow: hidden;
            user-select: none;
            padding: 0;
        }

        .fa-library-repeater { width: 100%; height: 100%; min-height: 0; }
        .fa-tile-row, .fa-list-row { display: flex; width: 100%; height: 100%; }
        .fa-tile-row { flex-direction: row; align-items: flex-start; justify-content: flex-start; }
        .fa-list-row { flex-direction: column; align-items: stretch; }

        .fa-concave-layer, .fa-marquee-layer {
            position: absolute;
            top: 0;
            left: 0;
            width: 100%;
            height: 100%;
            pointer-events: none;
            overflow: hidden;
        }

        /* DrawingSurface reads both paint colors from computed style. */
        .fa-marquee-layer {
            color: var(--fa-marquee-bg);
            border-color: var(--fa-accent);
            border-width: 0;
        }

        .fa-drop-overlay {
            position: absolute;
            top: 0;
            left: 0;
            right: 0;
            bottom: 0;
            pointer-events: none;
            border: 2px solid var(--fa-accent);
            border-radius: 16px;
            background: rgba(76, 130, 255, 0.10);
            display: flex;
            align-items: center;
            justify-content: center;
            transition: opacity 150ms ease;
        }
        .fa-drop-card {
            display: flex;
            flex-direction: row;
            align-items: center;
            gap: 12px;
            padding: 16px 24px;
            border-radius: 12px;
            border: 1.5px solid var(--fa-accent);
            background: var(--fa-surface);
            box-shadow: 0 6px 20px rgba(0, 0, 0, 0.35);
            font-size: 15px;
            font-weight: 600;
        }

        /* ========== Double-layer Semi Node Cards (tight-packed for merged corners) ========== */
        .fa-item-shell {
            padding: 3px;
            border-radius: 15px;
            background: transparent;
            transition: background-color 120ms ease;
            display: flex;
            align-items: stretch;
            justify-content: stretch;
            cursor: pointer;
            user-select: none;
        }
        .fa-item-shell:hover {
            background: var(--fa-item-hover);
        }
        .fa-item-shell.selected {
            background: var(--fa-accent-subtle);
        }
        .fa-item-shell.selected:hover {
            background: var(--fa-accent-subtle-hover);
        }
        .box-selecting .fa-item-shell {
            transition: none;
        }

        .fa-node-card {
            flex: 1;
            min-width: 0;
            padding: 5px;
            border-radius: 12px;
            border: 1px solid var(--fa-border-subtle);
            background: var(--fa-surface-2);
            transition: border-color 150ms ease;
            overflow: hidden;
        }
        .fa-item-shell:hover .fa-node-card,
        .fa-item-shell.selected .fa-node-card {
            border-color: var(--fa-accent);
        }

        .fa-grid-row {
            display: flex;
            flex-direction: row;
            align-items: center;
            gap: 0;
            padding: 5px;
            height: 100%;
        }

        .fa-tile-card {
            position: relative;
            display: flex;
            flex-direction: column;
            align-items: center;
            justify-content: center;
            padding: 5px;
            width: 100%;
            height: 100%;
        }

        .fa-tile-cover-wrap {
            position: relative;
            display: flex;
            align-items: center;
            justify-content: center;
            margin: 10px;
            flex-shrink: 0;
        }

        .fa-cover-empty {
            display: flex;
            align-items: center;
            justify-content: center;
            background: transparent;
            pointer-events: none;
        }

        .fa-tile-source-badge {
            position: absolute;
            right: 2px;
            bottom: 2px;
            width: 22px;
            height: 22px;
            border-radius: 6px;
            background: var(--fa-badge-overlay);
            border: 1px solid var(--fa-border);
            display: flex;
            align-items: center;
            justify-content: center;
            pointer-events: none;
        }

        .fa-tile-warn-pos {
            position: absolute;
            width: 22px;
            height: 22px;
            left: 5px;
            top: 5px;
            display: flex;
            align-items: center;
            justify-content: center;
            pointer-events: none;
        }

        .fa-enable-hit {
            width: 25px;
            height: 25px;
            flex-shrink: 0;
            background: transparent;
            display: flex;
            align-items: center;
            justify-content: center;
            cursor: pointer;
            transition: background-color 100ms ease;
        }

        .fa-tile-enable-pos { position: absolute; right: 0; top: 0; }

        .fa-tile-title {
            font-size: 12px;
            line-height: 15px;
            min-height: 0;
            max-height: 30px;
            width: 100%;
            text-align: center;
            color: var(--fa-text);
            overflow: hidden;
            text-overflow: ellipsis;
            white-space: normal;
            word-break: break-word;
            padding: 0;
            user-select: none;
        }

        .fa-tile-sub {
            font-size: 11px;
            line-height: 14px;
            text-align: center;
            color: var(--fa-text-secondary);
            height: 16px;
            flex-shrink: 0;
            user-select: none;
        }

        /* ========== Inspector Card (AddonNodeView parity) ========== */
        .fa-inspector {
            min-width: 280px;
            border-radius: 16px;
            border: 1px solid var(--fa-border-subtle);
            background: var(--fa-surface-panel);
            padding: 14px;
            display: flex;
            flex-direction: column;
            gap: 8px;
            overflow: auto;
            flex-shrink: 0;
        }

        .fa-inspector-empty {
            flex: 1;
            display: flex;
            flex-direction: column;
            align-items: center;
            justify-content: center;
            gap: 10px;
            color: var(--fa-text-secondary);
            font-size: 13.5px;
        }

        .fa-cover-lg {
            align-self: center;
            width: 250px;
            height: 250px;
            border-radius: 12px;
            background: var(--fa-surface-2);
            border: 1px solid var(--fa-border-subtle);
            display: flex;
            align-items: center;
            justify-content: center;
            overflow: hidden;
        }

        .fa-prop-row {
            display: flex;
            flex-direction: row;
            align-items: center;
            justify-content: space-between;
            padding: 4px 2px;
            font-size: 13px;
            gap: 8px;
        }

        .fa-card {
            border-radius: 12px;
            border: 1px solid var(--fa-border-subtle);
            background: var(--fa-surface-2);
            padding: 12px;
            display: flex;
            flex-direction: column;
            gap: 6px;
        }

        .fa-warning-card {
            border-radius: 10px;
            border: 1px solid var(--fa-warning);
            background: var(--fa-warning-subtle);
            color: var(--fa-text);
            padding: 12px;
            display: flex;
            flex-direction: column;
            gap: 6px;
        }

        .fa-action-group {
            border-radius: 10px;
            border: 1px solid var(--fa-border-subtle);
            background: var(--fa-surface-2);
            display: flex;
            flex-direction: column;
            overflow: hidden;
        }

        .fa-action-btn {
            padding: 9px 12px;
            background: transparent;
            color: var(--fa-text);
            font-size: 13px;
            display: flex;
            flex-direction: row;
            align-items: center;
            gap: 9px;
            cursor: pointer;
            transition: background-color 100ms ease;
        }
        .fa-action-btn:hover { background: var(--fa-item-hover); }
        .fa-action-btn.danger { color: var(--fa-danger); }
        .fa-action-divider {
            height: 1px;
            background: var(--fa-border-subtle);
        }

        .fa-badge-chip {
            padding: 2px 8px;
            border-radius: 6px;
            background: var(--fa-surface-3);
            border: 1px solid var(--fa-border-subtle);
            color: var(--fa-text-secondary);
            font-size: 11.5px;
            display: flex;
            flex-direction: row;
            align-items: center;
            gap: 4px;
            white-space: nowrap;
        }

        .fa-inline-input {
            flex: 1;
            min-width: 60px;
            height: 28px;
            padding: 0 8px;
            border-radius: 6px;
            background: var(--fa-surface-3);
            border: 1px solid var(--fa-accent);
            color: var(--fa-text);
            font-size: 13px;
            user-select: text;
        }

        /* ========== Status Bar ========== */
        .fa-statusbar {
            display: flex;
            flex-direction: row;
            align-items: center;
            justify-content: space-between;
            padding: 5px 12px;
            background: var(--fa-surface-2);
            border-top: 1px solid var(--fa-border);
            font-size: 13px;
            color: var(--fa-text-secondary);
            flex-shrink: 0;
        }

        .fa-status-btn {
            padding: 3px 8px;
            border-radius: 6px;
            background: transparent;
            color: var(--fa-text);
            font-size: 13px;
            display: flex;
            flex-direction: row;
            align-items: center;
            gap: 5px;
            cursor: pointer;
            transition: background-color 100ms ease;
        }
        .fa-status-btn:hover { background: var(--fa-item-hover); }

        .fa-toast-host {
            position: absolute;
            right: 16px;
            top: 16px;
            width: 336px;
            display: flex;
            flex-direction: column;
            gap: 10px;
            pointer-events: none;
        }
        .fa-toast {
            display: flex;
            flex-direction: column;
            width: 336px;
            min-height: 80px;
            border-radius: 12px;
            border: 1px solid var(--fa-border);
            background: var(--fa-surface);
            color: var(--fa-text);
            box-shadow: 0 2px 8px 1px rgba(0, 0, 0, 0.20);
            pointer-events: auto;
            will-change: transform;
        }
        .fa-root.dark .fa-toast { box-shadow: 0 4px 14px rgba(0, 0, 0, 0.42); }
        .fa-toast.exiting, .fa-toast.exiting * { pointer-events: none; }
        .fa-toast-row {
            display: flex;
            flex-direction: row;
            align-items: center;
            flex: 1 0 auto;
            padding: 10px 8px 10px 12px;
            gap: 8px;
        }
        .fa-toast-badge, .fa-dialog-badge, .fa-dialog-close, .fa-toast-dismiss, .fa-toast-action {
            display: flex;
            align-items: center;
            justify-content: center;
            flex-shrink: 0;
        }
        .fa-toast-badge { width: 28px; height: 28px; border-radius: 14px; }
        .fa-toast-message { flex: 1; min-width: 0; max-height: 57px; overflow: hidden; }
        .fa-toast-text {
            display: -webkit-box;
            -webkit-box-orient: vertical;
            color: var(--fa-text);
            font-size: 13px;
            line-height: 19px;
            white-space: normal;
            overflow-wrap: anywhere;
            -webkit-line-clamp: 3;
            text-overflow: ellipsis;
            overflow: hidden;
        }
        .fa-toast-action {
            padding: 4px 8px;
            max-width: 145px;
            color: var(--fa-accent);
            font-size: 12.5px;
            font-weight: 500;
            border-radius: 8px;
            cursor: pointer;
        }
        .fa-toast-action.ghost:hover { background: var(--fa-item-hover); }
        .fa-toast-action.primary { padding: 5px 10px; background: var(--fa-accent); color: var(--fa-text-on-accent); }
        .fa-toast-action.primary:hover { background: var(--fa-accent-hover); }
        .fa-toast-dismiss, .fa-dialog-close {
            width: 26px;
            height: 26px;
            border-radius: 8px;
            color: var(--fa-text-secondary);
            cursor: pointer;
        }
        .fa-toast-dismiss:hover, .fa-dialog-close:hover { background: var(--fa-item-hover); color: var(--fa-text); }
        .fa-toast-track { height: 2px; flex-shrink: 0; margin: 0 12px 4px 12px; border-radius: 1px; overflow: hidden; }
        .fa-toast-fill { height: 2px; will-change: transform; }
        .fa-toast-success .fa-toast-track, .fa-toast-success .fa-toast-badge, .fa-dialog-success .fa-dialog-badge {
            background: var(--fa-success-subtle); color: var(--fa-success);
        }
        .fa-toast-info .fa-toast-track, .fa-toast-info .fa-toast-badge, .fa-dialog-accent .fa-dialog-badge {
            background: var(--fa-accent-subtle); color: var(--fa-accent);
        }
        .fa-toast-warning .fa-toast-track, .fa-toast-warning .fa-toast-badge, .fa-dialog-warning .fa-dialog-badge {
            background: var(--fa-warning-subtle); color: var(--fa-warning);
        }
        .fa-toast-success .fa-toast-fill { background: var(--fa-success); }
        .fa-toast-info .fa-toast-fill { background: var(--fa-accent); }
        .fa-toast-warning .fa-toast-fill { background: var(--fa-warning); }

        .fa-root.fa-dialog {
            height: auto;
            max-width: 520px;
            padding: 0;
            gap: 0;
            background: var(--fa-surface);
            border: 1px solid var(--fa-border);
            will-change: transform;
        }
        .fa-dialog-header, .fa-dialog-row, .fa-dialog-footer {
            display: flex;
            flex-direction: row;
            flex-shrink: 0;
        }
        .fa-dialog-header { align-items: center; padding: 16px 16px 0 24px; gap: 12px; }
        .fa-dialog-title { flex: 1; min-width: 0; font-size: 15.5px; font-weight: 600; color: var(--fa-text); }
        .fa-dialog-close { width: 28px; height: 28px; }
        .fa-dialog-content, .fa-dialog-scroll, .fa-dialog-extra {
            display: flex;
            flex-direction: column;
            min-width: 0;
            min-height: 0;
        }
        .fa-dialog-content { padding: 14px 24px 20px 24px; gap: 14px; }
        .fa-dialog-scroll.fa-tool-scroll { flex: 0 1 auto; max-height: 340px; overflow-x: hidden; overflow-y: auto; gap: 12px; }
        .fa-dialog-row { align-items: flex-start; gap: 12px; }
        .fa-dialog-badge { width: 32px; height: 32px; border-radius: 10px; }
        .fa-dialog-danger .fa-dialog-badge { background: var(--fa-danger-subtle); color: var(--fa-danger); }
        .fa-dialog-message {
            flex: 1;
            align-self: center;
            min-width: 0;
            white-space: pre-wrap;
            overflow-wrap: anywhere;
            font-size: 14px;
            line-height: 21px;
            color: var(--fa-text);
        }
        .fa-dialog-extra { flex-shrink: 0; border-radius: 8px; gap: 8px; padding: 12px; background: var(--fa-surface-2); }
        .fa-dialog-extra .fa-selectable { white-space: pre-wrap; overflow-wrap: anywhere; }
        .fa-dialog-extra .fa-tool-field { flex: none; }
        .fa-dialog-details { padding: 8px; border-radius: 8px; background: var(--fa-surface); font-size: 12.5px; }
        .fa-dialog-footer { flex-wrap: wrap; gap: 8px; margin-top: 2px; justify-content: flex-end; align-items: center; }
        .fa-dialog-btn {
            display: flex;
            align-items: center;
            justify-content: center;
            min-width: 80px;
            min-height: 32px;
            max-width: 100%;
            padding: 6px 14px;
            border-radius: 8px;
            font-size: 13.5px;
            font-weight: 500;
            background: var(--fa-surface-3);
            border: 1px solid var(--fa-border-subtle);
            color: var(--fa-text);
            cursor: pointer;
            transition: background-color 100ms ease;
        }
        .fa-dialog-btn:hover { background: var(--fa-item-hover); }
        .fa-dialog-btn:active { background: var(--fa-item-pressed); }
        .fa-dialog-btn.primary { background: var(--fa-accent); color: var(--fa-text-on-accent); border-color: transparent; }
        .fa-dialog-btn.primary:hover { background: var(--fa-accent-hover); }
        .fa-dialog-btn.primary:active { background: var(--fa-accent-active); }
        .fa-dialog-btn.danger { background: var(--fa-dialog-danger); color: var(--fa-text-on-accent); border-color: transparent; }
        .fa-dialog-btn.danger:hover, .fa-action.danger:hover { background: var(--fa-dialog-danger-hover); }
        .fa-dialog-btn.danger:active, .fa-action.danger:active { background: var(--fa-dialog-danger-active); }
        .fa-dialog-btn.unavailable { color: var(--fa-text-disabled); background: var(--fa-surface-3); cursor: default; }
        .fa-dialog-btn:focus-visible, .fa-dialog-close:focus-visible, .fa-toast:focus-visible,
        .fa-toast-action:focus-visible, .fa-toast-dismiss:focus-visible {
            outline: 2px solid var(--fa-accent);
            outline-offset: 2px;
        }

        /* ========== Tool Window Modals (Problem / Conflict / Push Preview) ========== */
        .fa-modal-backdrop {
            position: absolute;
            top: 0;
            left: 0;
            right: 0;
            bottom: 0;
            background: rgba(0, 0, 0, 0.52);
            display: flex;
            align-items: center;
            justify-content: center;
            padding: 20px;
        }

        .fa-tool-window {
            border-radius: 14px;
            border: 1px solid var(--fa-border);
            background: var(--fa-surface);
            box-shadow: 0 10px 32px rgba(0, 0, 0, 0.50);
            padding: 16px;
            display: flex;
            flex-direction: column;
            gap: 10px;
            overflow: hidden;
        }

        .fa-tool-header {
            display: flex;
            flex-direction: row;
            align-items: center;
            justify-content: space-between;
            gap: 10px;
            flex-shrink: 0;
        }

        .fa-tool-icon-box {
            width: 34px;
            height: 34px;
            border-radius: 9px;
            background: var(--fa-accent-subtle);
            color: var(--fa-accent);
            display: flex;
            align-items: center;
            justify-content: center;
            flex-shrink: 0;
        }

        .fa-tool-card {
            border-radius: 12px;
            border: 1px solid var(--fa-border);
            background: var(--fa-surface-2);
            padding: 12px;
            display: flex;
            flex-direction: column;
            gap: 8px;
        }

        .fa-tab-strip {
            display: flex;
            flex-direction: row;
            align-items: center;
            gap: 6px;
        }

        .fa-tab-item {
            padding: 6px 12px;
            border-radius: 8px;
            font-size: 13px;
            color: var(--fa-text-secondary);
            cursor: pointer;
            transition: background-color 100ms ease, color 100ms ease;
            white-space: nowrap;
        }
        .fa-tab-item:hover {
            background: var(--fa-item-hover);
            color: var(--fa-text);
        }
        .fa-tab-item.active {
            background: var(--fa-accent-subtle);
            color: var(--fa-accent);
            font-weight: 600;
        }

        .fa-expander {
            border-radius: 8px;
            border: 1px solid var(--fa-border-subtle);
            background: var(--fa-surface);
            overflow: hidden;
            display: flex;
            flex-direction: column;
            flex-shrink: 0;
        }

        .fa-expander-header {
            padding: 9px 12px;
            display: flex;
            flex-direction: row;
            align-items: center;
            justify-content: space-between;
            gap: 8px;
            cursor: pointer;
            transition: background-color 100ms ease;
        }
        .fa-expander-header:hover {
            background: var(--fa-item-hover);
        }

        .fa-expander-body {
            border-top: 1px solid var(--fa-border-subtle);
            padding: 8px 12px;
            display: flex;
            flex-direction: column;
            gap: 6px;
            background: var(--fa-surface-panel);
        }

        .fa-kpi-grid {
            display: flex;
            flex-direction: row;
            gap: 8px;
            flex-shrink: 0;
        }

        .fa-kpi-card {
            flex: 1;
            border-radius: 8px;
            padding: 8px 6px;
            display: flex;
            flex-direction: column;
            align-items: center;
            justify-content: center;
            gap: 2px;
        }

        .fa-status-pill {
            padding: 4px 10px;
            border-radius: 12px;
            font-size: 12.5px;
            display: flex;
            flex-direction: row;
            align-items: center;
            gap: 6px;
            white-space: nowrap;
        }

        .fa-empty-tool {
            flex: 1;
            display: flex;
            flex-direction: column;
            align-items: center;
            justify-content: center;
            gap: 10px;
            color: var(--fa-text-secondary);
            font-size: 13px;
            padding: 24px;
            text-align: center;
        }

        /* ========== Settings Window (v0.8.8 Card Layout) ========== */
        .fa-settings-section {
            font-size: 14.5px;
            font-weight: 600;
            color: var(--fa-text);
            margin: 6px 0 2px 2px;
        }

        .fa-settings-card {
            border-radius: 12px;
            border: 1px solid var(--fa-border);
            background: var(--fa-surface-2);
            padding: 13px 15px;
            display: flex;
            flex-direction: column;
            gap: 10px;
        }

        .fa-settings-row {
            display: flex;
            flex-direction: row;
            align-items: center;
            justify-content: space-between;
            gap: 12px;
        }

        .fa-settings-divider {
            height: 1px;
            background: var(--fa-border-subtle);
        }

        .fa-switch:not(.aw-toggle-switch) {
            width: 40px;
            height: 22px;
            border-radius: 11px;
            background: var(--fa-surface-3);
            border: 1px solid var(--fa-border);
            padding: 2px;
            display: flex;
            flex-direction: row;
            align-items: center;
            justify-content: flex-start;
            cursor: pointer;
            flex-shrink: 0;
            transition: background-color 140ms ease, border-color 140ms ease;
        }
        .fa-switch.on {
            background: var(--fa-accent);
            border-color: var(--fa-accent);
            justify-content: flex-end;
        }
        .fa-switch-thumb {
            width: 16px;
            height: 16px;
            border-radius: 8px;
            background: #FFFFFF;
        }

        .fa-order-badge {
            width: 24px;
            height: 24px;
            border-radius: 6px;
            background: var(--fa-accent-subtle);
            color: var(--fa-accent);
            font-size: 11.5px;
            font-weight: 700;
            display: flex;
            align-items: center;
            justify-content: center;
            flex-shrink: 0;
        }

        .fa-license-md {
            background: #0E0E10;
            border: 1px solid var(--fa-border);
            border-radius: 10px;
            padding: 14px;
            color: #D4D7DD;
            font-size: 12.5px;
            line-height: 19px;
            display: flex;
            flex-direction: column;
            gap: 6px;
            cursor: default;
            user-select: none;
        }

        /* ========== Dependency Query Tree ========== */
        .fa-dep-node {
            display: flex;
            flex-direction: row;
            align-items: center;
            gap: 10px;
            padding: 8px 10px;
            border-radius: 9px;
            border: 1px solid var(--fa-border-subtle);
            background: var(--fa-surface);
            transition: border-color 160ms ease, background-color 160ms ease;
        }
        .fa-dep-node.running {
            border-color: var(--fa-accent);
            background: var(--fa-accent-subtle);
        }
        .fa-dep-node.done {
            border-color: var(--fa-success);
        }

        .fa-progress-track {
            width: 100%;
            height: 8px;
            border-radius: 4px;
            background: var(--fa-surface-3);
            overflow: hidden;
            position: relative;
        }
        .fa-progress-fill {
            height: 100%;
            border-radius: 4px;
            background: var(--fa-accent);
            transition: width 220ms ease;
        }
        .fa-progress-indeterminate {
            position: absolute;
            top: 0;
            bottom: 0;
            width: 28%;
            border-radius: 4px;
            background: var(--fa-accent);
        }

        /* Header, viewport-constrained Popper panels and shell status. */
        .fa-grow { flex: 1; min-width: 0; }
        .fa-push-main.push-dirty, .fa-push-side.push-dirty { background: var(--fa-warning-btn); }
        .fa-push-main.auto-tone, .fa-push-side.auto-tone { background: var(--fa-auto-push); }
        .fa-push-main.auto-tone.auto-paused, .fa-push-side.auto-tone.auto-paused { background: var(--fa-auto-push-paused); }
        .fa-push-main.push-error, .fa-push-side.push-error { background: var(--fa-danger-btn); }
        .push-dirty:hover { background: #C05400; }
        .push-dirty:active { background: #963C00; }
        .fa-push-split .auto-tone:hover { background: var(--fa-auto-push-hover); }
        .fa-root.light .auto-tone:active { background: #5027A9; }
        .fa-root.dark .auto-tone:active { background: #7441CB; }
        .fa-push-split .push-error:hover { background: #D02C3C; }
        .fa-push-split .push-error:active { background: #A21F2E; }
        .fa-push-split .fa-push-main.push-pushing, .fa-push-split .fa-push-side.push-pushing { background: #626973; }
        @keyframes fa-spin { from { transform: rotate(0deg); } to { transform: rotate(360deg); } }
        .fa-auto-spin { will-change: transform; }
        .fa-spinner { will-change: transform; animation: fa-spin 900ms linear infinite; }
        .fa-spinner { width: 15px; height: 15px; border: 2.2px solid currentColor; border-top-color: transparent; border-radius: 8px; }
        .fa-root.no-motion .fa-spinner { animation: none; }
        .fa-menu-flyout, .fa-context-menu { overflow: hidden; min-height: 0; }
        .fa-menu-content { display: flex; flex-direction: column; overflow-y: auto; overflow-x: hidden; min-height: 0; max-height: 100%; }
        .fa-menu-content.two-col { flex-direction: row; gap: 16px; }
        .fa-menu-col { flex: 0 0 auto; min-width: 0; }
        .two-col .fa-menu-col { flex: 1; }
        .fa-menu-entry, .fa-menu-divider, .fa-menu-group-header { flex-shrink: 0; }
        .fa-menu-entry:focus, .fa-action:focus, .fa-action-btn:focus { background: var(--fa-accent-subtle); }
        .fa-menu-entry.disabled, .fa-action-btn.disabled { color: var(--fa-text-disabled); cursor: default; }
        .fa-menu-entry-left { min-width: 0; }
        .fa-menu-label { flex-shrink: 1; white-space: normal; }
        .fa-entry-icon { width: 16px; height: 16px; position: relative; }
        .fa-selection-mark { position: absolute; right: -2px; bottom: -2px; }
        .fa-status-text { min-width: 0; flex: 1; text-align: right; text-overflow: ellipsis; overflow: hidden; white-space: nowrap; }
        .fa-status-text.warning { color: var(--fa-warning); }
        .fa-status-text.error { color: var(--fa-danger); }
        .fa-metrics { font-size: 12px; margin-left: 12px; }
        .fa-banner { display: flex; flex-direction: row; gap: 8px; align-items: center; padding: 8px 12px; background: var(--fa-accent-subtle); border-bottom: 1px solid var(--fa-accent); flex-shrink: 0; }
        .fa-banner.warning { background: var(--fa-warning-subtle); border-bottom-color: var(--fa-warning); }
        
        /* Explorer chrome */
        .fa-breadcrumbs { display: flex; flex-direction: row; flex: 1; min-width: 0; align-items: center; overflow-x: auto; overflow-y: hidden; }
        .fa-crumb { white-space: nowrap; flex-shrink: 0; display: flex; flex-direction: row; gap: 4px; align-items: center; }
        .fa-search-left, .fa-search-box { min-width: 0; flex-shrink: 1; }
        .fa-clear { display: flex; align-items: center; justify-content: center; cursor: pointer; width: 18px; height: 18px; }
        .fa-sort-compact { display: flex; flex-direction: column; gap: 8px; }
        .fa-qchip-group { flex: 1; min-width: 0; gap: 4px; }
        .fa-qchip { min-height: 26px; padding: 3px 8px; }
        .fa-moving-chips { flex: 1; min-width: 0; display: flex; flex-direction: row; overflow-x: auto; gap: 4px; }
        .fa-moving-chip { flex-shrink: 0; }
        .fa-moving-repeater { height: 88px; width: 100%; min-height: 0; }
        .fa-explorer-area { flex: 1; min-height: 0; min-width: 0; position: relative; display: flex; flex-direction: column; }
        .fa-options { width: 250px; min-height: 0; display: flex; flex-direction: column; flex-shrink: 0; padding: 10px; gap: 8px; border-right: 1px solid var(--fa-border); background: var(--fa-surface-2); overflow-y: auto; overflow-x: hidden; }
        .fa-options.overlay { position: absolute; left: 0; top: 0; bottom: 0; }
        .fa-empty { position: absolute; inset: 0; top: 0; left: 0; right: 0; bottom: 0; display: flex; flex-direction: column; gap: 12px; align-items: center; justify-content: center; padding: 20px; }
        .fa-empty-card { display: flex; flex-direction: column; gap: 12px; padding: 20px; max-width: 440px; border: 1px solid var(--fa-border); border-radius: 12px; align-items: center; background: var(--fa-surface); }
        
        /* One extent and one realized band. Slot geometry is shared by all recycled items. */
        .fa-library-repeater { overflow-y: auto; overflow-x: hidden; display: flex; flex-direction: column; }
        .fa-scroll-extent { display: flex; flex-direction: column; flex-shrink: 0; width: 100%; }
        .fa-tile-row, .fa-list-row { flex-shrink: 0; height: auto; }
        .fa-tile-row { flex-wrap: wrap; align-content: flex-start; }
        .fa-item-shell { flex-shrink: 0; }
        .box-selecting .fa-item-shell, .box-selecting .fa-node-card { transition: none; }
        .size-75 > .tile-cell { width: 111px; height: 157px; }
        .size-75 .fa-tile-cover-wrap { width: 75px; height: 75px; }
        .size-75 .fa-title-box, .size-75 .fa-tile-title { width: 75px; max-width: 75px; }
        .size-100 > .tile-cell { width: 136px; height: 182px; }
        .size-100 .fa-tile-cover-wrap { width: 100px; height: 100px; }
        .size-100 .fa-title-box, .size-100 .fa-tile-title { width: 100px; max-width: 100px; }
        .size-150 > .tile-cell { width: 186px; height: 232px; }
        .size-150 .fa-tile-cover-wrap { width: 150px; height: 150px; }
        .size-150 .fa-title-box, .size-150 .fa-tile-title { width: 150px; max-width: 150px; }
        .fa-item-shell.joined-0 { border-radius: 15px 15px 15px 15px; }
        .fa-item-shell.joined-1 { border-radius: 0 15px 15px 15px; }
        .fa-item-shell.joined-2 { border-radius: 15px 0 15px 15px; }
        .fa-item-shell.joined-3 { border-radius: 0 0 15px 15px; }
        .fa-item-shell.joined-4 { border-radius: 15px 15px 0 15px; }
        .fa-item-shell.joined-5 { border-radius: 0 15px 0 15px; }
        .fa-item-shell.joined-6 { border-radius: 15px 0 0 15px; }
        .fa-item-shell.joined-7 { border-radius: 0 0 0 15px; }
        .fa-item-shell.joined-8 { border-radius: 15px 15px 15px 0; }
        .fa-item-shell.joined-9 { border-radius: 0 15px 15px 0; }
        .fa-item-shell.joined-10 { border-radius: 15px 0 15px 0; }
        .fa-item-shell.joined-11 { border-radius: 0 0 15px 0; }
        .fa-item-shell.joined-12 { border-radius: 15px 15px 0 0; }
        .fa-item-shell.joined-13 { border-radius: 0 15px 0 0; }
        .fa-item-shell.joined-14 { border-radius: 15px 0 0 0; }
        .fa-item-shell.joined-15 { border-radius: 0 0 0 0; }
        .fa-title-box { height: 30px; flex-shrink: 0; display: flex; align-items: center; justify-content: center; overflow: hidden; }
        .fa-state-icon { width: 25px; height: 25px; flex-shrink: 0; }
        .fa-item-shell.grid-cell { height: 74px; width: 100%; }
        .fa-row-icon { display: flex; align-items: center; justify-content: center; width: 50px; flex-shrink: 0; }
        .fa-row-name, .fa-row-tags { display: flex; flex: 1; min-width: 0; overflow: hidden; max-height: 56px; }
        .fa-row-name { flex-direction: row; align-items: center; padding: 0 8px 0 4px; gap: 6px; }
        .fa-row-name .fa-count-label { flex-shrink: 0; }
        .fa-wrap-title { flex: 1; min-width: 0; white-space: normal; text-overflow: ellipsis; overflow: hidden; max-height: 36px; line-height: 18px; }
        .fa-row-tags { padding-right: 5px; flex-direction: row; flex-wrap: wrap; align-items: center; gap: 4px; }
        .fa-row-tag { border-radius: 6px; padding: 2px 6px; font-size: 11px; background: var(--fa-surface-3); color: var(--fa-text-secondary); }
        .fa-row-bytes { width: 84px; font-size: 12px; color: var(--fa-text-secondary); text-align: right; padding-right: 8px; flex-shrink: 0; }
        .fa-row-actions { margin: 0 5px; display: flex; flex-direction: row; align-items: center; flex-shrink: 0; }
        .fa-row-warning, .fa-row-workshop { width: 26px; display: flex; align-items: center; justify-content: center; }
        .fa-row-workshop { width: 24px; }
        .fa-cover-image { object-fit: contain; border-radius: 8px; }
        .fa-cell-normal { color: var(--fa-text); flex-shrink: 0; }
        .fa-cell-muted, .fa-text-secondary { color: var(--fa-text-secondary); flex-shrink: 0; }
        .fa-warning { color: var(--fa-warning); flex-shrink: 0; }
        .fa-success { color: var(--fa-success); flex-shrink: 0; }
        
        /* Inspector, batch editors and modal stack */
        .fa-inspector { min-height: 0; overflow-y: auto; overflow-x: hidden; }
        .fa-inspector > *, .fa-options > *, .fa-modal-card > *, .fa-card > * { flex-shrink: 0; }
        .fa-inline, .fa-pair, .fa-wrap, .fa-node-link, .fa-jump, .fa-edit, .fa-name, .fa-section-header { display: flex; flex-direction: row; align-items: center; gap: 8px; min-width: 0; }
        .fa-inline.equal > .fa-action { flex: 1; }
        .fa-pair, .fa-section-header { justify-content: space-between; }
        .fa-pair-label { flex-shrink: 1; min-width: 0; }
        .fa-wrap { flex-wrap: wrap; }
        .fa-stack { display: flex; flex-direction: column; gap: 6px; }
        .fa-value { white-space: normal; word-break: break-word; color: var(--fa-text); }
        .fa-section-header, .fa-name, .fa-edit, .fa-jump { cursor: pointer; }
        .fa-section-title, .fa-section-header { font-size: 14px; font-weight: 600; }
        .fa-name { font-size: 20px; font-weight: 700; justify-content: flex-start; text-align: left; white-space: normal; }
        .fa-edit { padding: 4px; color: var(--fa-text-secondary); }
        .fa-jump { flex: 1; }
        .fa-batch-preview { max-height: 36px; line-height: 18px; white-space: normal; overflow: hidden; text-overflow: ellipsis; color: var(--fa-text-secondary); }
        .fa-action { display: flex; flex-direction: row; align-items: center; justify-content: center; padding: 6px 10px; min-height: 30px; border-radius: 8px; background: var(--fa-surface-3); color: var(--fa-text); border: 1px solid var(--fa-border); cursor: pointer; }
        .fa-action:hover, .fa-edit:hover, .fa-section-header:hover, .fa-jump:hover { background: var(--fa-item-hover); }
        .fa-action.primary { background: var(--fa-accent); color: var(--fa-text-on-accent); }
        .fa-action.danger { background: var(--fa-dialog-danger); color: var(--fa-text-on-accent); }
        .fa-archive-warning { display: flex; flex-direction: column; gap: 6px; padding: 12px; border: 1px solid var(--fa-danger); border-radius: 10px; background: var(--fa-danger-subtle); }
        .fa-archive-warning .fa-section-title { color: var(--fa-danger); }
        .fa-modal-screen { position: absolute; top: 0; left: 0; right: 0; bottom: 0; display: flex; align-items: center; justify-content: center; background: rgba(0,0,0,0.52); padding: 20px; }
        .fa-modal-card { min-height: 180px; display: flex; flex-direction: column; gap: 12px; padding: 20px; width: 500px; max-width: 100%; max-height: 100%; border: 1px solid var(--fa-border); border-radius: 12px; background: var(--fa-surface); overflow-y: auto; overflow-x: hidden; }
        .fa-picker-items { height: 240px; width: 100%; min-height: 0; }
        .fa-import-detail { max-height: 320px; overflow-y: auto; white-space: pre-wrap; }
        """;

    public static StyleSheet CreateStyleSheet() => StyleSheet.Parse(Css);

    public static void ApplyVariant(UIHost? host, bool dark)
    {
        if (host is null) return;
        host.Pipeline.ScrollbarStyle = ScrollbarStyle.Overlay;
        FluentTheme.SetVariant(host.Root, dark ? FluentThemeVariant.Dark : FluentThemeVariant.Light);
        var win = host.Window;
        win.SetTheme(dark ? WindowTheme.Dark : WindowTheme.Light);
        win.SetTitleBarColor(dark ? Color.FromRgb(0x2A, 0x2A, 0x2B) : Color.FromRgb(0xF7, 0xF8, 0xFA));
        win.SetTitleBarTextColor(dark ? Color.FromRgb(0xE5, 0xE6, 0xEB) : Color.FromRgb(0x1D, 0x21, 0x29));
    }
}
