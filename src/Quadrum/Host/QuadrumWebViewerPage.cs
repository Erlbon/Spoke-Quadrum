namespace Quadrum.Host;

/// <summary>
/// Self-contained zero-install HTML5 + WebCodecs H.264 browser viewer served optionally on LAN/Tailscale
/// (cards 2578A, 2912A). Zero external CDNs, zero fonts fetched from the internet, zero phone-home.
/// Includes a compact pure-JS SHA-256/HMAC-SHA256 helper so PIN auth works where a browser disables
/// <c>crypto.subtle</c> because of the self-signed certificate.
/// </summary>
public static class QuadrumWebViewerPage
{
    public const string Html = """
<!DOCTYPE html>
<html lang="en">
<head>
<meta charset="utf-8" />
<meta name="viewport" content="width=device-width,initial-scale=1" />
<title>Spoke-Quadrum · LAN Viewer</title>
<style>
  :root {
    --bar-bg: linear-gradient(180deg, #e4e6ea, #c3c7cd);
    --bar-edge: #8e949c;
    --btn-bg: linear-gradient(180deg, #f2f3f5, #d3d6db);
    --btn-edge: #9aa0a8;
    --surface: #e7e9ed;
    --text: #1d2330;
    --subtext: #5a616c;
    --accent: #3c5f86;
    --danger: #a63a3a;
    --ok: #2d7a4f;
    --warn: #a66b14;
    --canvas: #141923;
  }
  @media (prefers-color-scheme: dark) {
    :root {
      --bar-bg: linear-gradient(180deg, #1e2535, #141923);
      --bar-edge: #313b4f;
      --btn-bg: linear-gradient(180deg, #273146, #1a2130);
      --btn-edge: #3b4760;
      --surface: #171c27;
      --text: #e6e9ef;
      --subtext: #9aa4b5;
      --accent: #e8a33d;
      --danger: #e06c6c;
      --ok: #4eba7d;
      --warn: #e8a33d;
      --canvas: #0e121a;
    }
  }
  * { box-sizing: border-box; }
  html, body { margin: 0; height: 100%; background: var(--canvas); color: var(--text); font-family: "Segoe UI", system-ui, sans-serif; overflow: hidden; }
  .shell { display: flex; flex-direction: column; height: 100%; }
  .bar { height: 28px; background: var(--bar-bg); border-bottom: 1px solid var(--bar-edge); display: flex; align-items: center; justify-content: space-between; padding: 0 8px; gap: 8px; user-select: none; }
  .double-rule { height: 4px; background: var(--surface); border-top: 1px solid var(--bar-edge); border-bottom: 1px solid var(--bar-edge); }
  .left { display: flex; align-items: center; gap: 7px; min-width: 0; }
  .dot { width: 8px; height: 8px; border-radius: 50%; background: var(--warn); flex: 0 0 auto; }
  .dot.ok { background: var(--ok); }
  .title { font-size: 12.5px; font-weight: 600; white-space: nowrap; overflow: hidden; text-overflow: ellipsis; }
  .meta { font-size: 11px; color: var(--subtext); white-space: nowrap; }
  .actions { display: flex; align-items: center; gap: 4px; }
  button, select { background: var(--btn-bg); color: var(--text); border: 1px solid var(--btn-edge); padding: 2px 8px; font-size: 11.5px; cursor: pointer; }
  button:hover, select:hover { border-color: var(--accent); }
  button.danger { color: var(--danger); }
  .viewport { flex: 1; position: relative; display: flex; align-items: center; justify-content: center; overflow: hidden; }
  canvas { max-width: 100%; max-height: 100%; object-fit: contain; outline: none; }
  .overlay { position: absolute; inset: 0; display: flex; align-items: center; justify-content: center; background: rgba(14,18,26,0.72); }
  .card { background: var(--surface); border: 1px solid var(--bar-edge); padding: 18px 20px; width: min(360px, 92vw); }
  .card h2 { margin: 0 0 6px; font-size: 15px; }
  .card p { margin: 0 0 12px; font-size: 12px; color: var(--subtext); }
  .card input { width: 100%; padding: 7px 9px; margin-bottom: 10px; font-size: 14px; font-family: Consolas, monospace; border: 1px solid var(--btn-edge); background: #fff; color: #111; }
  .card .err { color: var(--danger); font-size: 12px; min-height: 16px; margin-bottom: 8px; }
  .card .err.wait { color: var(--subtext); }
  .hidden { display: none !important; }
</style>
</head>
<body>
<div class="shell">
  <div class="bar">
    <div class="left">
      <span id="dot" class="dot"></span>
      <span id="title" class="title">Spoke-Quadrum</span>
      <span id="meta" class="meta">LAN browser viewer</span>
    </div>
    <div class="actions">
      <select id="appSelect" aria-label="Remote app or desktop" disabled><option value="0">Full desktop</option></select>
      <button id="cadBtn" type="button" disabled>Ctrl+Alt+Del</button>
      <button id="fsBtn" type="button">Full screen</button>
      <button id="discBtn" class="danger" type="button" disabled>Disconnect</button>
    </div>
  </div>
  <div class="double-rule"></div>
  <div class="viewport">
    <canvas id="screen" tabindex="0"></canvas>
    <div id="loginOverlay" class="overlay">
      <form id="loginForm" class="card">
        <h2>Connect to Quadrum host</h2>
        <p>Enter the access PIN that the other computer shows. The PIN is not stored.</p>
        <input id="pinInput" type="password" autocomplete="off" placeholder="Access PIN" required />
        <div id="errBox" class="err"></div>
        <button id="connectBtn" type="submit">Connect</button>
      </form>
    </div>
  </div>
</div>
<script>
(() => {
  // Pure-JS SHA-256 & HMAC-SHA256 so PIN auth works without crypto.subtle
  const K = new Uint32Array([
    0x428a2f98,0x71374491,0xb5c0fbcf,0xe9b5dba5,0x3956c25b,0x59f111f1,0x923f82a4,0xab1c5ed5,
    0xd807aa98,0x12835b01,0x243185be,0x550c7dc3,0x72be5d74,0x80deb1fe,0x9bdc06a7,0xc19bf174,
    0xe49b69c1,0xefbe4786,0x0fc19dc6,0x240ca1cc,0x2de92c6f,0x4a7484aa,0x5cb0a9dc,0x76f988da,
    0x983e5152,0xa831c66d,0xb00327c8,0xbf597fc7,0xc6e00bf3,0xd5a79147,0x06ca6351,0x14292967,
    0x27b70a85,0x2e1b2138,0x4d2c6dfc,0x53380d13,0x650a7354,0x766a0abb,0x81c2c92e,0x92722c85,
    0xa2bfe8a1,0xa81a664b,0xc24b8b70,0xc76c51a3,0xd192e819,0xd6990624,0xf40e3585,0x106aa070,
    0x19a4c116,0x1e376c08,0x2748774c,0x34b0bcb5,0x391c0cb3,0x4ed8aa4a,0x5b9cca4f,0x682e6ff3,
    0x748f82ee,0x78a5636f,0x84c87814,0x8cc70208,0x90befffa,0xa4506ceb,0xbef9a3f7,0xc67178f2
  ]);
  function sha256(bytes) {
    const l = bytes.length, bitLen = l * 8;
    const padLen = ((l + 9 + 63) >> 6) << 6;
    const buf = new Uint8Array(padLen);
    buf.set(bytes); buf[l] = 0x80;
    const dv = new DataView(buf.buffer);
    dv.setUint32(padLen - 4, bitLen >>> 0, false);
    dv.setUint32(padLen - 8, Math.floor(bitLen / 0x100000000), false);
    let h0=0x6a09e667,h1=0xbb67ae85,h2=0x3c6ef372,h3=0xa54ff53a,h4=0x510e527f,h5=0x9b05688c,h6=0x1f83d9ab,h7=0x5be0cd19;
    const w = new Uint32Array(64);
    for (let o = 0; o < padLen; o += 64) {
      for (let i = 0; i < 16; i++) w[i] = dv.getUint32(o + i * 4, false);
      for (let i = 16; i < 64; i++) {
        const s0 = ((w[i-15]>>>7)|(w[i-15]<<25)) ^ ((w[i-15]>>>18)|(w[i-15]<<14)) ^ (w[i-15]>>>3);
        const s1 = ((w[i-2]>>>17)|(w[i-2]<<15)) ^ ((w[i-2]>>>19)|(w[i-2]<<13)) ^ (w[i-2]>>>10);
        w[i] = (w[i-16] + s0 + w[i-7] + s1) >>> 0;
      }
      let a=h0,b=h1,c=h2,d=h3,e=h4,f=h5,g=h6,h=h7;
      for (let i = 0; i < 64; i++) {
        const S1 = ((e>>>6)|(e<<26)) ^ ((e>>>11)|(e<<21)) ^ ((e>>>25)|(e<<7));
        const ch = (e & f) ^ ((~e) & g);
        const t1 = (h + S1 + ch + K[i] + w[i]) >>> 0;
        const S0 = ((a>>>2)|(a<<30)) ^ ((a>>>13)|(a<<19)) ^ ((a>>>22)|(a<<10));
        const maj = (a & b) ^ (a & c) ^ (b & c);
        const t2 = (S0 + maj) >>> 0;
        h=g; g=f; f=e; e=(d+t1)>>>0; d=c; c=b; b=a; a=(t1+t2)>>>0;
      }
      h0=(h0+a)>>>0; h1=(h1+b)>>>0; h2=(h2+c)>>>0; h3=(h3+d)>>>0;
      h4=(h4+e)>>>0; h5=(h5+f)>>>0; h6=(h6+g)>>>0; h7=(h7+h)>>>0;
    }
    const out = new Uint8Array(32), odv = new DataView(out.buffer);
    [h0,h1,h2,h3,h4,h5,h6,h7].forEach((v,i)=>odv.setUint32(i*4,v,false));
    return out;
  }
  function hmacSha256Hex(keyStr, msgStr) {
    const enc = new TextEncoder();
    let k = enc.encode(keyStr);
    if (k.length > 64) k = sha256(k);
    const kp = new Uint8Array(64); kp.set(k);
    const oPad = new Uint8Array(64), iPad = new Uint8Array(64);
    for (let i=0;i<64;i++){ oPad[i]=kp[i]^0x5c; iPad[i]=kp[i]^0x36; }
    const m = enc.encode(msgStr);
    const inner = new Uint8Array(64 + m.length); inner.set(iPad); inner.set(m, 64);
    const ih = sha256(inner);
    const outer = new Uint8Array(64 + 32); outer.set(oPad); outer.set(ih, 64);
    return Array.from(sha256(outer)).map(b => b.toString(16).padStart(2,'0')).join('');
  }

  const canvas = document.getElementById('screen');
  const ctx = canvas.getContext('2d');
  const dot = document.getElementById('dot');
  const titleEl = document.getElementById('title');
  const metaEl = document.getElementById('meta');
  const appSelect = document.getElementById('appSelect');
  const cadBtn = document.getElementById('cadBtn');
  const fsBtn = document.getElementById('fsBtn');
  const discBtn = document.getElementById('discBtn');
  const loginOverlay = document.getElementById('loginOverlay');
  const loginForm = document.getElementById('loginForm');
  const pinInput = document.getElementById('pinInput');
  const errBox = document.getElementById('errBox');
  const connectBtn = document.getElementById('connectBtn');

  let ws = null, decoder = null, configured = false, remoteW = 0, remoteH = 0, frames = 0, activeWin = 0, viewOnly = false;

  function showMessage(text, waiting) { errBox.textContent = text; errBox.classList.toggle('wait', !!waiting); }
  function setViewOnly(value) {
    viewOnly = value;
    cadBtn.disabled = value;
    metaEl.textContent = value ? 'View only' : 'You can control this PC';
  }

  function sendJson(obj) { if (ws && ws.readyState === 1) ws.send(JSON.stringify(obj)); }

  function resetDecoder() {
    if (decoder) { try { decoder.close(); } catch {} decoder = null; }
    configured = false;
    if (!('VideoDecoder' in window)) {
      metaEl.textContent = 'WebCodecs VideoDecoder unavailable in this browser';
      return;
    }
    decoder = new VideoDecoder({
      output: frame => {
        if (canvas.width !== frame.displayWidth || canvas.height !== frame.displayHeight) {
          canvas.width = frame.displayWidth; canvas.height = frame.displayHeight;
        }
        remoteW = frame.displayWidth; remoteH = frame.displayHeight;
        ctx.drawImage(frame, 0, 0);
        frame.close();
        frames++;
        metaEl.textContent = `${viewOnly ? 'View only · ' : ''}${remoteW}×${remoteH} · ${frames} frames`;
      },
      error: e => { metaEl.textContent = 'Decode error: ' + e.message; }
    });
    decoder.configure({ codec: 'avc1.42E01F', optimizeForLatency: true });
    configured = true;
  }

  function handleVideo(buf) {
    if (buf.byteLength <= 18) return;
    const dv = new DataView(buf);
    const flags = dv.getUint8(1);
    const isKey = (flags & 1) !== 0;
    const tsUs = Number(dv.getBigUint64(6, false));
    const data = new Uint8Array(buf, 18);
    if (!decoder || !configured) resetDecoder();
    if (!decoder || !configured) return;
    if (frames === 0 && !isKey) return;
    try {
      decoder.decode(new EncodedVideoChunk({ type: isKey ? 'key' : 'delta', timestamp: tsUs, data }));
    } catch { resetDecoder(); sendJson({ type: 'request_keyframe', windowId: activeWin }); }
  }

  function connect(pin) {
    showMessage('');
    connectBtn.disabled = true;
    const proto = location.protocol === 'https:' ? 'wss:' : 'ws:';
    ws = new WebSocket(`${proto}//${location.host}/ws`);
    ws.binaryType = 'arraybuffer';
    ws.onmessage = ev => {
      if (ev.data instanceof ArrayBuffer) { handleVideo(ev.data); return; }
      const msg = JSON.parse(ev.data);
      if (msg.type === 'challenge') {
        titleEl.textContent = msg.hostName || 'Spoke-Quadrum';
        const proof = hmacSha256Hex(pin, `${msg.nonce}|web`);
        sendJson({ type: 'auth', pinProof: proof });
      } else if (msg.type === 'asking') {
        showMessage(`Waiting for someone at ${msg.hostName} to let you in…`, true);
      } else if (msg.type === 'access') {
        setViewOnly(msg.viewOnly);
      } else if (msg.type === 'ended') {
        showMessage(msg.reason);
      } else if (msg.type === 'auth_ack') {
        if (!msg.accepted) { showMessage(msg.reason || 'Authentication failed'); ws.close(); return; }
        showMessage('');
        loginOverlay.classList.add('hidden');
        dot.classList.add('ok');
        appSelect.disabled = false; discBtn.disabled = false; setViewOnly(msg.viewOnly);
        frames = 0; resetDecoder();
        sendJson({ type: 'list_windows' });
        sendJson({ type: 'start_stream', windowId: 0, fps: 30, preferHevc: false, audioEnabled: false });
        canvas.focus();
      } else if (msg.type === 'window_list') {
        appSelect.innerHTML = '<option value="0">Full desktop</option>';
        (msg.windows || []).forEach(w => {
          const opt = document.createElement('option');
          opt.value = String(w.windowId);
          opt.textContent = w.processName ? `${w.title} (${w.processName})` : w.title;
          appSelect.appendChild(opt);
        });
      } else if (msg.type === 'shortcut_refused') {
        alert(msg.reason);
      }
    };
    ws.onclose = () => {
      connectBtn.disabled = false;
      dot.classList.remove('ok');
      appSelect.disabled = true; cadBtn.disabled = true; discBtn.disabled = true;
      loginOverlay.classList.remove('hidden');
    };
  }

  loginForm.addEventListener('submit', e => { e.preventDefault(); connect(pinInput.value.trim()); });
  discBtn.addEventListener('click', () => { if (ws) ws.close(); });
  cadBtn.addEventListener('click', () => sendJson({ type: 'shortcut', windowId: activeWin, shortcut: 'CtrlAltDel' }));
  fsBtn.addEventListener('click', () => {
    if (!document.fullscreenElement) document.documentElement.requestFullscreen?.();
    else document.exitFullscreen?.();
  });
  appSelect.addEventListener('change', () => {
    activeWin = Number(appSelect.value) || 0;
    frames = 0; resetDecoder();
    sendJson({ type: 'start_stream', windowId: activeWin, fps: 30, preferHevc: false, audioEnabled: false });
  });

  function mapCoords(e) {
    const r = canvas.getBoundingClientRect();
    if (!r.width || !r.height || !remoteW || !remoteH) return null;
    return {
      x: Math.max(0, Math.min(remoteW - 1, Math.round((e.clientX - r.left) * remoteW / r.width))),
      y: Math.max(0, Math.min(remoteH - 1, Math.round((e.clientY - r.top) * remoteH / r.height)))
    };
  }
  const hostButton = [0, 2, 1, 3, 4]; // browsers count left, middle, right; the host left, right, middle
  canvas.addEventListener('mousemove', e => { const p = mapCoords(e); if (p) sendJson({ type: 'mouse', windowId: activeWin, mouseAction: 'move', x: p.x, y: p.y, width: remoteW, height: remoteH }); });
  canvas.addEventListener('mousedown', e => { if (e.button > 2) e.preventDefault(); canvas.focus(); const p = mapCoords(e); if (p && e.button in hostButton) sendJson({ type: 'mouse', windowId: activeWin, mouseAction: 'down', x: p.x, y: p.y, width: remoteW, height: remoteH, button: hostButton[e.button] }); });
  canvas.addEventListener('mouseup', e => { if (e.button > 2) e.preventDefault(); // back would leave this page
    const p = mapCoords(e); if (p && e.button in hostButton) sendJson({ type: 'mouse', windowId: activeWin, mouseAction: 'up', x: p.x, y: p.y, width: remoteW, height: remoteH, button: hostButton[e.button] }); });
  canvas.addEventListener('contextmenu', e => e.preventDefault());
  canvas.addEventListener('wheel', e => { const p = mapCoords(e); if (p) { e.preventDefault(); sendJson({ type: 'mouse', windowId: activeWin, mouseAction: 'wheel', x: p.x, y: p.y, width: remoteW, height: remoteH, wheelDelta: e.deltaY < 0 ? 120 : -120 }); } }, { passive: false });
  const heldKeys = new Set();
  function sendKey(code, isDown) {
    if (isDown) heldKeys.add(code); else heldKeys.delete(code);
    sendJson({ type: 'key', windowId: activeWin, virtualKey: code, isDown });
  }
  canvas.addEventListener('keydown', e => { if (e.keyCode > 0 && e.keyCode <= 255) { e.preventDefault(); sendKey(e.keyCode, true); } });
  canvas.addEventListener('keyup', e => { if (e.keyCode > 0 && e.keyCode <= 255) { e.preventDefault(); sendKey(e.keyCode, false); } });
  canvas.addEventListener('blur', () => [...heldKeys].forEach(code => sendKey(code, false))); // the keyup goes elsewhere
})();
</script>
</body>
</html>
""";
}
