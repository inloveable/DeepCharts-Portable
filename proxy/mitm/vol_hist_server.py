"""
vol_hist_server.py — Mock Volumetrica Historical Server

Listens on port 12010 via WebSocket, responds with mock TimeBar data
so Deepchart displays candles even when CQG demo won't serve historical bars.
"""
# made by illnoobis
import asyncio, logging, json, zlib, os, time, sys
import websockets
import config

sys.path.insert(0, os.path.join(config.REPO_ROOT, "proxy", "cqg"))
from WebAPI.historical_2_pb2 import TimeBarReport, TimeBar

def cleanup_old_logs(log_dir: str, pattern: str, keep: int = 10):
    try:
        files = sorted(
            (f for f in os.listdir(log_dir) if f.startswith(pattern.replace("*", ""))),
            key=lambda f: os.path.getmtime(os.path.join(log_dir, f)), reverse=True)
        for old in files[keep:]:
            try: os.remove(os.path.join(log_dir, old))
            except: pass
    except: pass

os.makedirs(config.LOG_DIR, exist_ok=True)
cleanup_old_logs(config.LOG_DIR, "vol_hist_", keep=10)
LOG_FILE = os.path.join(config.LOG_DIR, f"vol_hist_{time.strftime('%Y%m%d_%H%M%S')}.log")

logging.basicConfig(
    level=getattr(logging, config.LOG_LEVEL.upper(), logging.DEBUG),
    format="%(asctime)s [%(levelname)s] %(message)s",
    handlers=[logging.StreamHandler(), logging.FileHandler(LOG_FILE)])
log = logging.getLogger("vol-hist")

_sig_cache = {}

def encode_varint(value):
    res = bytearray()
    while True:
        towrite = value & 0x7f
        value >>= 7
        if value:
            res.append(towrite | 0x80)
        else:
            res.append(towrite)
            break
    return bytes(res)

async def get_powershell_signature(key):
    ps_script = f"""\
$plainBytes = [System.Text.Encoding]::UTF8.GetBytes('-')
$salt = New-Object Byte[] 32
$iv = New-Object Byte[] 32
$rng = [System.Security.Cryptography.RNGCryptoServiceProvider]::new()
$rng.GetBytes($salt)
$rng.GetBytes($iv)
$pbkdf2 = [System.Security.Cryptography.Rfc2898DeriveBytes]::new('{key}', $salt, 1230)
$keyBytes = $pbkdf2.GetBytes(32)
$rijndael = [System.Security.Cryptography.RijndaelManaged]::new()
$rijndael.KeySize = 256
$rijndael.BlockSize = 256
$rijndael.Mode = [System.Security.Cryptography.CipherMode]::CBC
$rijndael.Padding = [System.Security.Cryptography.PaddingMode]::PKCS7
$rijndael.Key = $keyBytes
$rijndael.IV = $iv
$encryptor = $rijndael.CreateEncryptor()
$ms = [System.IO.MemoryStream]::new()
$cs = [System.Security.Cryptography.CryptoStream]::new($ms, $encryptor, [System.Security.Cryptography.CryptoStreamMode]::Write)
$cs.Write($plainBytes, 0, $plainBytes.Length)
$cs.FlushFinalBlock()
$encryptedBytes = $ms.ToArray()
$cs.Dispose()
$ms.Dispose()
$rijndael.Dispose()
$pbkdf2.Dispose()
$rng.Dispose()
$result = New-Object Byte[] (32 + 32 + $encryptedBytes.Length)
[System.Buffer]::BlockCopy($salt, 0, $result, 0, 32)
[System.Buffer]::BlockCopy($iv, 0, $result, 32, 32)
[System.Buffer]::BlockCopy($encryptedBytes, 0, $result, 64, $encryptedBytes.Length)
[System.Convert]::ToBase64String($result)"""
    try:
        log.info("  [SIGN] Invoking PowerShell to encrypt '-' with session key...")
        proc = await asyncio.create_subprocess_exec(
            "powershell", "-Command", ps_script,
            stdout=asyncio.subprocess.PIPE, stderr=asyncio.subprocess.PIPE)
        stdout, stderr = await asyncio.wait_for(proc.communicate(), timeout=30)
        sig = stdout.decode().strip()
        if sig:
            log.info(f"  [SIGN] Signature generated: {sig[:32]}...")
        else:
            log.warning(f"  [SIGN] Empty signature from PowerShell: {stderr.decode().strip()}")
        return sig
    except asyncio.TimeoutError:
        log.error("  [SIGN] PowerShell timed out after 30s")
        return ""
    except Exception as e:
        log.error(f"  [SIGN] Failed to generate PowerShell signature: {e}")
        return ""

def build_keepalive():
    inner_bytes = b'\x20\x01\x2a\x00'
    outer_bytes = b'\x0a' + encode_varint(len(inner_bytes)) + inner_bytes
    compressor = zlib.compressobj(level=9, method=zlib.DEFLATED, wbits=-15)
    return compressor.compress(outer_bytes) + compressor.flush()

def _det_hash(s):
    """Deterministic hash using CRC32 (Python's hash() is randomized per process)."""
    return zlib.crc32(s.encode())

def generate_mock_time_bars(contract_id: int, count: int = 200):
    now = int(time.time() * 1000)
    bars = []
    for i in range(count):
        bar = TimeBar()
        t = now - (count - i) * 300000
        bar.bar_utc_time = t
        base = 17500.0 + (i * 2.5) + (_det_hash(str(i * contract_id)) % 50) / 10.0
        bar.scaled_open_price = int(base * 100)
        bar.scaled_high_price = int((base + 1.0 + (_det_hash(str(i * 7)) % 20) / 10.0) * 100)
        bar.scaled_low_price = int((base - 0.5 - (_det_hash(str(i * 13)) % 15) / 10.0) * 100)
        bar.scaled_close_price = int((base + 0.3 + (_det_hash(str(i * 3)) % 25) / 10.0) * 100)
        bar.trade_date = t
        volume = 100 + (_det_hash(str(i)) % 500)
        bar.scaled_volume = volume
        bar.tick_volume = volume
        bars.append(bar)
    return bars

def build_time_bar_report(request_id: int, contract_id: int, bars, is_complete: bool = True):
    report = TimeBarReport()
    report.request_id = request_id
    report.status_code = 0
    report.time_bars.extend(bars)
    now_ms = int(time.time() * 1000)
    report.up_to_utc_time = now_ms
    report.is_report_complete = is_complete
    report.reached_start_of_data = True
    return report

def build_historical_response(session_key: str, request_id: int = 1, contract_id: int = 1):
    bars = generate_mock_time_bars(contract_id, count=200)
    report = build_time_bar_report(request_id, contract_id, bars, is_complete=True)
    report_bytes = report.SerializeToString()
    inner_bytes = b'\x20\x01\x2a' + encode_varint(len(report_bytes)) + report_bytes
    outer_bytes = b'\x0a' + encode_varint(len(inner_bytes)) + inner_bytes
    compressor = zlib.compressobj(level=9, method=zlib.DEFLATED, wbits=-15)
    compressed = compressor.compress(outer_bytes) + compressor.flush()
    return compressed

async def handle_client(ws):
    addr = ws.remote_address
    log.info(f"[+] WS client connected from {addr}")

    last_activity = asyncio.get_event_loop().time()
    last_session_key = None
    keepalive_interval = 15

    async def keepalive_loop():
        nonlocal last_activity
        while True:
            await asyncio.sleep(keepalive_interval)
            idle = asyncio.get_event_loop().time() - last_activity
            if idle >= keepalive_interval:
                try:
                    ka = build_keepalive()
                    await ws.send(ka)
                    log.info(f"  [KEEPALIVE] Sent keepalive ({len(ka)} bytes, idle={idle:.0f}s)")
                except websockets.ConnectionClosed:
                    break
                except Exception as e:
                    log.warning(f"  [KEEPALIVE] Send failed: {e}")
                    break

    async def respond(session_key):
        if session_key:
            if session_key in _sig_cache:
                sig = _sig_cache[session_key]
                log.info("  [SIGN] Using cached signature for session")
            else:
                sig = await get_powershell_signature(session_key)
                if sig:
                    _sig_cache[session_key] = sig

            if not sig:
                log.warning("  [RESPOND] Signature generation failed — sending keepalive")
                compressed = build_keepalive()
                await ws.send(compressed)
                return

            compressed = build_historical_response(session_key)
            log.info(f"  [SEND] Sending historical data response ({len(compressed)} bytes) with mock bars...")
            await ws.send(compressed)
        else:
            log.warning("  [SESSION KEY] No session key — sending keepalive fallback.")
            compressed = build_keepalive()
            await ws.send(compressed)

    try:
        keepalive_task = asyncio.create_task(keepalive_loop())

        try:
            async for message in ws:
                last_activity = asyncio.get_event_loop().time()

                if isinstance(message, bytes):
                    log.info(f"  [BINARY] Received {len(message)} bytes")
                    try:
                        decompressed = zlib.decompress(message, -15)
                        log.info(f"  [BINARY] Decompressed: {len(decompressed)} bytes")
                    except Exception as ex:
                        log.error(f"  [BINARY] Failed to decompress: {ex}")
                        continue

                    session_key = None
                    idx = decompressed.find(b'\x42\x5f')
                    if idx != -1:
                        session_key = decompressed[idx+2 : idx+2+95].decode('ascii', errors='ignore')
                        log.info(f"  [SESSION KEY] Extracted session key: '{session_key}'")
                    else:
                        log.warning("  [SESSION KEY] Marker 0x425f not found in decompressed request.")

                    if session_key:
                        last_session_key = session_key
                    await respond(session_key or last_session_key)

                else:
                    log.info(f"  [TEXT] Received: {message[:500]}")
                    if message.strip() == "compress":
                        log.info("  [COMPRESSION] Handshake 'compress' received.")
                        continue

        except websockets.ConnectionClosed as e:
            log.info(f"  [CLOSED] {e.code} {e.reason}")
        finally:
            keepalive_task.cancel()
            try:
                await keepalive_task
            except asyncio.CancelledError:
                pass

    except Exception as e:
        log.error(f"  [ERROR] {e}")
    finally:
        log.info(f"[-] {addr} disconnected")

async def process_request(connection, request):
    return None

async def main():
    log.info("=" * 60)
    log.info(f"[*] Volumetrica Historical Mock Server on ws://{config.VOL_HIST_HOST}:{config.VOL_HIST_PORT}")
    log.info(f"[*] Full log: {LOG_FILE}")
    log.info("=" * 60)
    log.info("Make sure hosts file has:")
    log.info(f"  {config.VOL_HIST_HOSTS_ENTRY}")
    log.info("=" * 60)

    logging.getLogger("websockets.server").setLevel(logging.WARNING)

    async with websockets.serve(
        handle_client, config.VOL_HIST_HOST, config.VOL_HIST_PORT,
        process_request=process_request, ping_interval=10, ping_timeout=5, close_timeout=30,
    ):
        await asyncio.Future()

if __name__ == "__main__":
    asyncio.run(main())
