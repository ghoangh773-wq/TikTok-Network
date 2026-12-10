# -*- coding: utf-8 -*-
"""
Social Video & Media Batch Downloader - Edge App Mode Edition
- Không dùng pywebview/pythonnet nên KHÔNG bao giờ bị lag hay treo COM thread!
- Chạy trên Microsoft Edge App Mode (--app=http://127.0.0.1:PORT) siêu mượt
- Hỗ trợ 4 engine: yt-dlp, gallery-dl, you-get, streamlink
"""
import os
import sys
import json
import socket
import threading
import subprocess
import webbrowser
from http.server import BaseHTTPRequestHandler, ThreadingHTTPServer
from urllib.parse import urlparse
import tkinter as tk
from tkinter import filedialog
from social_engine import SocialBatchDownloader

EDGE_PATHS = [
    r"C:\Program Files (x86)\Microsoft\Edge\Application\msedge.exe",
    r"C:\Program Files\Microsoft\Edge\Application\msedge.exe",
]

HTML_UI = """<!DOCTYPE html>
<html lang="vi">
<head>
<meta charset="UTF-8" />
<meta name="viewport" content="width=device-width, initial-scale=1.0" />
<title>Tải Video Mạng Xã Hội Hàng Loạt</title>
<style>
  * { box-sizing: border-box; margin: 0; padding: 0; font-family: 'Segoe UI', sans-serif; }
  body { background: #0f172a; color: #f8fafc; display: flex; height: 100vh; overflow: hidden; }
  .sidebar { width: 240px; background: #020617; border-right: 1px solid #1e293b; display: flex; flex-direction: column; padding: 16px 12px; }
  .brand { font-size: 16px; font-weight: 700; color: #38bdf8; margin-bottom: 4px; }
  .subbrand { font-size: 11px; color: #64748b; margin-bottom: 14px; }
  .section-label { font-size: 10px; font-weight: 700; color: #475569; text-transform: uppercase; margin: 10px 0 6px 4px; letter-spacing: 0.5px; }
  .nav-btn { background: #0f172a; color: #e2e8f0; border: none; padding: 9px 12px; border-radius: 8px; text-align: left; cursor: pointer; margin-bottom: 5px; font-size: 13px; transition: 0.15s; display: flex; align-items: center; gap: 8px; }
  .nav-btn:hover { background: #1e293b; }
  .nav-btn.active { background: #0284c7; color: #ffffff; font-weight: 600; }
  .main { flex: 1; display: flex; flex-direction: column; padding: 16px 20px; gap: 12px; overflow: hidden; }
  .header-bar { display: flex; justify-content: space-between; align-items: center; }
  .tab-title { font-size: 18px; font-weight: 700; color: #f8fafc; }
  .tab-badge { font-size: 11px; background: #1e293b; color: #38bdf8; padding: 4px 10px; border-radius: 999px; }
  .card { background: #1e293b; border-radius: 10px; padding: 12px; display: flex; flex-direction: column; gap: 10px; }
  textarea { width: 100%; height: 150px; background: #0f172a; border: 1px solid #334155; color: #f8fafc; padding: 10px; border-radius: 8px; font-family: Consolas, monospace; font-size: 12px; resize: none; outline: none; }
  .row { display: flex; align-items: center; gap: 10px; flex-wrap: wrap; font-size: 12px; }
  .btn-primary { background: #0284c7; color: #fff; border: none; padding: 9px 18px; border-radius: 6px; font-weight: 600; cursor: pointer; }
  .btn-primary:hover { background: #0369a1; }
  .btn-primary:disabled { opacity: 0.5; cursor: not-allowed; }
  .btn-stop { background: #dc2626; color: #fff; border: none; padding: 9px 14px; border-radius: 6px; cursor: pointer; }
  .btn-stop:disabled { opacity: 0.4; cursor: not-allowed; }
  .path { color: #38bdf8; font-weight: 600; }
  .progress-bg { width: 100%; height: 10px; background: #0f172a; border-radius: 6px; overflow: hidden; }
  .progress-fill { height: 100%; width: 0%; background: #38bdf8; transition: width 0.2s; }
  .log-box { flex: 1; background: #020617; padding: 10px; border-radius: 8px; font-family: Consolas, monospace; font-size: 11px; color: #cbd5e1; overflow-y: auto; white-space: pre-wrap; }
  .feed-wrap { display: none; flex: 1; flex-direction: column; background: #1e293b; border-radius: 10px; padding: 10px 12px; overflow: hidden; }
  .feed-header { display: flex; justify-content: space-between; align-items: center; margin-bottom: 8px; gap: 8px; flex-wrap: wrap; }
  .feed-subtabs { display: flex; gap: 6px; align-items: center; }
  .subtab-btn { background: #0f172a; color: #94a3b8; border: 1px solid #334155; padding: 4px 10px; border-radius: 6px; font-size: 11px; font-weight: 600; cursor: pointer; }
  .subtab-btn.active { background: #0284c7; color: #fff; border-color: #0284c7; }
  .feed-grid { flex: 1; display: grid; grid-template-columns: repeat(auto-fill, minmax(165px, 1fr)); gap: 10px; overflow-y: auto; padding-right: 4px; align-content: start; }
  .feed-card { background: #0f172a; border: 1px solid #334155; border-radius: 8px; overflow: hidden; display: flex; flex-direction: column; }
  .feed-card img { width: 100%; height: 150px; object-fit: cover; background: #020617; cursor: pointer; }
  .feed-info { padding: 7px; font-size: 11px; flex: 1; display: flex; flex-direction: column; justify-content: space-between; gap: 5px; }
  .feed-title { color: #e2e8f0; display: -webkit-box; -webkit-line-clamp: 2; -webkit-box-orient: vertical; overflow: hidden; line-height: 1.3; }
  .feed-author { color: #38bdf8; font-size: 10px; cursor: pointer; }
  .btn-mini { background: #0284c7; color: #fff; border: none; padding: 5px 8px; border-radius: 4px; font-size: 11px; font-weight: 600; cursor: pointer; width: 100%; }
  .btn-mini:hover { background: #0369a1; }
</style>
</head>
<body>
  <div class="sidebar">
    <div class="brand">📥 Social Downloader</div>
    <div class="subbrand">Edge App Mode • Siêu Mượt</div>

    <div class="section-label">Chọn Nền Tảng</div>
    <button class="nav-btn active" id="tab-youtube" onclick="switchTab('youtube')">📺 YouTube</button>
    <button class="nav-btn" id="tab-tiktok" onclick="switchTab('tiktok')">🎵 TikTok (No-Logo)</button>
    <button class="nav-btn" id="tab-douyin" onclick="switchTab('douyin')">🎶 Douyin (No-Logo)</button>
    <button class="nav-btn" id="tab-xiaohongshu" onclick="switchTab('xiaohongshu')">📕 Xiaohongshu (小红书)</button>
    <button class="nav-btn" id="tab-bilibili" onclick="switchTab('bilibili')">📺 Bilibili / Trung Quốc</button>
    <button class="nav-btn" id="tab-gallery" onclick="switchTab('gallery')">🖼️ Ảnh / Album (gallery-dl)</button>
    <button class="nav-btn" id="tab-live" onclick="switchTab('live')">🔴 Livestream (streamlink)</button>
    <button class="nav-btn" id="tab-all" onclick="switchTab('all')">🌐 Tổng hợp / Khác</button>

    <div class="section-label" style="margin-top:12px;">Công Cụ</div>
    <button class="nav-btn" onclick="loadTxtFile()">📄 Nạp danh sách .TXT</button>
    <button class="nav-btn" onclick="pickCookies()">🍪 Chọn file cookies.txt</button>
    <button class="nav-btn" onclick="pickFolder()">⚙️ Chọn thư mục gốc</button>
    <button class="nav-btn" onclick="openFolder()">📁 Mở thư mục tải</button>
  </div>

  <div class="main">
    <div class="header-bar">
      <div class="tab-title" id="tabTitle">📺 Tải Video YouTube Hàng Loạt</div>
      <div class="tab-badge" id="tabBadge">Hỗ trợ Video, Shorts, Playlist</div>
    </div>

    <div class="card">
      <textarea id="urlsInput" placeholder="Dán danh sách link YouTube (mỗi link 1 dòng)..."></textarea>
      <div class="row">
        <button class="btn-primary" id="btnStart" onclick="startBatch()">⬇ Tải Hàng Loạt</button>
        <button class="btn-stop" id="btnStop" onclick="stopBatch()" disabled>⏹ Dừng</button>
        <span>Chế độ:
          <select id="modeSelect" style="background:#0f172a;color:#fbbf24;border:1px solid #334155;padding:4px 8px;border-radius:4px;font-weight:600;">
            <option value="single">Video riêng lẻ</option>
            <option value="playlist">Toàn bộ Playlist (YouTube)</option>
            <option value="channel">Toàn bộ Kênh (YT / TikTok / Douyin / XHS)</option>
          </select>
        </span>
        <span>Công cụ:
          <select id="engineSelect" style="background:#0f172a;color:#38bdf8;border:1px solid #334155;padding:4px 8px;border-radius:4px;font-weight:600;">
            <option value="yt-dlp">yt-dlp (Đa nền tảng)</option>
            <option value="tikwm-tiktok">TikWM + DrissionPage (Chuyên TikTok)</option>
            <option value="xhs-downloader">XHS-Downloader V2.7 (Chuyên Xiaohongshu)</option>
            <option value="gallery-dl">gallery-dl (Ảnh / Album)</option>
            <option value="you-get">you-get (Bilibili / Youku)</option>
            <option value="streamlink">streamlink (Livestream)</option>
          </select>
        </span>
        <span>Luồng: <input id="workersInput" type="number" min="1" max="8" value="3" style="width:45px;background:#0f172a;color:#fff;border:1px solid #334155;padding:3px 6px;border-radius:4px;" /></span>
        <label><input type="checkbox" id="audioOnly" /> Chỉ tải âm thanh (MP3)</label>
      </div>
      <div class="row" style="color:#94a3b8;">
        <span>Lưu tại: <span class="path" id="savePath">H:\\SocialVideoDownloads</span></span>
        <span>| Cookies: <span class="path" id="cookiePath">Không dùng</span></span>
      </div>
    </div>

    <div class="feed-wrap" id="tiktokFeedWrap">
      <div class="feed-header">
        <div class="feed-subtabs">
          <button class="subtab-btn active" id="tt-sub-home" onclick="switchTtSub('home')">🏠 Trang chủ</button>
          <button class="subtab-btn" id="tt-sub-explore" onclick="switchTtSub('explore')">🧭 Khám phá</button>
          <button class="subtab-btn" id="tt-sub-user" onclick="switchTtSub('user')">👤 Tìm User</button>
          <button class="subtab-btn" style="background:#be123c;color:#fff;border-color:#be123c;" onclick="apiPost('/api/open-tiktok-web')">🌐 Mở TikTok Web</button>
          <input id="ttSearchInput" type="text" placeholder="Tìm video hoặc @username..." style="background:#0f172a;color:#fff;border:1px solid #334155;padding:4px 8px;border-radius:6px;font-size:11px;width:170px;" onkeydown="if(event.key==='Enter') searchTiktokFeed()" />
          <button class="btn-mini" style="width:auto;padding:4px 10px;" onclick="searchTiktokFeed()">🔍 Tìm</button>
        </div>
        <div style="display:flex;gap:6px;">
          <button class="btn-mini" style="width:auto;padding:4px 10px;background:#0f766e;" onclick="loadMoreTiktokFeed()">➕ Tải thêm</button>
          <button class="btn-mini" style="width:auto;padding:4px 10px;" onclick="loadTiktokFeed(true)">🔄 Làm mới</button>
        </div>
      </div>
      <div class="feed-grid" id="tiktokFeedGrid">Đang tải danh sách video đề xuất...</div>
    </div>

    <div class="card" id="logCard" style="flex:1;overflow:hidden;">
      <div id="progressText" style="font-size:12px;color:#94a3b8;">Sẵn sàng nhận lệnh...</div>
      <div class="progress-bg"><div class="progress-fill" id="progressFill"></div></div>
      <div class="log-box" id="logBox"></div>
    </div>
  </div>

<script>
  const TABS = {
    youtube: {
      title: '📺 Tải Video YouTube Hàng Loạt',
      badge: 'Hỗ trợ Video, Shorts, Playlist (Full HD / MP3)',
      placeholder: 'https://www.youtube.com/watch?v=...\\nhttps://www.youtube.com/shorts/...\\nhttps://www.youtube.com/playlist?list=...',
      engine: 'yt-dlp',
      urls: ''
    },
    tiktok: {
      title: '🎵 Tải Video TikTok Không Logo (TikWM + DrissionPage)',
      badge: 'Tải video lẻ hoặc toàn bộ kênh @username (không logo)',
      placeholder: 'https://www.tiktok.com/@user/video/...\\nhttps://www.tiktok.com/@user',
      engine: 'tikwm-tiktok',
      urls: ''
    },
    douyin: {
      title: '🎶 Tải Video Douyin Không Logo',
      badge: 'Khuyên dùng kèm cookies.txt nếu tải nhiều',
      placeholder: 'https://v.douyin.com/...\\nhttps://www.douyin.com/video/...',
      engine: 'yt-dlp',
      urls: ''
    },
    xiaohongshu: {
      title: '📕 Tải Video & Ảnh Xiaohongshu (XHS-Downloader V2.7)',
      badge: 'Tự động dùng XHS-Downloader V2.7 (không cần đăng nhập)',
      placeholder: 'https://www.xiaohongshu.com/explore/...\\nhttp://xhslink.com/...',
      engine: 'xhs-downloader',
      urls: ''
    },
    bilibili: {
      title: '📺 Tải Video Bilibili / Trung Quốc',
      badge: 'Hỗ trợ yt-dlp & you-get (Bilibili, Youku, iQIYI)',
      placeholder: 'https://www.bilibili.com/video/BV...\\nhttps://b23.tv/...',
      engine: 'you-get',
      urls: ''
    },
    gallery: {
      title: '🖼️ Tải Hàng Loạt Ảnh / Album (gallery-dl)',
      badge: 'Instagram, X (Twitter), Reddit, Pixiv...',
      placeholder: 'https://www.instagram.com/p/...\\nhttps://x.com/user/status/...',
      engine: 'gallery-dl',
      urls: ''
    },
    live: {
      title: '🔴 Ghi Hình Livestream (streamlink)',
      badge: 'YouTube Live, Twitch, Kick...',
      placeholder: 'https://www.youtube.com/watch?v=...\\nhttps://www.twitch.tv/...',
      engine: 'streamlink',
      urls: ''
    },
    all: {
      title: '🌐 Tải Tổng Hợp Đa Nền Tảng',
      badge: 'Facebook, Instagram, X (Twitter), Threads...',
      placeholder: 'Dán bất kỳ link video nào (mỗi link 1 dòng)...',
      engine: 'yt-dlp',
      urls: ''
    }
  };

  let currentTab = 'youtube';
  let selectedCookie = '';

  function switchTab(tabKey) {
    TABS[currentTab].urls = document.getElementById('urlsInput').value;
    document.getElementById('tab-' + currentTab).classList.remove('active');
    currentTab = tabKey;
    document.getElementById('tab-' + currentTab).classList.add('active');
    document.getElementById('tabTitle').textContent = TABS[currentTab].title;
    document.getElementById('tabBadge').textContent = TABS[currentTab].badge;
    document.getElementById('urlsInput').placeholder = TABS[currentTab].placeholder;
    document.getElementById('urlsInput').value = TABS[currentTab].urls;
    document.getElementById('engineSelect').value = TABS[currentTab].engine || 'yt-dlp';
    const feedWrap = document.getElementById('tiktokFeedWrap');
    const urlBox = document.getElementById('urlsInput');
    const logCard = document.getElementById('logCard');
    if (currentTab === 'tiktok') {
      feedWrap.style.display = 'flex';
      urlBox.style.height = '62px';
      logCard.style.flex = '0 0 135px';
      if (!window._ttFeedLoaded) loadTiktokFeed(true);
    } else {
      feedWrap.style.display = 'none';
      urlBox.style.height = '150px';
      logCard.style.flex = '1';
    }
  }

  let ttSubMode = 'home';
  let ttCursor = 0;

  function switchTtSub(mode) {
    ttSubMode = mode;
    document.getElementById('tt-sub-home').classList.toggle('active', mode === 'home');
    document.getElementById('tt-sub-explore').classList.toggle('active', mode === 'explore');
    document.getElementById('tt-sub-user').classList.toggle('active', mode === 'user');
    if (mode !== 'user') loadTiktokFeed(true);
    else {
      const kw = document.getElementById('ttSearchInput').value.trim();
      if (kw) searchTiktokFeed();
      else document.getElementById('tiktokFeedGrid').innerHTML = '<span style="color:#94a3b8;font-size:12px;">Nhập tên hoặc @username vào ô tìm kiếm rồi bấm 🔍 Tìm...</span>';
    }
  }

  async function searchTiktokFeed() {
    const kw = document.getElementById('ttSearchInput').value.trim();
    if (!kw) return;
    if (ttSubMode !== 'user') {
      ttSubMode = kw.startsWith('@') ? 'user' : 'search';
    }
    document.getElementById('tt-sub-home').classList.remove('active');
    document.getElementById('tt-sub-explore').classList.remove('active');
    document.getElementById('tt-sub-user').classList.toggle('active', ttSubMode === 'user');
    loadTiktokFeed(true, kw.replace(/^@/, ''));
  }

  async function openTiktokUserProfile(uniqueId) {
    ttSubMode = 'profile';
    document.getElementById('ttSearchInput').value = '@' + uniqueId;
    loadTiktokFeed(true, uniqueId);
  }

  function loadMoreTiktokFeed() {
    const kw = document.getElementById('ttSearchInput').value.trim();
    loadTiktokFeed(false, kw);
  }

  async function loadTiktokFeed(reset = true, keyword = '') {
    const grid = document.getElementById('tiktokFeedGrid');
    if (reset) {
      ttCursor = 0;
      grid.innerHTML = '<span style="color:#94a3b8;font-size:12px;">⏳ Đang tải video TikTok...</span>';
    }
    try {
      const q = new URLSearchParams({ mode: ttSubMode, cursor: ttCursor, kw: keyword });
      const res = await fetch('/api/tiktok-feed?' + q.toString());
      const data = await res.json();
      if (!data.items || data.items.length === 0) {
        if (reset) grid.innerHTML = '<span style="color:#f87171;font-size:12px;">Không tìm thấy video nào.</span>';
        return;
      }
      window._ttFeedLoaded = true;
      if (reset) grid.innerHTML = '';
      if (data.cursor) ttCursor = data.cursor;
      data.items.forEach(item => {
        const card = document.createElement('div');
        card.className = 'feed-card';
        if (item.is_user) {
          const chUrl = `https://www.tiktok.com/@${item.author}`;
          card.innerHTML = `
            <img src="${item.cover}" alt="avatar" onclick="openTiktokUserProfile('${item.author}')" title="Bấm để xem toàn bộ video của @${item.author}" />
            <div class="feed-info">
              <div>
                <div class="feed-title" style="font-weight:700;color:#38bdf8;">${item.title}</div>
                <div class="feed-author">@${item.author}</div>
              </div>
              <button class="btn-mini" onclick="openTiktokUserProfile('${item.author}')">📺 Xem kênh</button>
              <button class="btn-mini" style="background:#0f766e;" onclick="document.getElementById('urlsInput').value='${chUrl}'">📌 Chọn tải kênh</button>
            </div>
          `;
        } else {
          const safeUrl = `https://www.tiktok.com/@${item.author}/video/${item.id}`;
          card.innerHTML = `
            <img src="${item.cover}" alt="cover" onclick="quickDownloadTiktok('${safeUrl}')" title="Bấm để tải video này" />
            <div class="feed-info">
              <div>
                <div class="feed-title" title="${item.title}">${item.title || 'TikTok Video'}</div>
                <div class="feed-author" onclick="openTiktokUserProfile('${item.author}')" title="Bấm để xem kênh @${item.author}">@${item.author}</div>
              </div>
              <button class="btn-mini" onclick="quickDownloadTiktok('${safeUrl}')">⬇ Tải ngay</button>
            </div>
          `;
        }
        grid.appendChild(card);
      });
    } catch (e) {
      if (reset) grid.innerHTML = '<span style="color:#f87171;font-size:12px;">Lỗi kết nối API đề xuất.</span>';
    }
  }

  async function quickDownloadTiktok(url) {
    const saveDir = document.getElementById('savePath').textContent.trim();
    const targetDir = saveDir + '\\\\tiktok';
    await apiPost('/api/start', { urls: [url], save_dir: targetDir, engine: 'tikwm-tiktok', mode: 'single', workers: 1, cookies_file: selectedCookie, audio_only: false });
  }

  async function apiPost(endpoint, data = {}) {
    const res = await fetch(endpoint, {
      method: 'POST',
      headers: { 'Content-Type': 'application/json' },
      body: JSON.stringify(data)
    });
    return await res.json();
  }

  async function pickFolder() {
    const res = await apiPost('/api/pick-folder');
    if (res.path) document.getElementById('savePath').textContent = res.path;
  }

  async function openFolder() {
    const p = document.getElementById('savePath').textContent;
    await apiPost('/api/open-folder', { path: p });
  }

  async function pickCookies() {
    const res = await apiPost('/api/pick-file');
    if (res.path) {
      selectedCookie = res.path;
      document.getElementById('cookiePath').textContent = res.path;
    }
  }

  async function loadTxtFile() {
    const res = await apiPost('/api/load-txt');
    if (res.content !== null && res.content !== undefined) {
      document.getElementById('urlsInput').value = res.content;
    }
  }

  async function startBatch() {
    const raw = document.getElementById('urlsInput').value;
    const urls = raw.split(/\\r?\\n/).map(s => s.trim()).filter(Boolean);
    if (urls.length === 0) {
      alert('Vui lòng nhập ít nhất 1 link video!');
      return;
    }
    const saveDir = document.getElementById('savePath').textContent.trim();
    const targetDir = saveDir + '\\\\' + currentTab;
    const engine = document.getElementById('engineSelect').value;
    const mode = document.getElementById('modeSelect').value;
    const workers = parseInt(document.getElementById('workersInput').value) || 3;
    const audioOnly = document.getElementById('audioOnly').checked;

    await apiPost('/api/start', { urls, save_dir: targetDir, engine, mode, workers, cookies_file: selectedCookie, audio_only: audioOnly });
  }

  async function stopBatch() {
    await apiPost('/api/stop');
  }

  // Poll status smoothly every 500ms
  setInterval(async () => {
    try {
      const res = await fetch('/api/status');
      const st = await res.json();
      document.getElementById('btnStart').disabled = st.busy;
      document.getElementById('btnStop').disabled = !st.busy;
      const pct = st.total > 0 ? Math.round((st.done / st.total) * 100) : 0;
      document.getElementById('progressFill').style.width = pct + '%';
      const live = st.live_status ? ` | ${st.live_status}` : '';
      document.getElementById('progressText').textContent = st.total > 0 ? `Tiến độ: ${st.done}/${st.total} link (${pct}%)${live}` : 'Sẵn sàng nhận lệnh...';
      const box = document.getElementById('logBox');
      const text = st.logs.join('\\n');
      if (box.textContent !== text) {
        box.textContent = text;
        box.scrollTop = box.scrollHeight;
      }
    } catch (e) {}
  }, 500);
</script>
</body>
</html>
"""

ENGINE = SocialBatchDownloader()
STATE = {"busy": False, "done": 0, "total": 0, "stop": False, "live_status": "", "logs": ["✅ Hệ thống sẵn sàng (Edge App Mode - 0% Lag)!"]}
STATE_LOCK = threading.Lock()


def add_log(msg: str):
    with STATE_LOCK:
        STATE["logs"].append(msg)
        if len(STATE["logs"]) > 300:
            STATE["logs"] = STATE["logs"][-300:]


def ask_tk_folder():
    root = tk.Tk()
    root.withdraw()
    root.attributes("-topmost", True)
    path = filedialog.askdirectory()
    root.destroy()
    return path


def ask_tk_file():
    root = tk.Tk()
    root.withdraw()
    root.attributes("-topmost", True)
    path = filedialog.askopenfilename(filetypes=[("Text files", "*.txt"), ("All files", "*.*")])
    root.destroy()
    return path


class AppHandler(BaseHTTPRequestHandler):
    def log_message(self, format, *args):
        pass

    def _send_json(self, obj, code=200):
        data = json.dumps(obj, ensure_ascii=False).encode("utf-8")
        self.send_response(code)
        self.send_header("Content-Type", "application/json; charset=utf-8")
        self.send_header("Content-Length", str(len(data)))
        self.end_headers()
        self.wfile.write(data)

    def do_GET(self):
        path = urlparse(self.path).path
        if path == "/api/status":
            with STATE_LOCK:
                self._send_json(dict(STATE))
            return
        if path == "/api/tiktok-feed":
            try:
                import requests as _req
                from urllib.parse import parse_qs, quote
                qs = parse_qs(urlparse(self.path).query)
                mode = qs.get("mode", ["home"])[0]
                cursor = qs.get("cursor", ["0"])[0]
                kw = qs.get("kw", [""])[0]

                if mode == "user" and kw:
                    api_url = f"https://www.tikwm.com/api/user/search?keywords={quote(kw)}&count=12&cursor={cursor}"
                    r = _req.get(api_url, timeout=10).json()
                    users = r.get("data", {}).get("user_list", []) if r.get("code") == 0 else []
                    next_cursor = r.get("data", {}).get("cursor", 0)
                    items = []
                    for u in users:
                        items.append({
                            "is_user": True,
                            "id": u.get("id", ""),
                            "title": u.get("nickname", u.get("unique_id", "")),
                            "cover": u.get("avatar_thumb", "") or u.get("avatar", ""),
                            "author": u.get("unique_id", ""),
                        })
                    self._send_json({"items": items, "cursor": next_cursor})
                    return
                elif mode == "profile" and kw:
                    api_url = f"https://www.tikwm.com/api/user/posts?unique_id={quote(kw)}&count=24&cursor={cursor}"
                    r = _req.get(api_url, timeout=10).json()
                    raw_list = r.get("data", {}).get("videos", []) if r.get("code") == 0 else []
                    next_cursor = r.get("data", {}).get("cursor", 0)
                elif mode == "search" and kw:
                    api_url = f"https://www.tikwm.com/api/feed/search?keywords={quote(kw)}&count=20&cursor={cursor}"
                    r = _req.get(api_url, timeout=10).json()
                    raw_list = r.get("data", {}).get("videos", []) if r.get("code") == 0 else []
                    next_cursor = r.get("data", {}).get("cursor", 0)
                else:
                    region = "US" if mode == "explore" else "VN"
                    api_url = f"https://www.tikwm.com/api/feed/list?region={region}&count=24"
                    r = _req.get(api_url, timeout=10).json()
                    raw_list = r.get("data", []) if r.get("code") == 0 else []
                    next_cursor = int(cursor) + 24 if cursor.isdigit() else 24

                items = []
                for v in raw_list:
                    items.append({
                        "id": v.get("video_id", ""),
                        "title": v.get("title", ""),
                        "cover": v.get("cover", ""),
                        "author": v.get("author", {}).get("unique_id", "user"),
                    })
                self._send_json({"items": items, "cursor": next_cursor})
            except Exception:
                self._send_json({"items": [], "cursor": 0})
            return
        html = HTML_UI.encode("utf-8")
        self.send_response(200)
        self.send_header("Content-Type", "text/html; charset=utf-8")
        self.send_header("Content-Length", str(len(html)))
        self.end_headers()
        self.wfile.write(html)

    def do_POST(self):
        path = urlparse(self.path).path
        length = int(self.headers.get("Content-Length", 0))
        body = json.loads(self.rfile.read(length).decode("utf-8")) if length > 0 else {}

        if path == "/api/pick-folder":
            p = ask_tk_folder()
            if p:
                add_log(f"📁 Đã chọn thư mục: {p}")
            self._send_json({"path": p})
        elif path == "/api/pick-file":
            p = ask_tk_file()
            if p:
                add_log(f"🍪 Đã nạp cookies: {p}")
            self._send_json({"path": p})
        elif path == "/api/load-txt":
            p = ask_tk_file()
            content = None
            if p and os.path.exists(p):
                with open(p, "r", encoding="utf-8", errors="ignore") as f:
                    content = f.read()
                add_log(f"📄 Đã nạp danh sách từ: {p}")
            self._send_json({"content": content})
        elif path == "/api/open-tiktok-web":
            edge = next((p for p in EDGE_PATHS if os.path.exists(p)), None)
            if edge:
                profile_dir = os.path.join(os.path.dirname(os.path.abspath(__file__)), ".edge_profile_tiktok")
                os.makedirs(profile_dir, exist_ok=True)
                subprocess.Popen([
                    edge,
                    "--app=https://www.tiktok.com/",
                    f"--user-data-dir={profile_dir}",
                    "--no-first-run",
                    "--window-size=1100,760",
                ])
            else:
                webbrowser.open("https://www.tiktok.com/")
            self._send_json({"ok": True})
        elif path == "/api/open-folder":
            p = body.get("path", r"H:\SocialVideoDownloads")
            os.makedirs(p, exist_ok=True)
            os.startfile(p)
            self._send_json({"ok": True})
        elif path == "/api/stop":
            with STATE_LOCK:
                STATE["stop"] = True
            add_log("⏹ Đang yêu cầu dừng...")
            self._send_json({"ok": True})
        elif path == "/api/start":
            with STATE_LOCK:
                if STATE["busy"]:
                    self._send_json({"ok": False})
                    return
                STATE["busy"] = True
                STATE["stop"] = False
                STATE["done"] = 0
                STATE["total"] = len(body.get("urls", []))

            def _worker():
                try:
                    ok_cnt, total = ENGINE.download_batch(
                        urls=body.get("urls", []),
                        save_dir=body.get("save_dir", r"H:\SocialVideoDownloads"),
                        engine=body.get("engine", "yt-dlp"),
                        mode=body.get("mode", "single"),
                        max_workers=max(1, min(8, int(body.get("workers", 3)))),
                        cookies_file=body.get("cookies_file", ""),
                        audio_only=bool(body.get("audio_only", False)),
                        log_cb=add_log,
                        progress_cb=lambda d, t: STATE.update({"done": d, "total": t}),
                        status_cb=lambda s: STATE.update({"live_status": s}),
                        stop_flag=lambda: STATE["stop"],
                    )
                    add_log(f"🎉 Hoàn tất! Thành công {ok_cnt}/{total} link.")
                except Exception as ex:
                    add_log(f"❌ Lỗi: {ex}")
                finally:
                    with STATE_LOCK:
                        STATE["busy"] = False

            threading.Thread(target=_worker, daemon=True).start()
            self._send_json({"ok": True})
        else:
            self._send_json({"error": "Not found"}, 404)


def get_free_port():
    with socket.socket(socket.AF_INET, socket.SOCK_STREAM) as s:
        s.bind(("127.0.0.1", 0))
        return s.getsockname()[1]


if __name__ == "__main__":
    port = get_free_port()
    server = ThreadingHTTPServer(("127.0.0.1", port), AppHandler)
    url = f"http://127.0.0.1:{port}"

    threading.Thread(target=server.serve_forever, daemon=True).start()

    edge = next((p for p in EDGE_PATHS if os.path.exists(p)), None)
    if edge:
        profile_dir = os.path.join(os.path.dirname(os.path.abspath(__file__)), ".edge_profile")
        os.makedirs(profile_dir, exist_ok=True)
        proc = subprocess.Popen([
            edge,
            f"--app={url}",
            f"--user-data-dir={profile_dir}",
            "--no-first-run",
            "--no-default-browser-check",
            "--window-size=1060,720",
        ])
        proc.wait()
    else:
        webbrowser.open(url)
        try:
            while True:
                threading.Event().wait(1)
        except KeyboardInterrupt:
            pass
