#!/usr/bin/env python3
"""
Combined proxy entrypoint — starts both MITM proxy and Vol Hist server.

Usage (development):  python src/proxy/entrypoint.py
Usage (production):   DeepChartsProxy.exe    (PyInstaller build)
"""
import sys, os

# Determine bundle root: PyInstaller _MEIPASS or repo root
_bundle_root = getattr(sys, '_MEIPASS', os.path.abspath(os.path.join(os.path.dirname(__file__), '..', '..')))

# Add proxy/mitm and proxy/cqg to path for dev mode (PyInstaller bundles natively)
for _p in (os.path.join(_bundle_root, 'proxy', 'mitm'), os.path.join(_bundle_root, 'proxy', 'cqg')):
    if os.path.isdir(_p) and _p not in sys.path:
        sys.path.insert(0, _p)

# Set persistent paths for runtime data (overrides config.py defaults)
_local = os.path.join(os.environ.get('LOCALAPPDATA', os.path.expanduser('~')), 'DeepCharts')
os.environ.setdefault('LOG_DIR', os.path.join(_local, 'logs'))
os.environ.setdefault('CA_DIR', os.path.join(_local, 'certs', 'mitm_ca'))

# Load .env from LOCALAPPDATA first, then repo root
for _env in [os.path.join(_local, '.env'), os.path.join(_bundle_root, 'proxy', 'mitm', '.env')]:
    if os.path.isfile(_env):
        with open(_env, encoding='utf-8') as _f:
            for _line in _f:
                _line = _line.strip()
                if _line and not _line.startswith('#') and '=' in _line:
                    _k, _v = _line.split('=', 1)
                    os.environ.setdefault(_k.strip(), _v.strip().strip('"\''))

import asyncio
import bridge_mitm_proxy
import vol_hist_server


async def main():
    bridge_mitm_proxy.log.info("[COMBINED] Starting DeepCharts Proxy...")

    _cqg_user = os.environ.get("CQG_USERNAME", "")
    bridge_mitm_proxy.log.info(f"[COMBINED] CQG_USERNAME={'set' if _cqg_user else 'not set'} (len={len(_cqg_user)})")

    mitm_server   = await bridge_mitm_proxy.create_server()
    vol_hist_srv  = await vol_hist_server.create_server()

    bridge_mitm_proxy.log.info("[COMBINED] Both servers running. Ctrl+C to stop.")

    # Enter both context managers — keeps servers alive
    async with mitm_server, vol_hist_srv:
        await asyncio.Future()  # wait forever


if __name__ == "__main__":
    try:
        asyncio.run(main())
    except KeyboardInterrupt:
        print("[*] Shutdown")
