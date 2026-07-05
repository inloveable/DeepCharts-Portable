# DeepCharts Portable - Setup Guide for AI Assistants

## What This Is

DeepCharts Portable is a self-contained trading environment with:
- DeepCharts (charting app) + VolumetricaBridge (CQG connector)
- MITM proxy that intercepts Bridge↔CQG WebSocket traffic
- Mock historical data server
- One-click launcher (no console windows)

## Fresh PC Setup (One Command)

Run PowerShell as Administrator:

```powershell
cd "$env:USERPROFILE\Documents"
git clone https://github.com/sires11017/DeepCharts-Portable.git DeepCharts
cd DeepCharts
.\scripts\install.ps1
```

That's it. The installer handles everything:
- Auto-installs Git and Python 3 if missing
- Generates TLS certificates
- Configures hosts file for CQG interception
- Installs Python dependencies
- Compiles launcher from C# source
- Generates mscorlib.XmlSerializers.dll stub
- Creates desktop shortcut and auto-start on boot

## Launching

After install, double-click `Deepchart.exe` at the repo root. Everything starts automatically.

**IMPORTANT**: Always launch via `Deepchart.exe` (the launcher), NOT `app\Deepchart.Core.exe`. The launcher starts the proxy, bridge, and wrapper. Running Core directly causes "system file not specific" error because no bridge/proxy is running.

## Architecture

```
Deepchart.exe (launcher)
    ├── bridge_mitm_proxy.py (port 443) ← intercepts Bridge↔CQG
    ├── vol_hist_server.py (port 12010) ← mock historical data
    ├── VolumetricaBridge.exe (ports 10050, 1100-1103)
    ├── BridgeWrapper.exe ← monitors for error dialogs
    └── Deepchart.Core.exe ← the charting app
```

## Key Config Files

### app/bridge/VolumetricaBridge.exe.config
Must have these settings inside `<runtime>`:
```xml
<runtime>
    <legacyUnhandledExceptionPolicy enabled="1"/>
    <bypassTrustedAppStrongNames enabled="true"/>
    <generatePublisherEvidence enabled="false"/>
    <assemblyBinding xmlns="urn:schemas-microsoft-com:asm.v1">
        <dependentAssembly>
            <assemblyIdentity name="System.Runtime.CompilerServices.Unsafe" publicKeyToken="b03f5f7f11d50a3a" culture="neutral" />
            <bindingRedirect oldVersion="0.0.0.0-6.0.0.0" newVersion="6.0.0.0" />
        </dependentAssembly>
        <dependentAssembly>
            <assemblyIdentity name="mscorlib.XmlSerializers" publicKeyToken="b77a5c561934e089" culture="neutral" />
            <bindingRedirect oldVersion="0.0.0.0-4.0.0.0" newVersion="4.0.0.0" />
        </dependentAssembly>
    </assemblyBinding>
    <xmlSerializerUseReflection enabled="true"/>
</runtime>
```

### app/Deepchart.Core.exe.config
Must have inside `<runtime>`:
```xml
<runtime>
    <legacyUnhandledExceptionPolicy enabled="1"/>
    <bypassTrustedAppStrongNames enabled="true"/>
    <generatePublisherEvidence enabled="false"/>
    ...
</runtime>
```

### app/bridge/mscorlib.XmlSerializers.dll
This is a stub DLL (1536 bytes) generated from `scripts/serializer.il` via ilasm. The bridge needs this file to exist on disk - it catches the manifest mismatch error but proceeds with xmlSerializerUseReflection. Without this file, the bridge fails to initialize IPC ports.

Generate it:
```powershell
ilasm /dll /output:app\bridge\mscorlib.XmlSerializers.dll scripts\serializer.il
copy app\bridge\mscorlib.XmlSerializers.dll app\mscorlib.XmlSerializers.dll
```

## Common Issues and Fixes

### "System file is not specific" error
**Cause**: Running Deepchart.Core.exe directly without the launcher.
**Fix**: Always launch via `Deepchart.exe` at repo root.

### Bridge not listening on ports 1100-1103
**Cause**: mscorlib.XmlSerializers.dll missing or xmlSerializerUseReflection not configured.
**Fix**: Ensure stub DLL exists at `app\bridge\mscorlib.XmlSerializers.dll` and bridge config has `<xmlSerializerUseReflection enabled="true"/>` inside `<runtime>`.

### Port 443 permission denied
**Fix**: Run as Administrator.

### Python not found
**Fix**: Reinstall Python with "Add to PATH" checked, or run `install.ps1` again.

### No data after connecting in Deepchart
**Fix**: Run `.\scripts\toggle-hosts.ps1` as Admin to add CQG hosts entries.

## Files That Must NOT Be Deleted

- `scripts/serializer.il` - needed to generate XmlSerializers stub
- `app/bridge/mscorlib.XmlSerializers.dll` - stub DLL for bridge initialization
- `app/mscorlib.XmlSerializers.dll` - same stub for Core
- `certs/mitm_ca/ca.pem` and `ca.key` - TLS certificates
- `app/Deepchart.Core.exe.config` - Core runtime config
- `app/bridge/VolumetricaBridge.exe.config` - Bridge runtime config

## Testing on Fresh PC

1. Clone repo
2. Run `.\scripts\install.ps1` as Admin
3. Double-click `Deepchart.exe`
4. Verify: Bridge listens on ports 10050, 1100-1103
5. Verify: Core connects to bridge (4 IPC connections)
6. Verify: Proxy connects to CQG (LOGIN_SUCCESS in logs)
7. Verify: Charts show data (F.US.ENQU26)
