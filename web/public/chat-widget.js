/*
 * GrowthDesk website chat widget (Day 6). Add it to any page:
 *
 *   <script src="https://growthdesk.narasimhasn.com/chat-widget.js"
 *           data-workspace="harbourline" data-key="wk_..." data-api="https://api.growthdesk.narasimhasn.com"></script>
 *
 * data-api defaults to this page's own origin (the dev server proxies /api to the gateway). With no data-key, the
 * widget reads ?ws= and ?key= from the page address, which is how chat-demo.html is used locally.
 * Messages go to the workspace's inbox as a web chat; the team's replies appear here within a few seconds.
 */
(function () {
  'use strict';
  var script = document.currentScript;
  var params = new URLSearchParams(window.location.search);
  var ws = (script && script.dataset.workspace) || params.get('ws');
  var key = (script && script.dataset.key) || params.get('key');
  var api = ((script && script.dataset.api) || window.location.origin).replace(/\/$/, '');
  if (!ws || !key) {
    console.warn('GrowthDesk chat: set data-workspace and data-key (or ?ws= and ?key=)');
    return;
  }
  var base = api + '/api/hooks/' + encodeURIComponent(ws) + '/chat';
  var storeKey = 'growthdesk-chat-' + ws;
  var token = null;
  var lastAt = null;
  var seen = {};
  var timer = null;

  function load() {
    try { return JSON.parse(window.sessionStorage.getItem(storeKey) || 'null'); } catch { return null; }
  }
  function save(v) {
    try { window.sessionStorage.setItem(storeKey, JSON.stringify(v)); } catch { /* private mode */ }
  }

  // ---- markup ----
  var css = '' +
    '.gdc-btn{position:fixed;right:20px;bottom:20px;z-index:2147483000;border:0;border-radius:999px;padding:12px 18px;' +
    'background:#0f766e;color:#fff;font:600 15px system-ui,sans-serif;box-shadow:0 6px 20px rgba(0,0,0,.25);cursor:pointer}' +
    '.gdc-box{position:fixed;right:20px;bottom:76px;z-index:2147483000;width:min(360px,calc(100vw - 40px));height:min(480px,70vh);' +
    'display:none;flex-direction:column;background:#fff;color:#111;border-radius:14px;overflow:hidden;' +
    'box-shadow:0 10px 40px rgba(0,0,0,.3);font:14px/1.4 system-ui,sans-serif}' +
    '.gdc-box.open{display:flex}' +
    '.gdc-head{background:#0f766e;color:#fff;padding:12px 14px;font-weight:600}' +
    '.gdc-log{flex:1;overflow-y:auto;padding:12px;display:flex;flex-direction:column;gap:8px;background:#f6f7f8}' +
    '.gdc-msg{max-width:80%;padding:8px 11px;border-radius:12px;white-space:pre-wrap;word-wrap:break-word}' +
    '.gdc-visitor{align-self:flex-end;background:#0f766e;color:#fff}' +
    '.gdc-team{align-self:flex-start;background:#fff;border:1px solid #e3e5e8}' +
    '.gdc-note{align-self:center;color:#666;font-size:12px;text-align:center}' +
    '.gdc-form{display:flex;gap:6px;padding:10px;border-top:1px solid #e3e5e8}' +
    '.gdc-form input{flex:1;min-width:0;padding:8px 10px;border:1px solid #cfd3d8;border-radius:8px;font:inherit}' +
    '.gdc-form button{border:0;border-radius:8px;padding:8px 12px;background:#0f766e;color:#fff;font:inherit;cursor:pointer}' +
    '@media (prefers-color-scheme: dark){.gdc-box{background:#1b1d21;color:#eee}.gdc-log{background:#141619}' +
    '.gdc-team{background:#23262b;border-color:#30343a}.gdc-form{border-color:#30343a}' +
    '.gdc-form input{background:#141619;color:#eee;border-color:#3a3f46}}';
  var style = document.createElement('style');
  style.textContent = css;
  document.head.appendChild(style);

  var button = el('button', 'gdc-btn', 'Chat with us');
  button.type = 'button';
  button.setAttribute('aria-expanded', 'false');
  var box = el('div', 'gdc-box');
  box.setAttribute('role', 'dialog');
  box.setAttribute('aria-label', 'Chat');
  var head = el('div', 'gdc-head', 'Chat');
  var log = el('div', 'gdc-log');
  log.setAttribute('aria-live', 'polite');
  var form = el('form', 'gdc-form');
  var input = el('input');
  input.placeholder = 'Type a message…';
  input.maxLength = 1000;
  input.setAttribute('aria-label', 'Message');
  var send = el('button', null, 'Send');
  send.type = 'submit';
  form.appendChild(input);
  form.appendChild(send);
  box.appendChild(head);
  box.appendChild(log);
  box.appendChild(form);
  document.body.appendChild(box);
  document.body.appendChild(button);

  function el(tag, cls, text) {
    var e = document.createElement(tag);
    if (cls) e.className = cls;
    if (text) e.textContent = text;
    return e;
  }

  function line(kind, text, id) {
    if (id && seen[id]) return;
    if (id) seen[id] = true;
    var m = el('div', 'gdc-msg gdc-' + kind, text);
    if (kind === 'note') m.className = 'gdc-note';
    log.appendChild(m);
    log.scrollTop = log.scrollHeight;
  }

  // ---- talking to GrowthDesk ----
  function call(method, path, body) {
    var headers = { 'Content-Type': 'application/json' };
    if (token) headers['X-Chat-Session'] = token;
    return fetch(base + path, { method: method, headers: headers, body: body ? JSON.stringify(body) : undefined })
      .then(function (res) {
        if (res.status === 401) { token = null; save(null); throw new Error('ended'); }
        if (!res.ok) throw new Error('HTTP ' + res.status);
        return res.json();
      });
  }

  function start() {
    var stored = load();
    if (stored && stored.token) {
      token = stored.token;
      head.textContent = stored.workspace || 'Chat';
      line('note', stored.greeting || 'Welcome back.');
      return Promise.resolve();
    }
    return call('POST', '/sessions', { key: key }).then(function (s) {
      token = s.token;
      head.textContent = s.workspace;
      line('note', s.greeting);
      save({ token: s.token, workspace: s.workspace, greeting: s.greeting });
    });
  }

  function poll() {
    if (!token) return;
    call('GET', '/messages' + (lastAt ? '?after=' + encodeURIComponent(lastAt) : ''))
      .then(function (lines) {
        lines.forEach(function (l) {
          line(l.from === 'visitor' ? 'visitor' : 'team', (l.by && l.from !== 'visitor' ? l.by + ': ' : '') + l.text, l.id);
          lastAt = l.at;
        });
      })
      .catch(function () { /* try again on the next tick */ });
  }

  button.addEventListener('click', function () {
    var open = !box.classList.contains('open');
    box.classList.toggle('open', open);
    button.setAttribute('aria-expanded', String(open));
    if (open && !token) {
      start().then(poll).catch(function () { line('note', 'Chat is not available right now.'); });
    }
    if (open && !timer) timer = window.setInterval(poll, 4000);
    if (open) input.focus();
  });

  form.addEventListener('submit', function (e) {
    e.preventDefault();
    var text = input.value.trim();
    if (!text || !token) return;
    input.value = '';
    call('POST', '/messages', { text: text })
      .then(function (r) { line('visitor', text, r.id); })
      .catch(function (err) {
        line('note', err.message === 'ended' ? 'This chat has ended. Close and open it again to start a new one.' : 'Not sent. Please try again.');
      });
  });
})();
