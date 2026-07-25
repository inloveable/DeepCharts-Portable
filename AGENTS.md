# DeepCharts Portable — Work Context

## Session Summary (2026-07-25)

Completed a full fresh-PC compatibility audit. All self-configuring paths verified. Two bugs fixed during this session:

### Critical Fixes Applied
1. **build.ps1: removed `ca.key` from Exclude list** (line 189) — Previously excluded `ca.key` from the installer payload, but `ensure_ca()` requires it. Without it, `ca.pem` gets regenerated on first run, invalidating the CA cert installed to Windows Trust Store → **TLS errors on every HTTPS request**. Fixed.

2. **build.ps1: removed `*.xml` from robocopy exclusion** (line 171) — `/XF *.xml` was too broad, excluded `app/Default/SymbolDatabaseList.xml` (21.8MB symbol DB) and `app/Default/ExchangeList.xml` from the installer. Fresh installs would have an empty market watch.

### Previously Fixed
- Runtime EXEs (`Deepchart.Core.exe`, `BridgeWrapper.exe`, `VolumetricaBridge.exe`) now tracked in git instead of gitignored
- Pre-built installer (`DeepCharts-Setup-*.exe`) now gitignored — build artifact
- `config.py` auto-detects install root via `DEEPCHARTS_INSTALL_DIR` env var → `_MEIPASS` → file path
- Launcher sets `DEEPCHARTS_INSTALL_DIR` env var before spawning proxy children
- `DeployUserData()` sanitizes hardcoded user paths in XML configs
- `build.ps1`: auto-installs pip deps, verifies Inno Setup exists, adds `--hidden-import websockets`
- `launch.vbs`: removed `net stop iphlpsvc` (broke WSL2/WinRM)
- `install.ps1`: removed duplicate userdata copy (handled by launcher)
- `vol_hist_server.py`: improved PowerShell crypto call with 30s timeout

### How It Works
- User runs `Deepchart.exe` (C# launcher at install root)
- `SetEnv()` sets `DEEPCHARTS_INSTALL_DIR` to launcher directory
- Launcher spawns PyInstaller bundles: `proxy/DeepChartsHistServer/DeepChartsHistServer.exe` → `proxy/DeepChartsProxy/DeepChartsProxy.exe`
- `config.py` reads env var → resolves correct install root
- Certificates self-generate on first run (`ensure_ca()`)
- Userdata auto-deploys from `{app}\userdata` to `%LOCALAPPDATA%\DeepCharts` with path sanitization

### Build Workflow
```
git clone <repo>
.\build.ps1                  # produces output\DeepCharts-Setup-X.exe
# or for dev:
.\scripts\install.ps1        # direct setup
.\scripts\start-deepcharts.ps1  # run from repo
```

### Pending
- User to test on a fresh PC: clone → build → install → verify all services start and data flows
- Optionally set up GitHub Releases for pre-built installer distribution

### Repo
https://github.com/sires11017/DeepCharts-Portable (commit `1ad00ce` on `master`)
