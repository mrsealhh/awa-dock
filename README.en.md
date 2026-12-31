<p align="center">
  <img src="docs/assets/icon.png" width="104" alt="AwaDock icon" />
</p>

<h1 align="center">AwaDock</h1>

<p align="center">
  <b>A local-first, multi-agent AI coding workbench</b><br/>
  Bring OpenCode, Claude Code and Codex sessions into one freely arrangeable desktop workbench:<br/>
  side-by-side conversations, live diffs, Git operations, workspace files and turn snapshots in a single window.
</p>

<p align="center">
  <a href="README.md">简体中文</a> | <a href="README.en.md"><b>English</b></a>
</p>

<p align="center">
  <img alt=".NET" src="https://img.shields.io/badge/.NET-10%20%2F%20C%23-512bd4?style=flat-square" />
  <img alt="AwAUI" src="https://img.shields.io/badge/AwAUI-0.3.8-1b6fc9?style=flat-square" />
  <img alt="platform" src="https://img.shields.io/badge/platform-Desktop%20%7C%20WebAssembly-0f766e?style=flat-square" />
  <img alt="tests" src="https://img.shields.io/badge/tests-1174%20core%20%2B%20618%20headless%20UI-22a06b?style=flat-square" />
  <img alt="ACP" src="https://img.shields.io/badge/ACP-v1%20stdio%20JSON--RPC-1f6b52?style=flat-square" />
  <img alt="NativeAOT" src="https://img.shields.io/badge/NativeAOT-~22%20MB-d97706?style=flat-square" />
  <img alt="license" src="https://img.shields.io/badge/license-MIT-f0a24a?style=flat-square" />
</p>

> **Windows portable build (NativeAOT single file, ~22 MB, no installer)**: <https://github.com/mrsealhh/awa-dock/releases/latest/download/AwaDock.exe><br/>
> **Product homepage (Windows portable build, features and screenshots)**: <https://mrsealhh.github.io/awa-dock/><br/>
> **Online demo (offline WebAssembly demo in the browser, no install)**: <https://mrsealhh.github.io/awa-dock/app/><br/>
> **Direct link to the dark Agent Hub demo**: <https://mrsealhh.github.io/awa-dock/app/?dark=1&tool=agents&fresh=1><br/>
> Current version: **v3.0.4** · [Changelog](CHANGELOG.md)

![AwaDock desktop · light main view](docs/assets/screenshot-light-main.png)

---

## Why AwaDock

AwaDock is built for developers who run more than one AI coding agent at a time. It does not replace your agent CLI or take over your model accounts; it brings local agent output, tool calls, permission requests and code changes into one freely arrangeable workbench.

| Everyday problem | How AwaDock helps |
| --- | --- |
| Running two or three AI tasks means juggling terminal windows and losing track of what each one is doing | **Windowed workbench**: one window per session with an arbitrary nested split-tree dock (drag onto a target window's top / bottom / left / right / center to preview a drop guide and auto-split), 7 layout templates, floating panels, edge snapping and resizable splits |
| Terminal output scrolls away and tool results or diffs are hard to revisit | **Structured conversation stream**: thinking, Markdown answers, tool cards, unified diffs, token usage and sub-agent sessions are rendered consistently and streamed live |
| Each agent speaks a different event format, so there is no unified view | **Real ACP client**: connects to local `opencode acp` by default, switches to ACP for Claude Code / Codex when an adapter is detected, and otherwise falls back to the built-in JSONL parser |
| Worrying that source code, keys or conversations are uploaded somewhere | **Local-first**: the desktop app runs only through CLIs on your machine and reuses each CLI's own login state; an optional API Key is stored only in the system credential manager, never as plaintext, and no code is uploaded; the browser build is an offline demo |
| A bad edit or derailed conversation is hard to undo | **Time Travel turn snapshots**: saves a workspace snapshot after each turn, previews per-file diffs, and restores code, conversation or both with an automatic backup first |
| Too many tools get exposed to the model at once | **Capability Library + Tool Hub**: install MCP / Skills / Plugins packs on demand; aggregate discovered tools, pin them within a budget and export a capability manifest and `tool_search` spec |
| Checking branches, worktrees, hunks or commit history means going back to a terminal | **Built-in Git panel**: branch switching and creation, worktree management, commit graph, file-level hunk staging, commit details, commit messages and Fetch / Pull / Push |

---

## Core Features

### Windowed workbench

- **Arbitrary split-tree docking**: while dragging a docked or floating window over a target window, live 5-way guides (top / bottom / left / right / center) and a translucent drop preview appear; releasing splits the target directly (arbitrary nested horizontal / vertical splits with per-node ratios) without picking a template first.
- **Drag sessions straight from the sidebar**: drag an unopened or already-open (including minimized / floating) session row onto a stage zone to open, restore and split it, with a pointer label showing title / project / status; the session context menu also offers split left / right / top / bottom and open as floating.
- 7 main stage layout templates, one click from the top bar; "Arrange" picks the best layout for the number of visible windows.
- Session windows can be moved, resized, minimized and popped out as floating windows; drag to the left/right edge to snap to half screen, to the top to maximize, or to a 72 px corner zone for a quarter-screen slot; split trees and legacy template layouts persist per project across restarts.
- Layouts support 20-step undo / redo (`Ctrl+Z` / `Ctrl+Shift+Z` / `Ctrl+Y`, toolbar buttons and command palette); `Esc` cancels an in-progress drag and rolls back; double-click a splitter to reset it to the default ratio.
- Drag the title bar of a tiled window past 6 px to detach it into a floating window; drag splitters to adjust split ratios (22%–78%).
- The tab strip lists every open window, including minimized ones; closing a window view keeps the session in the sidebar so it can be reopened.
- Keyboard window switching: `Ctrl+Tab` / `Ctrl+Shift+Tab` cycles visible stage windows and `Alt+1..9` jumps to the Nth window; switching windows is not recorded in layout undo history.
- Right-side Changes / Git / Files / Extensions / Tools / Agent Hub / Token Usage panels follow the focused session and can be popped out into floating windows.
- Layout, theme, panel state, workspace, session history and window positions persist across restarts.

### Real ACP agents and session control

- Built-in ACP (Agent Client Protocol v1) stdio client over JSON-RPC 2.0; the desktop app connects to OpenCode with `opencode acp` by default.
- Handles `initialize`, `session/new`, `session/resume`, `session/prompt`, `session/cancel` and `session/update`; streams thinking, text, tool calls, diffs, tokens and cost.
- Follow-up messages resume the same external session through `session/resume`; saved sessions can be restored and continued after restart. The desktop app reuses live per-session ACP connections (max 3 / 90-second idle expiry / LRU eviction with active protection), keeps nearby connections alive after graceful cancellation, and automatically recreates + resumes them after transport loss.
- Model / thinking / mode chips above the composer switch configuration live via `session/set_config_option` and persist; ACP `available_commands_update` drives `/` slash-command buttons and filtered suggestions, merged and deduplicated with built-in `/model`, `/session`, `/retry`, `/reconnect` and other local commands with argument completion.
- Interactive permission approval: `session/request_permission` opens an approval card with the tool title, kind, command/path/diff summary and options (allow once / always allow / reject); stopping generation cancels pending requests. Only non-interactive `--agent-check` / headless runs fall back to auto-allow.
- Sub-agent tracking: listens for OpenCode `opencode/session/child_update` notifications and aggregates child session state, thinking, tool calls and output into sub-agent cards and the Agent Hub.
- Claude Code / Codex: when `claude-agent-acp` / `claude-code-acp` / `codex-acp` is detected, AwaDock starts it over ACP; otherwise it falls back to the one-shot JSONL path `claude -p --output-format stream-json` / `codex exec --json`. Set `AWADOCK_LEGACY_CLI=1` to force OpenCode back to the legacy JSONL path.
- Consistent offline demo backend on every platform: explore the full streaming workflow without installing any CLI; the browser and desktop builds share the same UI and state model.

### Conversation stream and diffs

- Pure C# Markdown subset renderer: headings, paragraphs, bold/italic, inline code, links, ordered/unordered lists, fenced code blocks, quotes, tables and rules, with streaming append support.
- Unified tool cards: normalizes tool names and extracts paths, commands, search terms and sub-agent task prompts; synthesizes display diffs and `+N −M` counts from `old_string/new_string`, `content`, patch text or `file_change`.
- Unified diff viewer with old/new line numbers and distinct colors for additions, deletions, hunks and file headers; shared by chat cards and the Changes panel.
- Live accumulation of input/output/cache/reasoning tokens, cost and request count; the chat header shows session totals and the Usage panel shows breakdowns and session rankings.

### Time Travel snapshots

- Automatically creates a snapshot after each turn and supports manual snapshots; keeps up to 30 snapshots per session.
- On desktop, snapshots and indexes are stored under `%LOCALAPPDATA%\AwaDock\time-travel`; capture limits are 300 files, 256 KB per file and 8 MB total, with oversized files skipped rather than overwritten.
- Shows per-file additions / modifications / deletions with line-level diff previews; supports "Restore code", "Restore conversation" or "Restore both".
- Writes a backup before restoring and applies code restores via temporary files plus atomic replacement; refuses to restore while a session is running, and conversation restore truncates to the turn boundary and clears pending permission requests and external session ids.
- The browser demo provides in-memory snapshots and a capability notice.

### Workspace files and multi-tab editor

- Presents workspace files as a collapsible folder tree (ignoring `.git`, `bin`, `obj`, `node_modules`, etc.) with expand / collapse, expand-all / collapse-all, path filtering that auto-expands matching parents, text / Markdown previews, inline previews for common raster images, and read-only previews for DOCX / XLSX / PPTX text, PDF metadata / text layer and audio / video container metadata (pure C# parsing, no macros or embedded scripts executed).
- Multi-tab editing with independent drafts, dirty dots and unsaved-close confirmation; supports creating, renaming and deleting files, plus creating folders, renaming folders and confirmed recursive folder deletion; folder operations keep open tabs, selection, previews, drafts and expansion state in sync and reject traversal, symlink / reparse-point escape, reserved names and invalid characters.
- File and folder moves: drag rows onto a folder row or the root drop zone (drag ghost, target highlight, `Esc` / `pointercancel` / focus-loss cancel, click suppression after drag), or use the row "Move to…" inline picker with filtering; moves sync file list, open tab paths, drafts, previews and expanded/selected folders, rejecting self/descendant moves, target conflicts, ignored folders, reserved names and reparse-point/symlink escape with no half-applied state.
- File tree speed: the store caches the directory tree and visible rows with precise invalidation on filter / expansion / file changes; the desktop host scans once through `DirectoryInfo.EnumerateFileSystemInfos` and skips common dependency / cache folders (`.venv`, `__pycache__`, `vendor`, `Pods`, `coverage`, etc.), reads content in one bounded 512 KB open; clicking a file immediately selects a loading tab before async content arrives, with cached line/meta scanning for large text previews.
- Editor productivity: inline find / replace bar (match count, wrap-around next / previous, case-sensitive and whole-word toggles, replace current / all preserving line endings) plus per-tab undo / redo history (bounded at 60 steps / 2 MB, preserved across tab switches, reset on reload or close); supports `Ctrl+F` / `Ctrl+H` / `Ctrl+Z` / `Ctrl+Y` / `Ctrl+Shift+Z` alongside existing `Ctrl+S` / `Ctrl+Shift+S` shortcuts.
- Content-version checks before saving; if the file changed on disk, a conflict banner offers reload from disk, overwrite or continue editing.
- Reuses workspace boundary validation (rejects `..` and absolute paths) with a 1 MB edit limit, 2 MB image limit, 512 KB preview truncation and binary protection.
- The desktop host writes UTF-8 without BOM atomically; the browser demo saves in memory and immediately reflects changes in the file list and preview.

### Git workflow

- Shows the current branch, local branches and filtering, with branch switching and creation.
- Worktree list, creation, removal and one-click switching of the active workspace; branch names and worktree paths are validated in Core against option injection and invalid input.
- Commit graph with graph prefixes and ref labels; click a commit for file stats and a patch preview.
- Per-file diff drawer supports hunk-level "Stage hunk" / "Unstage hunk"; stage, unstage all, commit message input and commit, Fetch, Pull (fast-forward only), Push and refresh.
- Surfaces busy state, result summaries and failure messages; the browser demo remains a read-only snapshot.

### Model and account center

- Built-in provider presets for OpenCode / Claude Code / Codex / Anthropic / OpenAI / DeepSeek / Ollama and custom providers.
- Accounts support CLI login / OAuth / environment variable references / API Key (secure storage): API keys are stored in the system credential vault with only reference metadata persisted, so preferences, toasts, logs and support bundles never contain plaintext; supports clearing a saved key, verifying credentials and cleanup when deleting an account (non-Windows hosts report unsupported clearly).
- Per-role model profiles for main chat / planning / sub-agent / commit (model / thinking / mode), applied to the current ACP session with one click and persisted to `awadock.profiles.v1`.
- Reference guards prevent deleting accounts still referenced by a profile; applying config to a real ACP session depends on the session returning matching `configOptions`, otherwise AwaDock updates the display and shows a notice.

### Extensions hub, MCP probing and Capability Library

- **MCP servers**: enable/disable, add and remove local or remote MCP entries with atomic writes to `opencode.json`, preserving `$schema` and unknown fields; the CLI reads the config on the next session or restart, and AwaDock does not host long-running MCP processes.
- **Real MCP probe**: probe one server or all servers via local stdio (no shell wrapper, environment expansion, 6-second timeout, process-tree cleanup) or remote Streamable HTTP (JSON / SSE, session headers, 2 MB limit), running `initialize → tools/list → resources/list → prompts/list` according to the server's advertised capabilities, reporting status, duration, tool / resource / prompt counts, server instructions and expandable details; partial list failures remain non-fatal notes.
- **Skills and Plugins**: discovers workspace and global skills with body previews; manages plugin enable/disable, add and remove.
- **Capability Library**: installs MCP / Skills / Plugins / Bundle packs on demand from built-in offline catalogs or custom HTTPS catalogs (7 built-in offline packs); downloads enforce SHA-256 verification with limits of 1 MB catalog, 2 MB pack, 1 MB per file, 16 files per pack and 200 packs per catalog; failed writes roll back files, `opencode.json` and the install manifest; install records are stored in `<workspace>/.awadock/capabilities.json`.
- **Trusted sources**: validates ECDSA P-256 / RSA-PSS catalog signatures and manages public-key fingerprints; unsigned or unknown-key catalogs show a warning and require explicit trust confirmation before install, tampered catalogs are rejected, and installed packs surface available catalog-version updates.

### Tool Hub

- Aggregates built-in local capabilities, discovered MCP tools, Skills and Plugins (deduplicated, up to 500 entries, descriptions truncated and sanitized).
- Search and ranking: separator/camel-case aware tokenization, layered scoring across exact name / prefix / substring / source / tags / description, Chinese substring matching and deterministic ordering.
- Budget control: pinned tools are capped by a configurable budget (default 12, range 1–50, persisted to `awadock.toolhub.v1`).
- Exports Markdown / JSON capability manifests and an OpenAI-style `tool_search` tool spec for on-demand tool exposure.
- **Workspace apply**: writes pinned tools into `.awadock/toolhub/manifest.json`, `tool-search-spec.json` and `.opencode/skills/awa-tool-search/SKILL.md` with one click (atomic writes, path / reparse-point validation, rollback on failure, applied / outdated status detection and one-click removal), so local agents can discover pinned tools and load more on demand via the `tool_search` guidance.
- **Local MCP tool gateway**: `AwaDock.exe tool-gateway --workspace <path>` exposes only one `tool_search` meta-tool over MCP stdio (JSON-RPC 2.0), letting agents discover pinned tools on demand via `tools/call`; the panel shows the launch command, a mergeable `opencode.json` `mcp.awadock-tool-gateway` snippet and a copy button.

### Multi-project workspace

- Titlebar project switcher and `ProjectHub`: pinned / recent projects, current marker, missing-folder warning, add local folder, inline rename, remove from list (without deleting files or sessions), open project folder and one-click jump back to the most recent project.
- `ProjectRegistry` persists `awadock.projects.v1`; opening a project switches the workspace and refreshes Git / files / extensions / capability-library caches, restores that project's last session or creates a new one; the sidebar groups all sessions by project with per-project new-session actions.
- Sidebar session organization: quick filter with multi-token AND matching across title / project name and path / backend / localized status / archived state (case-insensitive), match count, clear button and no-match empty state; session context menu pin / unpin (`awadock.sidebar.pins.v1`, pinned sessions sort first in their group with a star badge); collapsible project groups with count badge (`awadock.sidebar.collapsed.v1`), auto-expanded while filtering without overwriting the stored state.

### Interactive terminal and quick open

- Persistent PowerShell interactive terminal on desktop: line-by-line input, live output, up/down history, Ctrl+C interrupt, Ctrl+L clear, cwd and connection status, stop/clear buttons and process-tree cleanup; Ctrl+backtick focuses the terminal.
- `Ctrl+P` workspace quick open (fuzzy path matching, recently/currently opened first) and full-text content search: skips binary/ignored paths, bounded size/results, cancellable; Enter opens a file or jumps to and highlights the matched line.

### First-run onboarding

- Three-step onboarding: choose or add a project folder, detect local OpenCode / Claude Code / Codex CLI, start the first session; supports skip-for-now, reopening from Settings and `--skip-onboarding`.
- Missing projects can be relocated from ProjectHub / the sidebar, migrating sessions and per-project layouts.

### Sessions, search and command palette

- Rename, delete, archive/unarchive sessions; export as Markdown or JSON with AOT-safe serializers.
- Session fork: use "Fork from here" on any user / assistant message, or the session context menu "Create branch session" / command palette `session.fork` to duplicate the whole session (even empty); copies the history prefix, configuration and fresh item IDs while clearing external session binding, recovery state and usage, leaving the source session (even while running) untouched.
- Global search (`Ctrl+K`) across session titles, message bodies, tool output, diffs and commands, ranking title matches first.
- Command palette (`Ctrl+Shift+P`) covers layouts, panels, theme, refresh, new / window-switch commands, workspace and help actions; an empty query shows "Recent" first (up to 6 entries persisted at `awadock.palette.recent.v1`), common commands show real shortcut badges and recent matches are boosted while searching.
- `F1` opens the searchable shortcut help center grouped into global & navigation, workbench & layout, terminal & panels, files & editor, sessions and mouse gestures, with multi-token filtering, clear button and no-match empty state; `Esc` closes only the help center without dismissing other dialogs.
- Sessions persist under `awadock.sessions.v1`; each session keeps the latest 60 messages with oversized text trimmed.

### Local slash commands and model selection

- Built-in `/model`, `/mode` and `/thinking` list and switch the ACP `configOptions` model / session mode / reasoning effort by value, name or 1-based index (exact → unique prefix → unique substring; ambiguity lists candidates, no match lists available options); switching reuses `session/set_config_option` and updates model display plus Toast/Notice.
- Built-in `/session [info|rename <title>|archive|export]`, `/new`, `/stop`, `/retry`, `/reconnect` and `/help`: local commands add no user bubble, do not overwrite the title and do not invoke the Agent; commands disallowed while running prompt to `/stop` first; unknown `/xxx` and plain text still go to the Agent.
- Typing `/` merges built-in commands with Agent-advertised commands (built-in first, deduplicated, built-in/Agent badges); `/model`, `/mode`, `/thinking` and `/session` provide argument suggestions, current markers and arrow-key / Enter selection, with `Esc` to dismiss and IME composing protection.

### Session interruption recovery, retry and reconnect

- Persists the last prompt, interruption flag, recovery notice and connection state: after an app restart or crash, a previously `Running` session restores as `Idle`, is marked interrupted and gets a one-time local notice; old session JSON stays compatible; `LastPrompt` never enters logs or SupportBundles.
- Chat pane adds a recovery banner and connection pill (Disconnected / Connecting / Connected / Connection Lost) with "Retry Last", "Reconnect" and "Dismiss" actions; the command palette exposes `session.retry` / `session.reconnect`, mirrored by `/retry` and `/reconnect`.
- `RetryLastTurnAsync` reuses the last prompt without duplicating the user bubble or overwriting the title; `ReconnectSessionAsync` uses the optional `IAcpConnectionControlHost` to check and rebuild the connection and restore `configOptions`, while legacy hosts degrade to automatic reconnect on the next send with a clear notice.
- Failures are classified into cancelled / connection / timeout / auth / quota / missing CLI / config / unknown with retry and reconnect advice; diagnostics record redacted recovery events without prompts or secrets.

### Layout freedom, focus mode and tool popouts

- Drag the left sidebar (default 272px, 220–420px), right tool dock (default 348px, 280–560px) and bottom terminal (default 236px, 120–520px) edges, nudge with arrow keys (Shift accelerates), double-click / Home to reset and `Esc` / `pointercancel` to cancel; sizes persist via `awadock.layout.*` and reset with interface preferences.
- Focus mode: titlebar toggle, command palette `view.focus` or statusbar exit pill hides sidebar / right rail / bottom panel without mutating the underlying open state; exit or `Esc` restores the exact previous layout.
- Compact density: standard / compact in Settings → Appearance or command palette `view.compact`, stored in `awadock.ui.compact.v1`, compressing titlebar / sidebar / messages / tool cards / statusbar spacing and type.
- All 8 right-side tools (Changes / Git / Files / Agents / Extensions / Tools / Usage / Terminal) can pop out into dockable floating windows: `WindowKind` adds Files / Extensions / Tools with old layout JSON compatibility; dragging the right dock header can also detach a floating window, which supports free move / split docking / snapping / maximize / minimize / close / undo-redo.
- The titlebar "Arrange" button stays single-line (`white-space: nowrap`, `min-width: max-content`); a clear sidebar collapse button and right dock collapse title/aria were added.

### Conversation interaction improvements

- Default collapse: tool calls (Diff / shell commands / regular tools) and thinking blocks show only a summary header by default; click the header to expand/collapse. Collapsed bodies are not rendered; expansion state survives streaming; the existing 1200-char / 16-line inner folding remains when expanded.
- Per-session subagent entry: a slim subagent tab on the right edge of every ChatPane (count plus running indicator) opens a session-scoped drawer with status, prompt, output, duration and tokens for that session's subagents; closes on Esc / close button / session switch and works in main tiles, internal floats and detached session windows.
- Image file copy: Files preview adds "Copy Image" (decode original bytes to Bitmap and call the system clipboard image API) and "Copy File" (validated workspace image file list to clipboard); localized success/failure toasts, safe fallback when clipboard is unavailable, and original image bytes are included in preview cache accounting and memory trim.

- Running message queue: messages sent while a session is running are queued FIFO above the composer with remove/clear controls; the next turn starts automatically when the current one finishes; Stop / delete / archive / exit clear the queue.
- Cross-session @ mentions: the composer `@` button or typing `@` opens a session picker (running sessions first, filter by title/project); choosing a session sets a target chip and routes the message to it — queued if the target is running, started immediately if idle — with cancel/reselect support.
- Link/address copy and selection copy: message bodies are selectable; Markdown links open externally; right-click context menus copy selected text, copy/open links, copy code blocks, copy whole messages and extract addresses (URL / mailto / Windows / UNC / absolute paths).

### Custom window chrome, tray quick panel and corner docking

- Custom window appearance: the desktop app uses `WindowDecorations.None` with a single custom-drawn titlebar, removing the native titlebar; supports titlebar drag, double-click maximize/restore, minimize / maximize-restore / close and edge/corner resize. Settings → Appearance adds three "Window appearance" cards (Mica glass / Acrylic / Solid classic), follows light/dark theme and persists to `awadock.window.style.v1`; unsupported materials fall back to solid, with rounded corners and light glass layering for readability.
- Corner docking and pinning: a titlebar dock popover offers 2×2 corner cards / undock / always-on-top; supports top-left / top-right / bottom-left / bottom-right docking with multi-monitor, negative-coordinate, work-area and DPI clamping; `awadock.window.corner.v1` and `awadock.window.topmost.v1` persist across restarts and reset with interface preferences; the command palette exposes snap / undock / topmost / window style commands.
- Persistent system tray: dedicated Windows STA thread + `Shell_NotifyIconW` using the current exe icon; left click shows/restores/activates the main window, handles `TaskbarCreated` re-registration, and performs `NIM_DELETE` + thread/icon cleanup on exit; safely degrades on Browser / headless / non-Windows.
- Tray right-click card quick panel: a singleton borderless AwAUI Acrylic window (closes on deactivate / `Esc`) with logo, version, project and status, show main / new session / focus mode / theme toggle, three window style cards, 2×2 corner docking / undock / always-on-top, recent sessions and settings / exit; positioned and clamped across monitors and DPI scales near the cursor/work area.
- Refreshed app icon: `assets/app.ico` is regenerated in multi-size 16–256 from the current `assets/icon.png` for exe / window / taskbar / tray; in-app titlebar and About brand logos use the current icon too.
- All tool windows detachable: Changes / Git / Files / Agents / Extensions / Tools / Usage / Terminal can detach from the right dock header, terminal header, internal floating tool header or `--detach-tool <tool>` into independent OS windows with free movement, edge/corner resizing, taskbar presence, re-docking and runtime cleanup; hosts without multi-window support safely fall back to internal floating windows.

### Performance and memory optimization

- Chat panes render only the latest 60 messages by default; a top "Show earlier N messages" button loads older history in batches while preserving the scroll anchor; switching / reopening a session resets the window, and hidden messages remain in the store for persistence / search / fork / export.
- Tool inputs / outputs over 1200 characters or 16 lines collapse to an 800-character / 12-line preview by default, with per-item expand / collapse state preserved during streaming.
- Memory pressure: ACP connection pool capped at 3 connections / 90-second idle expiry (20-second sweep, LRU eviction, active protection); dormant session memory history trimmed to the latest 60 items with hidden counts kept consistent; editor undo history 60 steps / 2 MB; terminal output 1500 lines; closing tabs / switching workspaces releases history and preview caches.
- Render cache budgets and lifecycle trimming: AwAUI render caches are capped at 32 MiB GPU total / 16 MiB GPU image / 8 MiB GPU layer / 16 MiB raster image / 4 MiB glyph; losing focus schedules a non-aggressive trim after 3 seconds, minimizing schedules an aggressive trim after 2 seconds, and continued background idle trims every 60 seconds; activation or restore cancels stale plans, with safe no-op fallback on Browser and headless hosts.
- Diagnostics adds a "Memory & cache" card (including retained decoded-image cache usage / budget) with an "Release cache now" button: trims idle non-running session history (latest 160), editor history / search matches, image / document previews, excess terminal lines, workspace search / Time Travel caches, idle ACP connections and render caches (`UIHost.TrimMemory(true)`), returning a release summary and writing a redacted diagnostic log without deleting persisted sessions / projects / drafts / credentials.
- File tree virtualization for large directories: above 80 rows only the viewport plus 6 overscan rows are mounted (max 64 rows per window) with top/bottom spacers preserving scroll height; scroll offsets only trigger a rebuild when the window bounds change; filtering, expanding/collapsing, clearing filters and large folder expansion recompute and clamp offsets while preserving click, drag-move, root drop zone and inline row actions; small trees remain fully rendered.

### Diagnostics, notifications and auto-update

- Diagnostics log keeps a 500-entry ring buffer recording toasts, agent turns / permission waits, file saves and more; filter by level / source / keyword, export as Markdown / JSON or clear.
- **Support bundle**: generate a redacted Markdown / JSON / ZIP support bundle (ZIP contains `bundle.md`, `bundle.json`, `manifest.json` and SHA-256 checksums) with app / system / workspace summary, session / extension / model / capability counts, recent errors and warnings and bounded log entries, plus extra credential redaction, PEM private-key redaction, high-entropy secret detection, user-home username masking and length truncation; preview, copy and save to the local Documents folder inside the panel.
- Automatic redaction covers Bearer tokens, common key prefixes such as `sk-` / `ghp_` / `github_pat_`, and fields such as `password` / `authorization` (including quoted values).
- Desktop notifications on agent completion / failure via a hidden PowerShell `NotifyIcon` balloon on Windows; the toggle persists to `awadock.notify.enabled.v1`, and non-Windows or failure cases degrade safely and log.
- In-app auto-update (desktop): discovers the latest tag through the GitHub `releases/latest` web redirect by default (no longer dependent on the unauthenticated REST API's 60 requests/hour rate limit), constructs `AwaDock.exe` / `SHA256SUMS.txt` URLs and verifies downloads; only uses the API for richer metadata when `GITHUB_TOKEN` / `GH_TOKEN` is provided. Failed background checks retry with exponential backoff (from 1 minute, capped at 30 minutes), then poll every 4 hours after success; when a new version appears, a persistent top update banner offers "Download Update & Auto-Restart", "Details" and "Later" (or "Restart & Install" once downloaded) alongside sidebar/settings notices; SHA-256 verification, standalone PowerShell backup/replace/restart with rollback, skip version, disable auto-check, HTTPS-only and the 512 MB cap remain.

### Themes, localization and accessibility

- Light and dark themes ("clear daylight" / "midnight graphite"): crisp white surfaces and low-glare graphite with system blue accents; unified radius / spacing / motion tokens, contrast corrections, accented window active states, slim scrollbars, hover / active / focus-visible feedback and `prefers-reduced-motion` / `prefers-contrast` fallbacks.
- Settings search: multi-token (AND, case-insensitive) search across the full catalog of appearance / workspace / models & accounts / updates / shortcuts / about entries, covering zh-CN and en-US titles, summaries and keywords; the settings dialog shows a results list, tab match badges, empty state and clear button, clicking or Enter jumps to the matching tab, and Esc clears search first.
- Safe reset: the About tab provides a two-step "Reset interface preferences" action that resets theme/language, panels and layout, sidebar filter/pins/collapse, recent palette commands and the current project layout with persistence while preserving sessions, projects, file tabs/drafts, model profiles, accounts/credentials, onboarding and auto-update preferences.
- Simplified Chinese / English switching: a 1,779-entry AOT-safe string table with full zh/en parity and placeholder-consistency tests; zh-CN is the default, and switching in settings applies immediately and persists to `awadock.lang.v1`.
- Shell, settings, command palette, session dialogs and primary panels are localized; some Core-generated messages remain Chinese-first (see Known Limitations).
- Clickable elements expose `role="button"`, `tabindex`, `aria-label` / `title`; includes `:focus-visible` and `prefers-reduced-motion` fallbacks.

---

## Screenshots

| Dark · side-by-side + Agent Hub | Light · default workbench |
| --- | --- |
| ![Dark Agent Hub](docs/assets/screenshot-dark-agents.png) | ![Light main view](docs/assets/screenshot-light-main.png) |

| Quad grid · multiple sessions + Git window | Floating window · right panel popped out |
| --- | --- |
| ![Quad grid](docs/assets/screenshot-dark-quad.png) | ![Floating window](docs/assets/screenshot-dark-float.png) |

| Settings & About | Browser · WebAssembly offline demo |
| --- | --- |
| ![Settings](docs/assets/screenshot-dark-settings.png) | ![Browser light](docs/assets/screenshot-browser-light.png) |

> Screenshots were captured on earlier versions (v1.0.1 / v1.1.0); demo session content, tokens and costs are fictional sample data from `DemoCatalog` (see [THIRD-PARTY-NOTICES.md](THIRD-PARTY-NOTICES.md)). Real ACP session data comes entirely from the local agent CLI process.

---

## Quick Start

**Requirements**: .NET SDK **10.0** (current builds use `10.0.402`). The desktop app runs on Windows / macOS / Linux; the release script currently produces a Windows x64 NativeAOT single file.

```powershell
# 1. Clone
git clone https://github.com/mrsealhh/awa-dock.git
cd awa-dock

# 2. Run the desktop app (Debug, includes F12 DevTools)
dotnet run --project src\AwaDock.Desktop\AwaDock.Desktop.csproj

# 3. Run all tests (1174 core + 618 headless UI = 1792)
dotnet test AwaDock.slnx

# 4. Publish the NativeAOT single file (Windows x64 -> artifacts\AwaDock.exe and SHA256SUMS.txt)
powershell -File scripts\release-desktop.ps1

# 5. Run the browser build (WebAssembly) locally
dotnet publish src\AwaDock.Browser\AwaDock.Browser.csproj -c Release -o artifacts\browser
python -m http.server 8080 --directory artifacts\browser\wwwroot
```

> Serve the browser build over HTTPS or `localhost`; if your static server does not handle `.br` / `.gz` precompressed files, configure it to serve the uncompressed copies.

Desktop arguments and browser query parameters share the same parser:

| Desktop argument | Browser query | Purpose |
| --- | --- | --- |
| `--dark` / `--light` | `?dark=1` / `?light=1` | Select theme |
| `--tool changes\|git\|files\|extensions\|tools\|agents\|usage` | `?tool=agents` | Open the matching right panel |
| `--layout single\|cols2\|cols3\|quad\|rows2\|left-stack\|left-right-stack` | `?layout=quad` | Apply a layout template |
| `--scene quad\|float\|terminal` | `?scene=quad` | Preset a showcase scene |
| `--active demo-auth\|demo-worktree\|demo-review` | `?active=demo-review` | Focus a session |
| `--size 1560x960` | — (uses the browser window size) | Desktop logical window size (default 1400×840) |
| `--settings` / `--bottom` / `--no-right` / `--no-sidebar` | `?settings=1` / `?bottom=1` / `?panel=0` / `?sidebar=0` | Other direct states |
| `--fresh` | `?fresh=1` | Ignore saved preferences and start with the default layout |

---

## Product Guide

### Connect agents

1. Confirm the CLI is available and signed in: `opencode --version` (OpenCode supports ACP natively via `opencode acp`).
2. Start AwaDock and click the workspace card in the top bar to pick a repository folder (the desktop app opens a native folder picker; it can also be changed in Settings & About → Workspace).
3. Create a session and pick **OpenCode / Claude Code / Codex** from the backend list on the left or the backend chip in the composer; OpenCode is the desktop default and Demo is an offline demo backend.
4. Type a task and send it: AwaDock starts the local agent process and streams results back over ACP or the JSONL fallback.

| Backend | Transport and command | Supported capabilities |
| --- | --- | --- |
| **OpenCode** | **ACP**: `opencode acp` (JSON-RPC 2.0 over stdio) | Capability negotiation; `session/new` / `session/resume`; streaming text and thinking; tool calls and diffs; permission requests; tokens and cost; session titles; sub-agent sessions; model / thinking / mode config and slash commands |
| **Claude Code** | Uses **ACP** when `claude-agent-acp` / `claude-code-acp` is detected; otherwise falls back to `claude -p --output-format stream-json --verbose --permission-mode bypassPermissions [--resume <id>] "<prompt>"` | Same ACP capabilities; the fallback parses `system(init)` / `assistant(content)` / `user(tool_result)` / `result(usage,total_cost_usd)` |
| **Codex** | Uses **ACP** when `codex-acp` is detected; otherwise falls back to `codex exec --json --skip-git-repo-check "<prompt>"` | Same ACP capabilities; the fallback parses `thread.started` / `item.*` / `turn.completed(usage)` / `turn.failed` |

> Models and accounts come from each CLI's own configuration; AwaDock stores no plaintext keys, and an optional API Key is kept only in the system credential manager. If the selected CLI is not installed, the composer still works by falling back to the offline demo script with an in-chat notice. Headless self-check on desktop: `.\artifacts\AwaDock.exe --agent-check opencode` writes `%TEMP%\awadock-agent-check.log`.

### Workspace and file editing

- Switch workspaces from the top bar; the workspace Files panel shows a collapsible folder tree and previews text, Markdown, common raster images and document metadata.
- Click a file to open it in the multi-tab editor; drafts and undo / redo histories are independent per tab, `Ctrl+S` saves the active tab and `Ctrl+Shift+S` saves all. Folder rows expose expand / collapse and actions to create files or folders, rename and recursively delete with confirmation.
- `Ctrl+F` / `Ctrl+H` opens the inline find / replace bar (case-sensitive, whole word, next / previous, replace all); `Ctrl+Z` / `Ctrl+Y` / `Ctrl+Shift+Z` undoes / redoes text edits.
- Drag file / folder rows onto a folder row or the root drop zone to move them, or use the row "Move to…" inline folder picker; `Esc` cancels a drag and open tabs, drafts and expansion state follow the move.
- Saves validate the disk content version first; external changes open a conflict banner where you can reload, overwrite or keep editing.
- File / folder rename and delete are direct operations with no recycle bin, so use them with care.

### Sidebar and session organization

- Type in the sidebar filter to narrow sessions by title, project, backend or status; press `Esc` or click clear to restore all sessions, with an explicit empty state and clear action when nothing matches.
- Use the session context menu to pin / unpin a session; pinned sessions sort first in their project group with a star badge.
- Click the chevron on a project header to collapse / expand its session list while keeping a session-count badge; filtering auto-expands matching collapsed groups and clearing the filter restores their previous collapsed state.

### Slash commands and session recovery

- Type `/` in the composer to browse built-in and Agent commands: `/model` picks a model, `/mode` a session mode, `/thinking` a reasoning effort, `/session` shows or renames / archives / exports the session; `/stop` interrupts the running turn, `/retry` resends the last request, `/reconnect` reconnects the current ACP session and `/help` lists every command.
- `/model` and friends support argument suggestions with arrow-key / Enter selection; switching is applied through ACP `session/set_config_option` and updates the displayed model.
- After a cancelled, timed-out, disconnected or crash-interrupted turn, the chat pane shows a recovery banner: "Retry Last" resends the last prompt, "Reconnect" rebuilds the ACP connection and resumes the session, and "Dismiss" hides the notice only; the connection pill shows Disconnected / Connecting / Connected / Connection Lost.
- A successful reconnect with an existing external session restores session configuration with a notice; legacy hosts explain that the next message will reconnect automatically. Sessions interrupted by an app restart keep their history, show an Interrupted marker and never stay stuck in Running.
- Use "Fork from here" on any user / assistant message, the session context menu "Create branch session" or command palette `session.fork` to branch the current history without touching the source session.
- The settings dialog search bar finds settings across tabs (theme, language, updates, models & accounts, reset and more); click a result or press Enter to jump, Esc clears the search. "Reset interface preferences" on the About tab asks for confirmation, restores default UI preferences and keeps sessions, projects, file drafts, model profiles and account credentials.
- Background update checks discover the latest release via the GitHub Releases web redirect (no API login needed), retry automatically with backoff on failure and poll every 4 hours; a new version shows a top banner with "Download Update & Auto-Restart" or later.
- Drag the sidebar, right tool panel and bottom terminal edges to resize (double-click resets); titlebar toggle or command palette `view.focus` enters focus mode and `Esc` restores it; switch standard / compact density in Settings → Appearance or with `view.compact`.
- The popout button in the right tool header turns any tool (including Files / Extensions / Tools) into a dockable floating window; dragging the right dock header also detaches it. Panel sizes, focus mode and compact density reset with "Reset interface preferences".
- Long chats load older history in batches via the top "Show earlier N messages" button, and long tool output can expand / collapse; the Diagnostics "Memory & cache" card shows managed memory / cache counts with a "Release cache now" button for session messages, history, previews, terminal and idle ACP connections.

### Time Travel

- Open the Time Travel panel to browse turn snapshots and preview per-file changes for a selected snapshot.
- Choose the restore scope (code / conversation / both); affected files are backed up automatically before restoring.
- Restores are blocked while a session is running; stop the current turn first.

### Extensions, MCP and Capability Library

- Manage MCP servers, Skills and Plugins in the Extensions hub; changes are written to workspace `opencode.json` while preserving unknown fields.
- Use "Probe" to check whether an MCP server connects and how many tools it exposes; probing temporarily starts a local process or requests a remote URL, results are not persisted, and changing the config invalidates them.
- In the Capability Library tab, install packs from the built-in offline catalog or a custom HTTPS catalog; contents and write paths are validated, and uninstalling cleans up the install manifest.

### Tool Hub

- The Tools panel aggregates currently discovered MCP tools, Skills, Plugins and built-in capabilities.
- Search by name, source, tag or description, then pin the tools you need within the configured budget.
- Copy or export a Markdown / JSON capability manifest and `tool_search` spec to use as an agent prompt or on-demand loading manifest.

### Models and accounts

- Maintain provider presets, account references and per-role default models under Settings & About → Models & Accounts.
- Accounts can record the CLI login type, OAuth note or environment variable name; API Keys are saved through the system credential vault while preferences and diagnostics keep only reference metadata, never plaintext.
- Applying a role profile to the current session sends it through ACP `session/set_config_option`; sessions without that capability only update their display and show a notice.

### Shortcuts

| Shortcut / gesture | Action |
| --- | --- |
| `Enter` / `Shift + Enter` | Send message / new line in the composer |
| `Ctrl + K` | Global search (titles / messages / tool output / diffs / commands) |
| `Ctrl + P` | Workspace quick open and full-text search |
| `Ctrl + Shift + P` | Command palette |
| `F1` | Open the searchable shortcut help center |
| `/` (at start of composer) | Open built-in + Agent slash commands and argument suggestions |
| `Ctrl + Tab` / `Ctrl + Shift + Tab` | Cycle visible stage windows |
| `Alt + 1..9` | Activate the Nth visible stage window |
| `Ctrl + \`` | Expand and focus the bottom terminal |
| `Ctrl + S` / `Ctrl + Shift + S` | Save the active editor tab / save all (in the editor) |
| `Ctrl + F` / `Ctrl + H` | Find / replace (in the editor) |
| `Ctrl + Z` / `Ctrl + Y` / `Ctrl + Shift + Z` | Undo / redo (layout history outside inputs, text history in the editor) |
| `Esc` | Cancel drag / clear sidebar filter / close find bar, palette, help or menu |
| Drag title bar or sidebar session row | Move a floating window / dock a session into a stage drop zone |
| Drop on edge / corner | Snap to left/right half, maximize at the top, or snap to a quad corner |
| Drag / double-click splitter | Adjust split ratios / reset to 0.5 |
| Click tab × | Close the window view while keeping the session in the sidebar |

---

## Architecture and Tech Stack

AwaDock is built from scratch in **pure C# + AwAUI 0.3.8**, with no WebView shell and no XAML. The desktop app publishes as a NativeAOT single file and the browser app runs offline as WebAssembly; both share the same UI core and business logic.

```
┌──────────────────────────── AwaDock.Core (pure C#, no UI / no third-party deps) ──────────────────────┐
│ DockEngine / DockState / DockJson     MarkdownLite     DiffUtil     GitCatalog / GitCommands / GitPatch │
│ AgentEventParser (OpenCode / Claude / Codex)   ToolPresenter   DemoCatalog   Localization (1,779 keys) │
│ SessionExport / SessionSearch   TimeTravel   WorkspaceFiles / Operations   ModelProfiles               │
│ ExtensionsCatalog / McpProtocol / CapabilityLibrary   ToolHub   DiagnosticsLog   UpdateLogic           │
└───────────────────────────────────────────────────────────────────────────────────────────────────────┘
                    ▲ referenced by both UI and hosts
┌──────────────────────────── AwaDock (shared UI core, .awaui + CSS, AOT-safe) ──────────────────────────┐
│ AppStore (State<T> reactive stores: Dock / Sessions / Git / Terminal / Time Travel / Files / Profiles / │
│           Extensions / Diagnostics / Preferences)   IHostServices                                      │
│ MainView.awaui (titlebar · sidebar · tabs · stage · floating windows · snap preview · splitters ·      │
│                 right rail · bottom panel · settings · command palette)                                │
│ ChatPane · TimeTravelPanel · MarkdownView · DiffView · GitPanel · ChangesPanel · AgentsPanel           │
│ FilesPanel · ExtensionsPanel · ToolHubPanel · ProfilesPanel · DiagnosticsPanel · TerminalPanel         │
└───────────────────────────────────────────────────────────────────────────────────────────────────────┘
        ▲                                                    ▲
┌───────┴──────────────────────┐              ┌───────────────┴─────────────────────────┐
│ AwaDock.Desktop (NativeAOT)   │              │ AwaDock.Browser (WebAssembly)            │
│ DesktopHostServices:         │              │ DemoHostServices: offline demo, no local  │
│ · local CLI processes / ACP   │              │ processes; shares all pages / state /     │
│ · files / Git / Time Travel   │              │ styles with desktop                        │
│ · extensions / MCP / library  │              │                                          │
└──────────────────────────────┘              └─────────────────────────────────────────┘
```

### Project layout

```
awa-dock/
├─ src/
│  ├─ AwaDock.Core/       Layout engine / agent parsing / ACP protocol / Markdown / Diff / Git / sessions /
│  │                      Time Travel / workspace files / model profiles / extensions & MCP / Capability
│  │                      Library / Tool Hub / diagnostics / localization / update logic
│  ├─ AwaDock/            Shared UI: Pages / Components(.awaui) / Stores / Services / Styles
│  ├─ AwaDock.Desktop/    Desktop host: NativeAOT, local CLI / ACP client, files & Git, notifications/update
│  └─ AwaDock.Browser/    WebAssembly host: Program + wwwroot (index.html / main.js / fonts / icons)
├─ tests/
│  ├─ AwaDock.CoreTests/  1174 core tests: layouts / parsers / Markdown / Diff / Git / files / Time Travel /
│  │                      model profiles / extensions / MCP / Capability Library / Tool Hub / diagnostics /
│  │                      localization / security regressions
│  └─ AwaDock.Tests/      618 AwAUI.Headless integration tests (real MainView mount, simulated clicks/input)
├─ scripts/              release-desktop.ps1 (NativeAOT) · deploy-browser.ps1
├─ tools/                make_icon.py · screenshot-desktop.ps1 · ui-drag-test.ps1
├─ docs/assets/          Screenshots and icons
├─ assets/               app.ico / icon.png
└─ LICENSE · THIRD-PARTY-NOTICES.md · CHANGELOG.md
```

### How AwaDock uses AwAUI

- **Pure C# `.awaui` single-file components**: `AwAUIMarkupBuiltInNamespaces=none`, compiled at build time by `AwAUI.Markup` through Roslyn source generation; no XAML and no WebView shell.
- **Design tokens**: `AwAUI.Shadcn` / `AwAUI.Tailwind` register themes, while `Styles/app.css` defines the full component styling and design tokens with no external CSS runtime.
- **Fine-grained reactivity**: `State<T>` / `State<T>.Update` drive layout, per-session streams, usage, Git, terminal output and preferences; `Reactive.Effect` keeps conversations scrolled; `Ref<Element>` + `GetBoundingClientRect` convert pointer coordinates into normalized layout ratios.
- **Native interaction**: `@onpointerdown/@onpointermove/@onpointerup/@onpointercancel`, pointer capture, `KeyEvent`, `InputEvent`; platform differences are injected only in hosts via `Platform.Preferences`, `Platform.Files.PickFolderAsync`, `Platform.Launcher.LaunchUriAsync`, etc.
- **Headless testing**: `UIRoot.Mount(MainView)` + `Input.DispatchClick` cover 618 real interaction scenarios; `AwAUI.DevTools` is referenced only in Debug and trimmed from AOT Release builds.

---

## Security and Privacy

- **Local-first**: the desktop app only runs agent CLIs the user has installed and signed in to; models and accounts stay in each CLI's configuration, and AwaDock stores no OAuth tokens or plaintext secrets. An optional API Key is written only to the system credential manager and referenced by metadata; preferences, toasts, logs and SupportBundles never contain plaintext.
- **Offline demo**: the browser build is a pure front-end WebAssembly offline demo; it starts no local processes and does not connect to local CLIs. Demo data is fictional `DemoCatalog` content.
- **Update verification**: auto-update downloads over HTTPS only, verifies the GitHub asset digest (falling back to `SHA256SUMS.txt`), re-checks the local file's SHA-256 before install, enforces a 512 MB limit, backs up before replacement and rolls back on failure.
- **Capability pack verification**: the Capability Library accepts HTTPS catalogs and downloads only (redirects ≤3, 8-second timeout), enforces SHA-256 verification, restricts writes to safe paths under `.opencode/skills` and `.opencode/commands`, and rejects traversal, absolute paths and reparse points.
- **Path and input boundaries**: workspace file read/write, Time Travel snapshot restore, Git branch names and worktree paths are all boundary- and injection-checked; ACP `fs/read_text_file` rejects reparse points / ADS / device names and is capped at 4 MB.
- **External links**: the desktop app allows only `http` / `https` when opening external links, preventing custom protocols from launching local programs.
- **Diagnostics redaction**: the diagnostics log and exports redact Bearer tokens, common key prefixes and password fields.
- **Audit hardening**: starting with v1.6.0, modules such as ACP, Time Travel, updates, Git, model config and diagnostics redaction received an independent audit plus regression tests (the full report is kept locally and is not distributed in the repository).

---

## Testing and Quality

```powershell
dotnet test AwaDock.slnx --nologo
```

- **AwaDock.CoreTests**: 1174 passed, covering layouts / snapping / floating windows / JSON persistence; OpenCode / Claude / Codex event parsing and `ToolPresenter`; `DiffUtil` / `MarkdownLite` / `GitCatalog` / `DemoCatalog`; Git branches / worktrees / commit graph / hunk patches / commit details; session export / search / fork slicing and titles; chat window slicing and tool collapse constants; file read/write / folder tree / cache / move validation / operation validation / image detection; editor find-replace and 60-step / 2 MB bounded history; sidebar filtering / shortcut catalog / settings catalog search; local slash command parsing and config matching; agent failure classification and recovery advice; ACP connection key / LRU / expiry policy (3 connections / 90 s); update feed parsing / tag URL construction / version comparison; WindowKind backward compatibility; Time Travel; model and account profiles / credential references; extension config / skill parsing / MCP protocol / SSE; Capability Library; Tool Hub; diagnostics filtering / redaction / export; render cache budgets / lifecycle trim policy; file tree window math and edge cases; window dock geometry and multi-monitor/DPI clamping; tray panel math and tray message decoding; localization parity and panel keys; security regressions.
- **AwaDock.Tests**: 618 passed, AwAUI.Headless integration tests mounting `MainView` and covering workbench layout, sidebar session drag-to-dock and menu splits, sidebar filter / pin / collapse, ACP config, permission approval, persistence, Git actions, session management / search / command palette recent commands and shortcut help, session fork (message action / session menu / `session.fork`), local slash commands `/model`/`/mode`/`/thinking`/`/session`/`/retry`/`/reconnect` and argument suggestions, session interruption recovery banner / retry / reconnect / legacy fallback, chat message windowing / scroll anchor / tool input-output collapse, file editing / folder tree cache / host scanning / folder operations / drag-drop move / move picker / find-replace / undo-redo / multi-tab / conflict handling, settings search / safe interface reset, panel resizing / focus mode / compact density / all-tool popouts / right dock drag-out / sidebar collapse, memory and cache diagnostics / dormant session trimming / render cache trim, file tree virtualization and scroll windows, update banner / automatic retry / periodic polling / skip version, Time Travel, models and secure account credentials, extensions and MCP probing, Capability Library, Tool Hub, diagnostics and notifications, zh/en switching and panel localization, custom window chrome / style cards / corner docking and topmost, borderless resize hit-testing, detached session and all tool OS windows / detach / reattach / close cleanup, default-collapsed tool/thinking cards, per-session subagent drawer, image/file clipboard copy, running message queue / cross-session @ mentions / link-address extraction, context-menu and selection copy, tray right-click card panel / recent sessions / dispatcher wiring, and security regressions.
- Both browser and desktop hosts share the UI and state model, and core logic is host-independent for AOT / WASM validation on both ends.

---

## Known Limitations and Roadmap

### Known limitations

- File previews support text / Markdown, common raster images, DOCX / XLSX / PPTX text, PDF metadata / text layer and audio / video container metadata; full layout rendering and audio/video playback still require external apps.
- When backends such as Codex `file_change` or Claude `Edit` provide no inline diff text, AwaDock synthesizes a display diff from `old_string/new_string` or patch text; mappings for specialized tools may need tuning per CLI version.
- Claude Code / Codex availability depends on local CLI login and quota; end-to-end real-machine verification has focused on OpenCode.
- The desktop ACP connection cache lives only for the current process (max 3 entries, 90-second idle expiry with active protection); restoring an external session after an app restart depends on the Agent's `session/resume` / `session/load`, and a missing external session falls back to a new session. A configurable connection policy may arrive in a future release.

- File tree virtualization uses an estimated fixed row height (46px + 1px gap) with top/bottom spacers; total scrollbar height may differ slightly from real CSS layout without affecting visible row correctness or interaction.
- Detached session and tool windows are maintained for the running session and are not automatically recreated after restart; closing a detached tool window keeps it available from the right dock / rail / terminal, where it can be reopened or detached again.
- Custom borderless chrome, the system tray and the right-click card panel are primarily Windows desktop features; non-Windows platforms omit the tray, unavailable window materials/corners fall back safely, and Browser / headless builds never create real tray icons or popup windows.
- The product homepage and browser demo are published under separate paths: the root `https://mrsealhh.github.io/awa-dock/` is the landing page while `https://mrsealhh.github.io/awa-dock/app/` is the offline WebAssembly demo; old bookmarks to the root land on the homepage and need the "Try online" button to enter `/app/`.
- Update checks avoid the GitHub API by default but still require access to `github.com`; older builds (≤ v2.6.0) still contain the old API check and need one manual update to a build with the new logic before rate-limit-free checks and notifications take effect; transient failures retry with exponential backoff without blocking the app.
- The model and account center stores no OAuth tokens or plaintext secrets; API Keys are stored only through the system credential vault (Windows Credential Manager on desktop, in-memory in the browser demo), and non-Windows or legacy hosts report unsupported clearly. OAuth / CLI login still uses each CLI's own credentials. Applying model config to a real ACP session depends on the session returning matching `configOptions`; `/model` / `/mode` / `/thinking` likewise apply only to ACP sessions exposing those options, and the legacy JSONL fallback does not support in-session switching.
- The Extensions hub only edits workspace `opencode.json` and displays Skills; AwaDock does not host persistent MCP processes, and real attachment happens when the CLI reads the config on the next session / restart. MCP probing supports tools / resources / prompts listing and server instructions, but does not yet read resource contents, fetch prompts, subscribe or handle OAuth; remote MCP supports static headers and environment expansion only, not automatic redirects.
- Multi-tab dirty drafts persist across restarts per workspace + relative path (up to 12 entries / 512 KB each / 1 MB total), with save-all and `Ctrl+Shift+S`; file / folder rename and delete (recursive folder deletion requires confirmation) are direct operations with no recycle bin / undo; saving excludes rename / delete / close.
- The Capability Library accepts HTTPS catalogs and downloads only and enforces SHA-256 verification; it executes no scripts and installs only MCP / Skill / Plugin declarations; no official online catalog is provided, so users configure their own trusted catalog URL.
- Tool Hub is based on currently discovered MCP tools and extension snapshots and must be refreshed after changing workspaces; pinned tools, the `tool_search` spec and skill can be written into the workspace, and a local MCP stdio gateway (`AwaDock.exe tool-gateway --workspace <path>`) exposes only the `tool_search` meta-tool for on-demand discovery; the gateway snippet must be merged into `opencode.json` and the session restarted to take effect.
- Support bundles support Markdown / JSON / ZIP and saving directly to the local Documents folder; redaction covers common credentials, PEM private keys, user-home usernames and high-entropy secrets above a conservative threshold, but cannot guarantee detection of every custom-encoded secret.
- Localization covers the shell, settings, primary panels and major toasts, but some Core-generated validation errors / Git summaries / diagnostics export text and the v1.8 Capability Library, Tool Hub and workspace-apply sections remain Chinese-first.
- Desktop notifications are implemented for Windows only; the command panel is execute-and-collect-output rather than a fully interactive PTY (no vim / top); the browser build is an offline demo with no local CLI; the app currently uses in-app floating windows inside a single main window rather than OS-native multi-window support.
- The multi-tab editor supports save-all, cross-restart drafts, per-tab undo/redo, find/replace, folder tree create / rename / recursive delete and drag-drop file/folder moves with a "Move to…" picker, but does not yet support multi-select batch moves or remote workspaces (SSH / WSL).

### Roadmap

- Extend the local MCP tool gateway into an executable proxy (forwarding actual tool calls with on-demand loading) and provide an official trusted catalog index.
- Editor enhancements: batch multi-select file operations / copy-paste, full audio/video playback, built-in browser, SSH / WSL remote workspaces.
- Finish localizing remaining Core-generated messages and the new panels / support bundle / workspace-apply sections; add OS-native independent multi-window support, mobile access and more agent backend adapters.
- OAuth account flows and cross-platform credential vaults (non-Windows), MCP resource content reads / prompt fetching / subscriptions, and broader CLI-version tool mappings.

---

## Development Notes

- AwaDock is an independently implemented open-source project; it is not a reskin, fork or wrapper of an existing project.
- Development used AI coding assistants for requirement breakdown, implementation, testing and documentation, driven by human instructions and verified by results; the local OpenCode CLI also served as a real-world reference source for the parsers.
- UI icons are hand-written SVG paths; the desktop app starts clean against real project directories (no seeded demo sessions, demo backend or demo workspace); offline demo data is enabled only for the browser preview and headless test hosts, and contains no real accounts or keys.

## Third-Party Dependencies and Licenses

| Component | Version | Purpose | License |
| --- | --- | --- | --- |
| **AwAUI** (`AwAUI`, `AwAUI.Markup`, `AwAUI.Shadcn`, `AwAUI.Tailwind`, `AwAUI.Icons.Lucide`, `AwAUI.Desktop.App`, `AwAUI.Browser.App`, `AwAUI.Headless`, `AwAUI.DevTools`) | 0.3.8 | Pure C# UI engine, Markup compiler, design tokens, headless testing, DevTools | MIT |
| **Noto Sans SC Medium** (GB2312 common-character subset) | — | Embedded desktop font and browser font | SIL OFL 1.1 |
| **xUnit / Microsoft.NET.Test.Sdk** | 2.9.3 / 18.13.0 | Testing (development only) | Apache-2.0 / MIT |

- Interaction concept inspired by **[OMP Studio](https://github.com/the-snowpear/omp-studio)** (MIT, the-snowpear); AwaDock's UI, layout engine, event parsers and demo data are independently implemented. See [THIRD-PARTY-NOTICES.md](THIRD-PARTY-NOTICES.md) for details.
- External CLIs (OpenCode / Claude Code / Codex) are invoked only locally by the user on desktop; AwaDock does not bundle or redistribute their binaries or credentials, and their trademarks belong to their respective owners.

## License

[MIT](LICENSE) © 2026 mrsealhh
