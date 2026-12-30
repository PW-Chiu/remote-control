// 電腦清單（遠端桌面頁和 Linux 頁共用）。網頁由「入口電腦」提供，但連線直接連到清單裡選的那台，
// 所以主畫面只要一個圖示。清單和記住的密碼只存在這台裝置的瀏覽器裡。
'use strict';
var Devices = (function () {
  var SELF = 'self', WEB_PORT = 5961, HTTPS = location.protocol === 'https:';
  function load(k, d) { try { var v = localStorage.getItem('rc.' + k); return v === null ? d : JSON.parse(v); } catch (e) { return d; } }
  function save(k, v) { try { if (v === null) localStorage.removeItem('rc.' + k); else localStorage.setItem('rc.' + k, JSON.stringify(v)); } catch (e) {} }
  function t(zh, en) { return load('lang', /^zh/i.test(navigator.language || '') ? 'zh' : 'en') === 'en' ? en : zh; }

  // 用 HTTPS 開網頁時，其他電腦也要走它們的 HTTPS（tailscale serve，443 埠，不用寫）；5961 只會講 HTTP，一定連不上。
  // 以前存成 :5961 的也在這裡改掉，不用重新輸入
  function fixPort(addr) { return HTTPS ? String(addr).replace(/:(5961|443)$/, '') : addr; }
  function others() {
    var a = load('devices', []);
    return Array.isArray(a) ? a.map(function (d) { return { id: d.id, name: d.name, addr: fixPort(d.addr) }; }) : [];
  }
  function list() {
    return [{ id: SELF, name: load('selfName', '') || t('入口電腦', 'Entry PC'), addr: location.host }].concat(others());
  }
  function find(id) { return list().filter(function (d) { return d.id === id; })[0] || null; }
  // key：'device' = 遠端桌面目前選的；'linuxDevice' = Linux 要經過哪一台
  function selected(key) { return find(load(key, null)) || find(load('device', SELF)) || find(SELF); }
  function select(key, id) { save(key, id); }

  // 入口電腦沿用原本的 rc.pw，舊的「記住密碼」不用重新輸入
  function pw(id) { return id === SELF ? load('pw', null) : (load('devPw', {}) || {})[id] || null; }
  function setPw(id, v) {
    if (id === SELF) { save('pw', v || null); return; }
    var m = load('devPw', {}) || {};
    if (v) m[id] = v; else delete m[id];
    save('devPw', m);
  }

  // 「100.1.2.3」「http://100.1.2.3:5961/」「my-pc」都可以；沒寫埠就用 5961（HTTPS 用 443）。格式不對回傳 null
  function normalize(s) {
    s = String(s).trim().replace(/^[a-z]+:\/\//i, '').replace(/[\/?#].*$/, '').toLowerCase();
    var m = /^(\[[0-9a-f:]+\]|[a-z0-9](?:[a-z0-9.-]*[a-z0-9])?)(?::(\d{1,5}))?$/.exec(s);
    if (!m) return null;
    if (/^[\d.]+$/.test(m[1]) && !(/^\d{1,3}(\.\d{1,3}){3}$/.test(m[1]) && m[1].split('.').every(function (n) { return +n < 256; }))) return null;
    var port = m[2] ? +m[2] : WEB_PORT;
    return port > 0 && port < 65536 ? fixPort(m[1] + ':' + port) : null;
  }
  // HTTPS 憑證只認完整名稱：IP 和短名稱（my-pc）一定連不上
  function needsFullName(addr) { var h = addr.replace(/:\d+$/, ''); return HTTPS && (h.charAt(0) === '[' || /^[\d.]+$/.test(h) || h.indexOf('.') < 0); }
  // 密碼靠 Tailscale 加密：不是 Tailscale 的位址要先提醒
  function isTailscale(addr) {
    var h = addr.replace(/:\d+$/, ''), m = /^(\d+)\.(\d+)\.\d+\.\d+$/.exec(h);
    if (m) return (+m[1] === 100 && +m[2] >= 64 && +m[2] < 128) || +m[1] === 127;
    return h.indexOf('[fd7a:115c:a1e0:') === 0 || /\.ts\.net$/.test(h) || h.indexOf('.') < 0;
  }

  function wsUrl(id, path) { return (HTTPS ? 'wss://' : 'ws://') + find(id).addr + path; }
  function httpBase(id) { return id === SELF ? '' : location.protocol + '//' + find(id).addr; }

  function remove(id) {
    save('devices', others().filter(function (d) { return d.id !== id; }));
    setPw(id, null);
    save('sshId.' + id, null);
    ['device', 'linuxDevice'].forEach(function (k) { if (load(k, null) === id) save(k, null); });
  }

  // ---------- 上線指示燈 ----------
  // 載得到那台被控端的圖示 = 已上線。用圖片而不是 fetch：被控端沒開時 tailscale serve 仍會回 502，圖片才分得出來；
  // 舊版被控端也能用，而且不會碰到密碼（不會被記成登入失敗）。
  var PING_EVERY = 10000, PING_MAX = 6000, up = {};   // up[位址] = { on: true/false/undefined, at: 上次檢查, busy }
  function lampText(on) { return on === undefined ? t('檢查中', 'Checking') : on ? t('已上線', 'Online') : t('未上線', 'Offline'); }
  function paintLamp(el) {
    var on = (up[el.dataset.addr] || {}).on;
    el.className = 'lamp' + (on === undefined ? '' : on ? ' up' : ' down');
    el.title = lampText(on); el.setAttribute('aria-label', lampText(on));
  }
  function ping(addr) {
    var u = up[addr] = up[addr] || {}, now = Date.now();
    if (u.busy || (u.at && now - u.at < PING_EVERY)) return;
    u.busy = true;
    var img = new Image(), timer = setTimeout(function () { end(false); }, PING_MAX);
    function end(on) {
      if (!img) return;
      clearTimeout(timer); img.onload = img.onerror = null; img.src = ''; img = null;
      u.busy = false; u.at = Date.now(); u.on = on;
      [].forEach.call(document.querySelectorAll('.lamp'), function (el) { if (el.dataset.addr === addr) paintLamp(el); });
    }
    img.onload = function () { end(true); };
    img.onerror = function () { end(false); };
    img.src = location.protocol + '//' + addr + '/icon.png?ping=' + now;
  }
  // 只檢查看得到的清單：遠端操作中（清單收起來）或切到別的 App 時不發任何東西
  function pingVisible() {
    if (document.hidden) return;
    [].forEach.call(document.querySelectorAll('.lamp'), function (el) { if (el.getClientRects().length) ping(el.dataset.addr); });
  }
  setInterval(pingVisible, 1000);

  // ---------- 畫面 ----------
  var css = document.createElement('style');
  css.textContent =
    '.devs{display:flex;flex-direction:column;gap:8px;margin:0 0 14px;max-height:236px;overflow-y:auto;-webkit-overflow-scrolling:touch}' +
    '.dev{display:flex;align-items:stretch;flex:0 0 auto;border-radius:14px;background:rgba(255,255,255,.5);border:1.5px solid transparent;color:#111}' +
    '.dev.on{background:rgba(255,255,255,.9);border-color:#546278}' +
    '.dev button{border:0;background:none;color:inherit;font:inherit;cursor:pointer}' +
    '.dev .go{flex:1;min-width:0;text-align:left;padding:8px 4px 8px 12px}' +
    '.dev b,.dev small{display:block;overflow:hidden;text-overflow:ellipsis;white-space:nowrap}' +
    '.dev b{font-weight:600}.dev small{font-size:12px;opacity:.62}' +
    '.lamp{flex:0 0 auto;align-self:center;width:11px;height:11px;margin-left:14px;border-radius:50%;background:#a9afba}' +
    '.lamp.up{background:#2fb457;box-shadow:0 0 0 3px rgba(47,180,87,.22)}.lamp.down{background:#d93a34;box-shadow:0 0 0 3px rgba(217,58,52,.18)}' +
    '.dev .ed{flex:0 0 46px;font-size:16px;opacity:.7}' +
    '.devadd{width:100%;padding:9px;margin:0 0 14px;border-radius:999px;border:1px solid rgba(0,0,0,.06);background:rgba(255,255,255,.62);color:#111;font:inherit;cursor:pointer}' +
    '.devs.dark .dev{background:rgba(255,255,255,.08);color:#fff}.devs.dark .dev.on{background:rgba(255,255,255,.2);border-color:rgba(255,255,255,.5)}' +
    '#devDlg{position:fixed;inset:0 0 auto;height:var(--full);z-index:60;display:flex;align-items:flex-start;justify-content:center;padding:calc(env(safe-area-inset-top) + 40px) 16px 16px;background:rgba(0,0,0,.45);overflow-y:auto;touch-action:auto}' +
    '#devDlg form{width:100%;max-width:380px;padding:22px;border-radius:26px;background:#f1f3f7;color:#111;box-shadow:0 20px 60px rgba(0,0,0,.35)}' +
    '#devDlg h2{margin:0 0 14px;font-size:20px}#devDlg label{display:block;margin:0 0 12px;font-size:13px;color:#555b66}' +
    '#devDlg input{display:block;width:100%;margin-top:4px;padding:11px 13px;border-radius:12px;border:1px solid rgba(0,0,0,.12);background:#fff;color:#111;font:inherit;font-size:17px;-webkit-user-select:text;user-select:text}' +
    '#devDlg input:disabled{opacity:.55}#devDlg .m{min-height:20px;font-size:13px;color:#c4302b}' +
    '#devDlg .b{display:flex;gap:8px;margin-top:10px}#devDlg .b button{flex:1;padding:11px;border-radius:999px;border:1px solid rgba(0,0,0,.08);background:#fff;color:#111;font:inherit;cursor:pointer}' +
    '#devDlg .b .ok{background:#546278;color:#fff;font-weight:600}#devDlg .b .del{color:#c4302b}';
  document.head.appendChild(css);

  /** 把清單畫進 el。o：{ current, onPick(id), onChange(), edit: 可否新增修改, dark } */
  function render(el, o) {
    el.textContent = '';
    var box = document.createElement('div');
    box.className = 'devs' + (o.dark ? ' dark' : '');
    list().forEach(function (d) {
      var row = document.createElement('div'); row.className = 'dev' + (d.id === o.current ? ' on' : '');
      var lamp = document.createElement('span'); lamp.setAttribute('role', 'img'); lamp.dataset.addr = d.addr; paintLamp(lamp);
      lamp.addEventListener('click', function () { o.onPick(d.id); });
      row.appendChild(lamp);
      var go = document.createElement('button'); go.type = 'button'; go.className = 'go';
      go.setAttribute('aria-pressed', d.id === o.current ? 'true' : 'false');
      var b = document.createElement('b'), s = document.createElement('small');
      b.textContent = d.name; s.textContent = d.addr;
      go.appendChild(b); go.appendChild(s);
      go.addEventListener('click', function () { o.onPick(d.id); });
      row.appendChild(go);
      if (o.edit) {
        var ed = document.createElement('button'); ed.type = 'button'; ed.className = 'ed'; ed.textContent = '✎';
        ed.setAttribute('aria-label', t('修改 ', 'Edit ') + d.name);
        ed.addEventListener('click', function () { dialog(d, o.onChange); });
        row.appendChild(ed);
      }
      box.appendChild(row);
    });
    el.appendChild(box);
    pingVisible();
    if (o.edit) {
      var add = document.createElement('button'); add.type = 'button'; add.className = 'devadd';
      add.textContent = t('＋ 新增電腦', '+ Add a PC');
      add.addEventListener('click', function () { dialog(null, function (id) { if (id) o.onPick(id); else o.onChange(); }); });
      el.appendChild(add);
    }
  }

  /** 新增（d = null）或修改。完成後呼叫 done(id)；刪除時 done(null)。 */
  function dialog(d, done) {
    var self = d && d.id === SELF;
    var w = document.createElement('div'); w.id = 'devDlg';
    var f = document.createElement('form'); f.noValidate = true;
    function field(label, value, ph) {
      var l = document.createElement('label'), i = document.createElement('input');
      l.textContent = label; i.value = value; i.placeholder = ph || '';
      i.autocapitalize = 'off'; i.autocomplete = 'off'; i.spellcheck = false; i.setAttribute('autocorrect', 'off');
      l.appendChild(i); f.appendChild(l); return i;
    }
    var h = document.createElement('h2'); h.textContent = d ? t('修改電腦', 'Edit PC') : t('新增電腦', 'Add a PC'); f.appendChild(h);
    var name = field(t('名稱', 'Name'), d ? d.name : '', t('例如：實驗室電腦', 'e.g. Lab PC'));
    var addr = HTTPS
      ? field(t('HTTPS 網址（那台電腦也要先啟用 HTTPS）', 'HTTPS address (HTTPS must be set up on that PC too)'), d ? d.addr : '', 'my-pc.xxxx.ts.net')
      : field(t('Tailscale IP（網頁版的埠通常是 5961，可不填）', 'Tailscale IP (web port is usually 5961, optional)'), d ? d.addr : '', '100.x.x.x');
    addr.inputMode = 'url'; name.maxLength = 40;
    if (self) addr.disabled = true;
    var m = document.createElement('div'); m.className = 'm'; m.setAttribute('role', 'alert'); f.appendChild(m);
    var b = document.createElement('div'); b.className = 'b'; f.appendChild(b);
    function btn(text, cls, type) { var x = document.createElement('button'); x.type = type || 'button'; x.className = cls; x.textContent = text; b.appendChild(x); return x; }
    if (d && !self) btn(t('刪除', 'Delete'), 'del').addEventListener('click', function () {
      if (!confirm(t('從清單刪除「', 'Remove "') + d.name + t('」？（不會影響那台電腦）', '" from the list? (The PC itself is not affected)'))) return;
      remove(d.id); w.remove(); done(null);
    });
    btn(t('取消', 'Cancel'), '').addEventListener('click', function () { w.remove(); });
    btn(t('儲存', 'Save'), 'ok', 'submit');
    f.addEventListener('submit', function (e) {
      e.preventDefault();
      var n = name.value.trim();
      if (self) { save('selfName', n || null); w.remove(); done(SELF); return; }
      var a = normalize(addr.value);
      if (HTTPS && (!a || needsFullName(a))) { m.textContent = t('請輸入那台電腦的完整 HTTPS 網址，像 my-pc.xxxx.ts.net（不能用 IP）', 'Enter the full HTTPS address of that PC, such as my-pc.xxxx.ts.net (an IP will not work)'); return; }
      if (!a) { m.textContent = t('位址格式不對，請輸入像 100.64.1.2 的 Tailscale IP', 'Invalid address. Enter a Tailscale IP such as 100.64.1.2'); return; }
      if (list().some(function (x) { return x.addr === a && (!d || x.id !== d.id); })) { m.textContent = t('這台電腦已經在清單裡', 'This PC is already in the list'); return; }
      if (!isTailscale(a) && !confirm(t('這不是 Tailscale 位址，連線密碼和畫面不會加密。確定要儲存嗎？', 'This is not a Tailscale address, so the password and screen would not be encrypted. Save anyway?'))) return;
      var all = others(), id = d ? d.id : 'd' + Date.now().toString(36) + Math.random().toString(36).slice(2, 6);
      // 位址換了就可能是另一台電腦：不要把舊密碼送過去
      if (d && d.addr !== a) { setPw(id, null); save('sshId.' + id, null); }
      var item = { id: id, name: n || a.replace(/:\d+$/, ''), addr: a };
      if (d) all = all.map(function (x) { return x.id === id ? item : x; }); else all.push(item);
      save('devices', all);
      w.remove(); done(id);
    });
    w.appendChild(f); document.body.appendChild(w);
    if (!d) name.focus();
  }

  // 從主畫面圖示打開時，iPad 回報的網頁高度會少一條狀態列（820 變成 788），最下面就空一條：改用螢幕真正的高度。
  // 只有寬度剛好等於螢幕、而且只差一點點時才這樣做（分割畫面、鍵盤打開時照原本的高度）
  function full() {
    var h = innerHeight, s = innerWidth === screen.width ? screen.height : innerWidth === screen.height ? screen.width : 0;
    return navigator.standalone && s > h && s - h <= 60 ? s : h;
  }
  function setFull() { document.documentElement.style.setProperty('--full', full() + 'px'); }
  setFull();
  addEventListener('resize', setFull);

  // 頁面自己填：busy() 正在連線或操作中就回傳 true；notice(文字) 顯示提示
  var api = { SELF: SELF, busy: function () { return false; }, notice: function () {}, full: full, list: list, find: find, selected: selected, select: select, pw: pw, setPw: setPw,
    wsUrl: wsUrl, httpBase: httpBase, render: render, normalize: normalize, needsFullName: needsFullName, isTailscale: isTailscale };

  // 把網頁存在這台裝置裡（見 sw.js）：入口電腦關著也打得開，再直接連其他電腦
  if (window.isSecureContext && navigator.serviceWorker) {
    var reg = null, hadCtrl = !!navigator.serviceWorker.controller, newPage = false, told = false;
    navigator.serviceWorker.register('/sw.js', { updateViaCache: 'none' }).then(function (r) { reg = r; }).catch(function (e) { console.warn('sw', e); });
    if (navigator.storage && navigator.storage.persist) navigator.storage.persist().catch(function () {});
    // 新版網頁下載好了（sw.js 會馬上接手）：沒在用就自動重新整理；連線中先說一聲，斷開後再換，不打斷操作
    navigator.serviceWorker.addEventListener('controllerchange', function () {
      if (!hadCtrl) { hadCtrl = true; return; }        // 第一次存進這台裝置，不是新版
      newPage = true;
    });
    setInterval(function () {
      if (!newPage) return;
      if (!api.busy()) { location.reload(); return; }
      if (!told) { told = true; api.notice(t('網頁有新版，斷開後會自動更新', 'A new version of this page is ready. It updates after you disconnect.')); }
    }, 2000);
    // 從背景切回來時順便檢查有沒有新版（瀏覽器平常最多一天才檢查一次）
    document.addEventListener('visibilitychange', function () { if (!document.hidden && reg) reg.update().catch(function () {}); });
  }

  return api;
})();
