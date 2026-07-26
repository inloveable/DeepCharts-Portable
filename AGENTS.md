# DeepCharts Portable — Work Context

## Sessions

### Session 2026-07-26: Fix 4 — Historical routing bug + build imports + 5 more fixes

**Root cause of "still not working": `is_historical_route()` in bridge_mitm_proxy.py**
The function checked `if path == "/": return True`. Every CQG WebSocket upgrade from the Bridge uses path `/`, so **all connections were routed to the mock hist server (port 12010) instead of the real CQG server** (`208.48.16.22:443`). The logon, market data subscriptions, and bar requests never reached CQG.

**Fix**: `is_historical_route()` now uses ONLY the SNI hostname. CQG connections (`demoapi.cqg.com`) route to CQG; historical connections (`depth-it.historical.deepcharts.com`) route to the mock hist server.

**Other fixes this session:**
1. **Forwarding logic** (`bridge_mitm_proxy.py:554-562`): Mock bar response is sent to client, but the original frame is ALSO forwarded to CQG. Previously, if the Bridge bundled market data subscriptions in the same frame as bar requests, the subscriptions were silently dropped — charts got candles but never live price updates.

2. **build.ps1**: Added `--hidden-import google.protobuf` to both proxy and hist server builds. Also needed by the pyinstaller bundle at runtime.

3. **DB path sanitization** (`Launcher.cs:344-347`): The regex `C:\\Users\\[^\\]+` was replacing the matched path with `DataDir` (`%LOCALAPPDATA%\DeepCharts`) instead of the new user's profile folder. For `C:\Users\OldUser\AppData\Local\Deepchart\Database`, it produced `%LOCALAPPDATA%\DeepCharts\AppData\Local\Deepchart\Database` — a wrong double-nested path. Changed to use `Environment.SpecialFolder.UserProfile`.

4. **Mock data interval matching** (`build_bar_response`): Previously generated 100 one-minute bars regardless of the request parameters. Now reads `unit_number` and `from/to_utc_time` from the actual TimeBarRequest to produce bars at the correct interval and count (max 500).

5. **`build_time_bar_report` protobuf field numbers** (`vol_hist_server.py:80-108`): The hand-rolled protobuf wire format had completely wrong field numbers for `TimeBarReport`. It assigned `is_report_complete` to field 3 (actual = `time_bars`), `reached_start_of_data` to field 4 (actual = `up_to_utc_time`), `time_bars` to field 6 (actual = `text_message`), etc. The Core would reject or misinterpret every historical volumetric response. Fixed to match the actual `TimeBarReport` definition.

6. **Firewall rule** (`DeepCharts.iss`): Added `netsh advfirewall` rule to open ports 443 and 12010 during install, removed on uninstall. Prevents silent failure when Windows Defender Firewall blocks the proxy.

### Session 2026-07-25: Fix 3 — Mock bar data + full compatibility audit

**Fix**: Added `build_bar_response()` in `bridge_mitm_proxy.py` — when the proxy receives a bar request from the Core, it intercepts it and responds locally with 100 mock OHLC bars and 50 mock time-and-sales quotes. CQG demo server accepts logon but **never responds to `TIME_BAR_REQUEST`** even on weekdays.

**Two more bugs fixed:**
1. **build.ps1: removed `ca.key` from Exclude list** — Without `ca.key`, `ensure_ca()` regenerates the CA cert on first run, invalidating the CA cert installed to Windows Trust Store.
2. **build.ps1: removed `*.xml` from robocopy exclusion** — Excluded `SymbolDatabaseList.xml` (21.8MB) and `ExchangeList.xml`, causing empty market watch on fresh installs.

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
