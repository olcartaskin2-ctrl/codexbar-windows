# CodexBar for Windows

A small Windows tray app that shows how much of your usage limit is left in the AI coding tools you use, and when it resets.

**[Türkçe açıklama](README.tr.md)**

<img src="docs/screenshot.png" alt="CodexBar for Windows window" width="344">

*Screenshot uses built-in sample data.*

Supported:

| Service | What is shown |
|---|---|
| **Claude Code** (Pro / Max / Team subscription) | 5-hour and weekly limits, per-model weekly limits, extra usage credit, plan, account |
| **Codex** (ChatGPT subscription) | 5-hour and weekly limits, free limit resets, plan, account |
| **Antigravity** (`agy` CLI) | weekly limits per model group, account |
| **GitHub Copilot** (through `gh` CLI) | chat, completions and premium request quotas, plan, account |
| **OpenCode** | today's requests, tokens and unanswered requests per model (its providers do not report a remaining limit) |

For Claude and Codex it also shows what your usage **would have cost at list price** (today and last 30 days), calculated from the local session logs. This is not your bill.

This is an unofficial, independent project inspired by [CodexBar](https://github.com/steipete/CodexBar) for macOS by Peter Steinberger. It shares no code with it and is not affiliated with it, nor with Anthropic, OpenAI, Google, GitHub or OpenCode.

## Install

1. Download from the [latest release](../../releases/latest):
   - `CodexBarWin-1.1.0-win-x64.exe`: everything included, nothing else to install (about 48 MB).
   - `CodexBarWin-1.1.0-win-x64-small.exe`: tiny (about 350 KB), but needs the [.NET 9 Desktop Runtime](https://dotnet.microsoft.com/download/dotnet/9.0).
2. Put the file anywhere you like and run it. There is no installer.
3. The app is not code-signed, so Windows SmartScreen may warn on first run: choose **More info → Run anyway**.

An icon appears next to the clock and a small window opens in the bottom right corner.

## Requirements

- Windows 10 or 11, 64-bit.
- At least one of the tools below, **installed and signed in**. Services whose tool is not found are simply not shown.

| Service | What must be on the computer |
|---|---|
| Claude | [Claude Code](https://docs.claude.com/en/docs/claude-code/overview), signed in with a subscription (`claude` → `/login`). API-key-only setups have no subscription limits to show. |
| Codex | [Codex CLI](https://github.com/openai/codex) or the Codex app, signed in with ChatGPT. |
| Antigravity | The `agy` command-line tool, signed in. |
| Copilot | [GitHub CLI](https://cli.github.com/) (`gh auth login`) on an account with Copilot (free plan counts). |
| OpenCode | [OpenCode](https://opencode.ai), started at least once. |

## Using it

- **Left click** the tray icon: show or hide the window. **Right click**: menu.
- Drag the window anywhere; it remembers its place. It is not always-on-top.
- The big number is the **used** percentage of the main limit; "left" is next to it. Bars turn yellow below 40% left and red below 20%. A service with less than 10% left gets a red **LOW** block.
- OpenCode is different: the big number is **today's request count** and the cells show how those requests are split between models, not a limit.
- Data refreshes by itself every 2 minutes (Claude, Antigravity and Copilot every 5). The round arrow refreshes now.
- A notification appears when a limit reaches 80% used and again at 95%. Turn it off from the menu (**Warn when running low**).
- **Start with Windows** and **Language** (English / Türkçe; follows Windows by default) are in the menu.

## Privacy: what it reads and where it sends it

The app has no server, no telemetry and no update check. Everything happens on your computer.

- **Claude:** reads the access token in `~/.claude/.credentials.json` and sends it only to `api.anthropic.com` to ask for usage and profile. If that fails it runs `claude -p /usage` instead.
- **Codex:** reads the access token in `~/.codex/auth.json` and sends it only to `chatgpt.com` to ask for usage. If that fails it asks the local `codex app-server`.
- **Antigravity:** runs `agy -p /usage --output-format json`; reads the active account name from `~/.gemini/google_accounts.json`.
- **Copilot:** runs `gh api copilot_internal/user`.
- **OpenCode:** opens its local database (`~/.local/share/opencode/opencode.db`) read-only and counts requests and tokens. Nothing is sent anywhere.
- **Cost estimate:** reads token counts from `~/.claude/projects/**/*.jsonl` and `~/.codex/sessions`. Nothing from these files leaves the computer. A public price list is downloaded once a day from `models.dev`.
- Tokens are only read, never written, refreshed, logged or stored. None of these calls sends a prompt to a model or spends your limit.
- The app writes two files of its own in `%LOCALAPPDATA%\CodexBarWin`: `settings.json` (window position, options) and `prices.json` (price list cache).

To remove the app: quit it, untick **Start with Windows** first if you turned it on, then delete the exe and that folder.

## Limitations

- The usage endpoints are **not official or documented**. If a provider changes them, that service will stop working until the app is updated.
- Claude's server rate-limits frequent requests; the app then shows the last known values with a note.
- Tested on Windows 11 at 100% display scaling, with Claude Max, ChatGPT Plus, Antigravity and Copilot Free accounts. Other plans, team accounts and other display scalings are not tested yet. Reports are welcome.
- One account per service.

## Command line

```
CodexBarWin.exe                          start the tray app
CodexBarWin.exe --dump                   print the results as text and exit
CodexBarWin.exe --dump --fallback        same, but force the fallback path
CodexBarWin.exe --shot out.png           save a picture of the window without showing it
CodexBarWin.exe --shot out.png --sample  same, with sample data (1, 2 or empty)
CodexBarWin.exe --lang en|tr             force the language for this run
CodexBarWin.exe --test-notify            show a sample low-limit notification on first refresh
```

## Build from source

Needs the [.NET 9 SDK](https://dotnet.microsoft.com/download/dotnet/9.0). No other dependencies.

```powershell
git clone https://github.com/olcartaskin2-ctrl/codexbar-windows
cd codexbar-windows
dotnet build CodexBarWin\CodexBarWin.csproj -c Release
CodexBarWin\bin\Release\net9.0-windows\CodexBarWin.exe

# single-file builds like the ones in Releases
dotnet publish CodexBarWin\CodexBarWin.csproj -c Release -r win-x64 --self-contained true  -p:PublishSingleFile=true -p:EnableCompressionInSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true -o dist\full
dotnet publish CodexBarWin\CodexBarWin.csproj -c Release -r win-x64 --self-contained false -p:PublishSingleFile=true -o dist\small
```

Source layout (`CodexBarWin/`): `Providers.cs` asks each service, `OpenCode.cs` counts OpenCode usage, `Costs.cs` does the cost estimate, `WidgetForm.cs` draws the window, `TrayApp.cs` is the tray icon and refresh loop, `Loc.cs` holds the language switch, `Program.cs` is the entry point. Code comments are mostly in Turkish.

## License and credits

[MIT](LICENSE).

- Idea and the provider logo files come from [CodexBar](https://github.com/steipete/CodexBar) (MIT, © Peter Steinberger); the OpenCode logo comes from [OpenCode](https://github.com/sst/opencode) (MIT). See [THIRD-PARTY-NOTICES.md](THIRD-PARTY-NOTICES.md).
- Claude, Codex, ChatGPT, Antigravity, Gemini, GitHub, Copilot and OpenCode names and logos are trademarks of their owners and are used only to identify the services.
