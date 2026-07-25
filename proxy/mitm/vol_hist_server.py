"""
vol_hist_server.py — Mock Volumetrica Historical Server

Listens on port 12010 via WebSocket, intercepts Deepchart.exe's connection.
Responds with {"IsComplete":true} as a valid compressed protobuf so Deepchart doesn't hang/time out.
"""
# made by illnoobis
import asyncio, logging, datetime, json, zlib, os, random
import websockets
import config

def cleanup_old_logs(log_dir: str, pattern: str, keep: int = 10):
    """Remove old log files, keeping only the most recent `keep` files."""
    try:
        files = sorted(
            (f for f in os.listdir(log_dir) if f.startswith(pattern.replace("*", ""))),
            key=lambda f: os.path.getmtime(os.path.join(log_dir, f)),
            reverse=True
        )
        for old in files[keep:]:
            try:
                os.remove(os.path.join(log_dir, old))
            except Exception:
                pass
    except Exception:
        pass

os.makedirs(config.LOG_DIR, exist_ok=True)
cleanup_old_logs(config.LOG_DIR, "vol_hist_", keep=10)
LOG_FILE = os.path.join(config.LOG_DIR, f"vol_hist_{datetime.datetime.now().strftime('%Y%m%d_%H%M%S')}.log")

logging.basicConfig(
    level=getattr(logging, config.LOG_LEVEL.upper(), logging.DEBUG),
    format="%(asctime)s [%(levelname)s] %(message)s",
    handlers=[logging.StreamHandler(), logging.FileHandler(LOG_FILE)],
)
log = logging.getLogger("vol-hist")

# Cache for PowerShell signatures (session_key -> signature)
_sig_cache = {}

# Generate mock historical bars for common contracts (NQ, ES, etc.)
def generate_mock_time_bars(contract_id: int, count: int = 100):
    """Generate mock TimeBar protobuf data for a given contract."""
    import time
    import random
    from datetime import datetime, timezone, timedelta
    
    now = datetime.now(timezone.utc)
    base_time = int((now - timedelta(minutes=count)).timestamp() * 1000)
    
    bars = []
    base_price = 21000 if contract_id == 1 else (4500 if contract_id == 2 else 10000)
    
    for i in range(count):
        # Generate OHLC with some randomness
        open_price = base_price + random.randint(-50, 50)
        close_price = open_price + random.randint(-20, 20)
        high_price = max(open_price, close_price) + random.randint(0, 15)
        low_price = min(open_price, close_price) - random.randint(0, 15)
        volume = random.randint(100, 10000)
        
        # Encode as protobuf TimeBar (simplified)
        # TimeBar fields: utc_time_ms, open, high, low, close, volume, trades
        bar_bytes = (
            encode_varint(8) + encode_varint(base_time + i * 60000) +  # field 1: utc_time_ms
            encode_varint(16) + encode_varint(open_price * 100) +       # field 2: open (scaled)
            encode_varint(24) + encode_varint(high_price * 100) +       # field 3: high
            encode_varint(32) + encode_varint(low_price * 100) +        # field 4: low
            encode_varint(40) + encode_varint(close_price * 100) +      # field 5: close
            encode_varint(48) + encode_varint(volume) +                 # field 6: volume
            encode_varint(56) + encode_varint(volume)                   # field 7: trades (approx)
        )
        bars.append(bar_bytes)
        base_price = close_price  # Next bar starts from this close
    
    return bars


def build_time_bar_report(request_id: int, contract_id: int, bars: list, is_complete: bool = True):
    """Build a TimeBarReport protobuf response."""
    # TimeBarReport fields:
    # 1: request_id (varint)
    # 2: status_code (varint) 
    # 3: is_report_complete (bool)
    # 4: reached_start_of_data (bool)
    # 5: text_message (string)
    # 6: time_bars (repeated TimeBar)
    # 7: contract_id (varint)
    
    status_code = 0  # Success
    
    # Build time_bars repeated field
    bars_data = b''
    for bar in bars:
        bars_data += encode_varint(50) + encode_varint(len(bar)) + bar  # field 6: time_bars (repeated)
    
    report = (
        encode_varint(8) + encode_varint(request_id) +          # field 1: request_id
        encode_varint(16) + encode_varint(status_code) +        # field 2: status_code
        encode_varint(24) + (b'\x01' if is_complete else b'\x00') +  # field 3: is_report_complete
        encode_varint(32) + b'\x01' +                            # field 4: reached_start_of_data = true
        encode_varint(40) + encode_varint(0) + b'OK' +          # field 5: text_message (empty/OK)
        bars_data +                                              # field 6: time_bars (repeated)
        encode_varint(56) + encode_varint(contract_id)          # field 7: contract_id
    )
    
    return report


def build_historical_response(session_key: str, request_id: int = 1, contract_id: int = 1):
    """Build a complete historical data response with actual bar data."""
    # Generate mock bars
    bars = generate_mock_time_bars(contract_id, count=200)
    
    # Build TimeBarReport
    report = build_time_bar_report(request_id, contract_id, bars, is_complete=True)
    
    # Wrap in outer protobuf structure (same as keepalive but with report)
    inner_bytes = b'\x20\x01\x2a' + encode_varint(len(report)) + report
    outer_bytes = b'\x0a' + encode_varint(len(inner_bytes)) + inner_bytes
    
    compressor = zlib.compressobj(level=9, method=zlib.DEFLATED, wbits=-15)
    compressed = compressor.compress(outer_bytes) + compressor.flush()
    
    return compressed


def encode_varint(value):
    """Encode an integer as a protobuf varint."""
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


def get_powershell_signature(key: str) -> str:
    """
    Generate Rijndael-256 CBC signature via PowerShell.
    Python's cryptography lib only supports AES-128 (not Rijndael-256 block size),
    so we call .NET directly via PowerShell.  The result is cached per session key.
    """
    import subprocess, time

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
$cs.Dispose(); $ms.Dispose(); $rijndael.Dispose(); $pbkdf2.Dispose(); $rng.Dispose()
$result = New-Object Byte[] (32 + 32 + $encryptedBytes.Length)
[System.Buffer]::BlockCopy($salt, 0, $result, 0, 32)
[System.Buffer]::BlockCopy($iv, 0, $result, 32, 32)
[System.Buffer]::BlockCopy($encryptedBytes, 0, $result, 64, $encryptedBytes.Length)
[System.Convert]::ToBase64String($result)
"""
    try:
        log.info(f"  [SIGN] Invoking PowerShell to encrypt '-' with session key...")
        t0 = time.time()
        res = subprocess.run(
            ["powershell", "-NoProfile", "-Command", ps_script],
            capture_output=True, text=True, timeout=30,
        )
        elapsed = time.time() - t0
        if res.returncode != 0:
            log.error(f"  [SIGN] PowerShell failed (exit={res.returncode}): {res.stderr[:200]}")
            return ""
        sig = res.stdout.strip()
        if not sig:
            log.error(f"  [SIGN] PowerShell returned empty output")
            return ""
        log.info(f"  [SIGN] Signature generated ({len(sig)} chars) in {elapsed:.1f}s")
        return sig
    except subprocess.TimeoutExpired:
        log.error("  [SIGN] PowerShell timed out after 30s")
        return ""
    except Exception as e:
        log.error(f"  [SIGN] Failed to generate signature: {e}")
        return ""


def build_keepalive():
    inner_bytes = b'\x20\x01\x2a\x00'
    outer_bytes = b'\x0a' + encode_varint(len(inner_bytes)) + inner_bytes
    compressor = zlib.compressobj(level=9, method=zlib.DEFLATED, wbits=-15)
    return compressor.compress(outer_bytes) + compressor.flush()

async def handle_client(ws):
    addr = ws.remote_address
    log.info(f"[+] WS client connected from {addr}")
    use_compression = False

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
            # Use cached signature if available
            if session_key in _sig_cache:
                sig = _sig_cache[session_key]
                log.info(f"  [SIGN] Using cached signature for session")
            else:
                sig = get_powershell_signature(session_key)
                if sig:
                    _sig_cache[session_key] = sig

            if not sig:
                log.warning("  [RESPOND] Signature generation failed — sending unsigned fallback")
                compressed = build_keepalive()
                await ws.send(compressed)
                return

            # Check if this is a historical data request (has session key, expecting real data)
            # Send actual historical bar data instead of just keepalive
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
                        log.error(f"  [BINARY] Failed to decompress raw request: {ex}")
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
                        use_compression = True
                        log.info("  [COMPRESSION] Handshake 'compress' received. Compression enabled.")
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
    """Handle any connection that fails the WebSocket handshake gracefully."""
    return None  # None = continue with normal WebSocket handshake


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
        handle_client,
        config.VOL_HIST_HOST,
        config.VOL_HIST_PORT,
        process_request=process_request,
        ping_interval=10,
        ping_timeout=5,
        close_timeout=30,
    ):
        await asyncio.Future()


if __name__ == "__main__":
    asyncio.run(main())
