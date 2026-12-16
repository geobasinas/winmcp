# WinMcp

A native Windows MCP server that lets AI agents (Claude Code, Codex CLI, Gemini CLI or any MCP client) see and operate the Windows 10/11 desktop. It is built for voice-driven use: tools are fast, return compact text, and report what actually happened so the agent rarely needs a second attempt.

- Single self-contained `winmcp.exe` (C# / .NET 10, no runtime install).
- Calls Windows APIs directly. It uses UI Automation COM (cache requests on one dedicated MTA thread), MSAA/IAccessible2, `SendInput`, DWM, DXGI Desktop Duplication, Windows.Media.Ocr, WinRT clipboard and toasts, `IVirtualDesktopManager`, the Shell Start Menu folders and the Task Scheduler COM API.
- Official MCP C# SDK (`ModelContextProtocol` 2.4.1), with **stdio** and **streamable HTTP** transports.
- No telemetry. Nothing leaves the machine.

## Install

```powershell
dotnet publish src/WinMcp -c Release -r win-x64 -o publish   # -> publish\winmcp.exe (~59 MB)
publish\winmcp.exe install            # copy to %LOCALAPPDATA%\Programs\WinMcp, start HTTP server at logon
publish\winmcp.exe install --elevated # same, but installed under %ProgramFiles%\WinMcp and run with highest privileges (can automate admin windows)
winmcp.exe config                     # print client snippets + bearer token again
winmcp.exe uninstall                  # remove the logon task
```

`install` registers a Task Scheduler logon task named `WinMcp` that runs `winmcp.exe --http` and starts it right away. Any extra options you pass (for example `--exclude-tools shell`) are stored in the task. Logs are written to `%LOCALAPPDATA%\WinMcp\logs\winmcp-YYYYMMDD.log`.

For stdio clients nothing needs to run in the background: the client starts `winmcp.exe` itself.

### Several agents at once

If the logon task's HTTP server is running, a `winmcp.exe` started by a stdio client hands off to it: it only relays messages and does not touch the desktop itself. So however the agents are configured, one process drives the desktop:

- One stop hotkey stops every agent.
- Actions that use the mouse, keyboard or foreground (`click`, `type`, `scroll`, `move`, `shortcut`, `select`, `fill`, `app`, `ocr`) take turns: one finishes before the next starts. Reads such as `screenshot` or `displays` still run in parallel.
- The server's settings (exclusions, confirmation, highlight) apply. A stdio client's own `--exclude-tools` hides those tools on top.

The handoff uses the port and token from the config file (`--port`, `--token` or `WINMCP_TOKEN` override them). Pass `--standalone` to always run a separate local server. If the shared server stops, calls return `SHARED_SERVER_UNAVAILABLE`; if it restarts, the relay reconnects by itself.

### Client configuration

Replace the path if you did not use `install`, and `<TOKEN>` with the token printed by `winmcp config`.

**Claude Code**
```sh
claude mcp add winmcp -- "%LOCALAPPDATA%\Programs\WinMcp\winmcp.exe"
# or, against the running logon task:
claude mcp add --transport http winmcp http://127.0.0.1:8765/mcp --header "Authorization: Bearer <TOKEN>"
```

**Codex CLI** (`~/.codex/config.toml`)
```toml
[mcp_servers.winmcp]
command = 'C:\Users\<you>\AppData\Local\Programs\WinMcp\winmcp.exe'
startup_timeout_sec = 20
```

**Gemini CLI** (`~/.gemini/settings.json`)
```json
{ "mcpServers": { "winmcp": { "command": "C:\\Users\\<you>\\AppData\\Local\\Programs\\WinMcp\\winmcp.exe" } } }
```
or over HTTP:
```json
{ "mcpServers": { "winmcp": { "httpUrl": "http://127.0.0.1:8765/mcp", "headers": { "Authorization": "Bearer <TOKEN>" } } } }
```

## Command line and config

```
winmcp [options]              stdio server (what MCP clients launch)
winmcp --http [options]       streamable HTTP on http://127.0.0.1:8765/mcp
winmcp install [--elevated] | uninstall | config | tools | --version
winmcp diag snap [window]     snapshot with timing (troubleshooting)
winmcp diag ocr <window|x,y,w,h>   OCR at several scales (troubleshooting)
```

| Option | Config key | Default | Meaning |
|---|---|---|---|
| `--http` / `--stdio` | `transport` | stdio | Transport |
| `--port N` | `port` | 8765 | HTTP port (also where a stdio launch looks for a shared server) |
| `--standalone` | `standalone` | false | stdio: never hand off to a running HTTP server |
| `--bind ADDR` | `bind` | 127.0.0.1 | HTTP bind address; a non-loopback address is refused unless `--allow-remote` |
| `--allow-remote` | (flag only) | off | Allow binding to a non-loopback address |
| `--token T` | `token` | random, saved on first HTTP start | Bearer token (also `WINMCP_TOKEN` env var) |
| `--exclude-tools a,b` | `exclude_tools` | none | Tools or groups to remove: `system` (shell, file, registry, process), `input` (click, type, scroll, move, shortcut, select, fill), `vision` (screenshot, ocr) |
| `--confirm-destructive` | `confirm_destructive` | off | Ask on screen before close/delete/kill/shell/registry writes |
| | `confirm_timeout_seconds` | 60 | Unanswered confirmation counts as "no" |
| `--no-highlight` | `highlight` | true | Flash a frame around the element being acted on |
| | `highlight_ms` | 700 | Highlight duration |
| `--stop-hotkey K` | `stop_hotkey` | ctrl+alt+shift+s | Global emergency stop |
| `--max-nodes N` | `max_nodes` | 250 | Default snapshot node cap |
| | `screenshot_max_size` | 1280 | Default longest image side |
| | `shell_timeout_seconds` | 60 | Default shell timeout |
| `--log-file P` / `--verbose` | `log_file` / `verbose` | daily file | Logging. Stdout is reserved for MCP. |

The config file is `%APPDATA%\WinMcp\config.json` (snake_case keys). Command-line flags override it.

## Coordinates, ids and windows

- **One coordinate space.** The process is per-monitor DPI aware (v2). Every box, screenshot origin, OCR line and click uses physical virtual-screen pixels, so they agree on mixed-scaling multi-monitor setups.
- **Element ids** (`[12]`) come from `snapshot` (or `screenshot marks=true`). Each id is bound to the element's UIA runtime id, role and name. Before every action the element is re-validated. If it was re-created, it is re-found by role, name or AutomationId, plus position when needed. If that is not certain, the tool fails with `STALE_ELEMENT` ("take a new snapshot") instead of acting on something else.
- **`window` parameters** accept a title substring, process name (`notepad`), `0x` HWND, or nothing (foreground window).
- **Errors** start with `ERROR <CODE>:` followed by a one-line fix hint. Codes include `NOT_FOUND`, `UNKNOWN_ID`, `STALE_ELEMENT`, `WINDOW_CLOSED`, `WINDOW_NOT_FOUND`, `ELEVATED_TARGET`, `FOCUS_FAILED`, `TIMEOUT`, `DECLINED` and `AUTOMATION_STOPPED`.

## Tools

### Perception

**`snapshot`** returns the accessibility tree as compact text. Each line is `[id] role "name" ="value" @x,y,w,h {actions} states`.
- `window`, `scope`: `window` (default) | `desktop` (all visible windows and the taskbar) | `web` (page content only, without the browser toolbar and tabs).
- `root`: expand only the subtree of an id. `max_nodes`: cap (default 250). `include_offscreen`: keep scrolled-out elements.
- Unnamed layout containers are collapsed. Off-screen subtrees, scrollbars, decorative images and repeated labels are dropped. List rows are folded into one line. Boxes are clipped to the visible area. When the cap is hit, the output says how many nodes were omitted and where, so you can call it again with `root`.
- Web content: Chromium (Chrome, Edge, Electron, WebView2) only builds its accessibility tree when asked. WinMcp sends `WM_GETOBJECT` (UIA and MSAA) to `Chrome_RenderWidgetHostHWND` and waits for the document to fill in. Firefox and other non-UIA content falls back to MSAA/IAccessible2.

**`scrape`** returns the readable text of the current web page or document as Markdown (headings, lists, tables, links). `window`, `max_chars` (default 20000).

**`displays`** lists monitors (resolution, position, scaling, refresh rate, work area), virtual desktops, and every top-level window with its monitor, virtual desktop and z-order.

**`screenshot`** captures a window (default: foreground), `monitor`, `window="desktop"`, or `region="x,y,w,h"`. It is downscaled to `max_size` (default 1280) and returned as `jpeg` (default) or `png`. With `marks=true`, element ids are drawn over interactive elements. The text part gives the mapping from image to screen pixels. Uses DXGI Desktop Duplication, or PrintWindow when the window is covered.

**`ocr`** reads text with Windows OCR and returns lines with boxes. `window` | `monitor` | `region`, `lang` (`el`, `en-US`, `el,en`; default is every installed OCR language). `click="text"` clicks the center of the matching text (case- and accent-insensitive). `occurrence` picks one of several matches, and `button` sets the mouse button.

### Actions

Every action returns one or two lines saying what happened and which path was used. When it is cheap, it also returns the part of the UI that changed (new dialog or menu, changed values), so a new snapshot is often unnecessary.

**`click`**: `id` or `x`,`y`; `button` left|right|middle; `double_click`; `modifiers` (`ctrl+shift`); `mouse=true` forces real input. A plain left click on an id uses a UIA pattern: Invoke, Toggle, SelectionItem or ExpandCollapse. These need no focus or mouse movement. Everything else uses `SendInput`.

**`type`**: `text` (full Unicode), `id` (optional; without it, types into the focused control), `clear`, `enter`, `keys=true` (force keystrokes). Prefers ValuePattern, which also works in background windows. When keystrokes are needed, it brings the window forward and checks that the target really has keyboard focus. If not, it fails with `FOCUS_FAILED` rather than typing into another window.

**`scroll`**: `id` or `x`,`y`; `direction` up|down|left|right; `amount`; `page`; `into_view=true` scrolls an element into view. Uses ScrollPattern / ScrollItemPattern, otherwise the mouse wheel.

**`move`**: hover (`id` or `x`,`y`), or drag and drop to `to_id` or `to_x`,`to_y` with `button` and `modifiers`.

**`shortcut`**: chords and sequences: `ctrl+s`, `alt+f4`, `win+d`, `win`, `ctrl+k ctrl+s`, `down down enter`, `vk0x41`. Optional `window` (brought forward and verified) and `repeat`.

**`select`**: `ids=[..]` selects several list, tree or grid items (or files) in one call (`mode` replace|add|remove). `id`+`option` chooses an option by name in a combobox, list or menu.

**`fill`**: fills many fields in one call: `fields=[{"id":5,"text":"Γιώργος"},{"id":7,"checked":true},{"id":9,"option":"Greece"}]`, optionally `submit=<button id>` (clicked only if every field succeeded). Each field is reported separately.

**`wait`**: `seconds` for a plain wait, or `until=`:
- `appear` / `disappear`: element by `name` / `role` / `automation_id` in `window`
- `change`: element `id` changes, or its value/name equals `value`
- `window_open` / `window_close`: a window title containing `name`
- `stable`: no UI change for `quiet_ms`

Waits are driven by UIA events (structure, property, focus and window events). `timeout` defaults to 10 s.

### System

**`app`**: `action` =
- `launch`: Start Menu name as shown in the current UI language (localized names are matched accent- and case-insensitively), exe path, URL, or `ms-settings:`-style URI; with `args`
- `focus`: switch to a window, defeating the focus-stealing lock
- `list`: list open windows
- `list_apps`: search the Start Menu
- `minimize` | `maximize` | `restore` | `close`
- `move`: `x`,`y`,`width`,`height`

`launch` waits for the new window and reports it.

**`shell`**: runs a PowerShell 5.1 `command` (no profile) with `timeout` (default 60 s) and `cwd`. Returns stdout, stderr and the exit code. The process tree is killed on timeout.

**`file`**: `action` read (`offset`/`limit` lines) | write (`content`, `append`) | copy | move (`destination`) | delete (folders recursive) | list (`pattern`, `recursive`) | search (`pattern`, `contains`) | info. `~` and `%VARS%` are expanded.

**`registry`**: `action` get | set (`name`, `data`, `type` string|expand|dword|qword|multi|binary) | delete (a value, or the whole key) | list. Paths look like `HKCU\Software\...`.

**`process`**: `list` (`filter`, `sort` memory|cpu|name|pid, `max`) or `kill` (`pid` or `name`, `tree`).

**`clipboard`**: `get` / `set` `text`.

**`notify`**: toast with `title` and `message`.

## Safety

- **Exclude tools** at startup: `--exclude-tools shell,registry` or a whole group (`system`, `input`, `vision`). Excluded tools are not registered at all.
- **Confirmation**: with `confirm_destructive`, closing windows, deleting files, killing processes, running shell commands and writing to the registry show a topmost Yes/No dialog first. A refusal (or no answer) returns `ERROR DECLINED`.
- **Highlight**: a coloured frame flashes briefly around the element or point being acted on.
- **Emergency stop**: the global hotkey (default `Ctrl+Alt+Shift+S`) cancels running tools and releases held keys and mouse buttons. Every tool then fails with `AUTOMATION_STOPPED` until the hotkey is pressed again.
- **Elevation**: Windows does not let a normal process send input to an administrator window (UIPI). WinMcp detects the target's integrity level and returns `ERROR ELEVATED_TARGET` instead of failing silently. To automate admin windows, use `winmcp install --elevated`.
- **HTTP**: binds to 127.0.0.1 by default. It needs `Authorization: Bearer <token>` (compared in constant time) and rejects browser `Origin`s that are not localhost (DNS-rebinding protection). Binding to another address needs `--allow-remote`.

## Tests

```powershell
dotnet test tests/WinMcp.Tests               # unit: compaction, formatting, ids, stale re-resolution, keys, OCR matching
dotnet test tests/WinMcp.IntegrationTests    # drives real apps on the desktop; do not touch mouse/keyboard while it runs
```

The integration tests start `winmcp.exe` over stdio with the official MCP client. They cover:
- classic and Windows 11 Notepad
- File Explorer (listing, multi-select)
- Settings
- a Chromium form: snapshot, web-only, `fill`, submit, scrape, OCR read/click, screenshot
- an Electron app (`tests/fixtures/electron-app`)
- all system tools
- stdio and HTTP auth

Browser, Electron and server paths come from `WINMCP_CHROME`, `WINMCP_ELECTRON` and `WINMCP_EXE`, or are auto-detected.

### Snapshot measurements

Measured on Windows Server 2022 (build 20348), 1600x1200 at 100%, no GPU, Debug build. Times are server-side tool call times. Tokens are estimated as chars/4.

| App | Cold ms | Warm ms (median of 5) | Elements | Chars | ~Tokens |
|---|---|---|---|---|---|
| Electron fixture | 29 | 13 | 12 | 772 | 193 |
| File Explorer | 161 | 147 | 65 | 4055 | 1013 |
| Settings | 36 | 23 | 21 | 1526 | 381 |
| Classic Notepad | 25 | 19 | 13 | 789 | 197 |
| Chrome (form page, full window) | 191 | 28 | 52 | 2917 | 729 |
| Chrome (form page, web only) | 26 | 30 | 28 | 1590 | 397 |

Windows 11 Notepad (`Microsoft.WindowsNotepad`) cannot be installed on Windows Server 2022, so that test was skipped on this machine. It runs wherever the package is present.

## Known limitations

- Windows OCR often misses very small text inside bordered controls, such as default HTML buttons. For accessible apps, prefer `snapshot` + `click id`, and use OCR for canvases, games and images.
- Chromium stops painting windows it believes are occluded. On some VMs without a GPU this makes a fresh Electron window blank, with no accessibility tree. The Electron test fixture turns off native occlusion detection for that reason.
- Firefox (IAccessible2 path) and WebView2 are implemented but were not part of the automated test run.
