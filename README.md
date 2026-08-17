# dsh-service-tray

> **Merged**: this project has been merged into [service-tray-ng](https://github.com/Ivony/service-tray-ng), which manages OpenCode and Dsh from a single tray with one icon per service. This repository is kept for reference only.

Windows system tray application for managing the [DeepSeek Harness](https://github.com/deepseek-ai/deepseek-harness) (`dsh`) Web UI server.

Forked from [opencode-service-tray](https://github.com/Ivony/opencode-service-tray) and adapted for `dsh`.

## Features

- Start / Stop / Restart the `dsh web` server as a background process
- Status-aware tray icon (running / starting / error / stopped), adapts to system dark/light mode
- TCP health check every 2 seconds so the icon always reflects reality
- Change the server port; auto-switch to the next free port when occupied
- Start the tray on login (registry `Run` key) and auto-start the service on launch
- JSON config persisted under `%LOCALAPPDATA%\dsh-service-tray\config.json`
- Daily logs under `%LOCALAPPDATA%\dsh-service-tray\logs`
- Single-instance guard (mutex)

## How it launches `dsh`

The tray resolves the `dsh` command in this order:

1. `DshPath` from config (an absolute path to `dsh.cmd`/`dsh` if you have it installed globally)
2. `dsh.cmd` / `dsh` on `PATH`
3. `npx @deepseek-ai/dsh` (default, requires Node.js)

It then runs:

```
dsh web --host <hostname> --port <port>
```

Defaults: `127.0.0.1:3080`. Note that `dsh web` does not support `--host 0.0.0.0`; only local hostnames are accepted.

> Requires Node.js (v22.19+ recommended by DeepSeek Harness).

## Build

```powershell
dotnet publish -c Release -r win-x64
```

The single-file executable lands under `bin/Release/net8.0-windows/win-x64/publish/`.
