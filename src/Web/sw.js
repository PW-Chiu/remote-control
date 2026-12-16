// 把整套網頁存在 iPad 裡：之後提供網頁的那台電腦關著，也能從主畫面圖示打開，再直接連到清單裡的其他電腦。
// 只存下面這些網頁檔案；遠端的檔案、縮圖和連線都不經過這裡。只有 HTTPS 網址才會啟用（瀏覽器的規定）。
// @VERSION@ 由 WebServer 換成所有網頁檔案的雜湊：內容一變，瀏覽器就重新下載整套，不會新舊混用。
'use strict';
var CACHE = 'rc-page-@VERSION@';
var FILES = ['/', '/linux', '/devices.js', '/xterm.js', '/addon-fit.js', '/xterm.css', '/icon.png?v=3', '/manifest.json'];

self.addEventListener('install', function (e) {
  e.waitUntil(caches.open(CACHE).then(function (c) {
    return c.addAll(FILES.map(function (f) { return new Request(f, { cache: 'reload' }); }));   // 有一個失敗就整套不換
  }).then(function () { return self.skipWaiting(); }));
});

self.addEventListener('activate', function (e) {
  e.waitUntil(caches.keys().then(function (ks) {
    return Promise.all(ks.filter(function (k) { return k.indexOf('rc-page-') === 0 && k !== CACHE; }).map(function (k) { return caches.delete(k); }));
  }).then(function () { return self.clients.claim(); }));
});

self.addEventListener('fetch', function (e) {
  var u = new URL(e.request.url);
  if (e.request.method !== 'GET' || u.origin !== self.location.origin || u.searchParams.has('ping')) return;   // ping：檢查這台有沒有上線，不能用存起來的
  var p = u.pathname === '/index.html' ? '/' : u.pathname;
  var f = FILES.filter(function (x) { return x.split('?')[0] === p; })[0];
  if (!f) return;
  e.respondWith(caches.open(CACHE).then(function (c) { return c.match(f); }).then(function (r) { return r || fetch(e.request); }));
});
