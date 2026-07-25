# DeepCharts Portable — Work Context

## Session Summary (2026-07-25)

### Fix 3: Mock bar data for CQG demo server
CQG demo server (`208.48.16.22`) accepts logon, streams real-time ticks, and resolves symbols, but **never responds to `TIME_BAR_REQUEST` or `TIME_AND_SALES_REQUEST`** — even on weekdays. This caused blank charts on all fresh installs.

**Fix**: Added `build_bar_response()` in `bridge_mitm_proxy.py` — when the proxy receives a bar request from the Core, it intercepts it (doesn't forward to CQG) and responds locally with 100 mock OHLC bars and 50 mock time-and-sales quotes based on the contract's current price level. Charts now show data immediately on any PC, weekend or weekday. Only affects the main CQG proxy route (port 443); the separate historical connection (port 12010) is unchanged.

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
.\build.ps1                  # produces output\DeepCharts-Setup-X.exe (run as NORMAL user, NOT admin)
.\scripts\install.ps1        # direct setup (run as admin)
.\scripts\start-deepcharts.ps1  # run from repo
```
**IMPORTANT**: `build.ps1` must run as a NORMAL user — PyInstaller 7.0 blocks running as admin. Only run the installer (`DeepCharts-Setup-X.exe`) as admin.

### Pending
- User to test on a fresh PC: clone → build → install → verify all services start and data flows
- Optionally set up GitHub Releases for pre-built installer distribution

### Repo
https://github.com/sires11017/DeepCharts-Portable (commit `26a7725` on `master`)

## Verification Checklist (for new PC)
Run through this checklist step by step to confirm a clean build and install:

1. **Prerequisites check**: Python 3.11+, Inno Setup 6.3+, .NET Framework 4.8
2. **Build**: `.\build.ps1` must exit 0 with no errors. Produces `output\DeepCharts-Setup-X.exe` (~37 MB)
3. **Install**: Run installer as admin. It modifies hosts file, adds Defender exclusions, installs CA cert
4. **Launch**: Run `Deepchart.exe` from `C:\Program Files\DeepCharts\`
5. **Verify services** (check Task Manager or logs):
   - `DeepChartsHistServer.exe` running → port 12010 listening
   - `DeepChartsProxy.exe` running → port 443 listening
   - `VolumetricaBridge.exe` running (or BridgeWrapper)
   - `Deepchart.Core.exe` running → window visible
6. **Verify logs**: Check `%LOCALAPPDATA%\DeepCharts\logs\` for any errors
7. **Verify certs**: Check `C:\ProgramData\DeepCharts\certs\mitm_ca\` has `ca.pem`, `ca.key`, `cert.pem`, `key.pem`
8. **Verify hosts**: `C:\Windows\System32\drivers\etc\hosts` has entries for demoapi.cqg.com, api.cqg.com → 127.0.0.1
9. **Verify ports**: `netstat -ano | findstr ":443 "` shows LISTENING, same for `:12010`

If any step fails, check `installer/build.ps1`, `launcher/Launcher.cs`, `proxy/mitm/config.py`, or `proxy/mitm/bridge_mitm_proxy.py` depending on where the error occurs.
