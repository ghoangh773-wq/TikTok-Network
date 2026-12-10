# -*- coding: utf-8 -*-
"""
Social Video & Media Batch Downloader Engine (Multi-Engine)
Tích hợp 4 bộ công cụ mã nguồn mở hàng đầu:
1. yt-dlp     : Video đa nền tảng (YouTube, TikTok, Douyin, Xiaohongshu, Bilibili, FB, IG...)
2. gallery-dl : Tải hàng loạt ảnh / album (Xiaohongshu, Instagram, X/Twitter, Reddit, Pixiv...)
3. you-get    : Chuyên trang video Trung Quốc (Bilibili, Youku, iQIYI...)
4. streamlink : Ghi hình / tải Livestream (YouTube Live, Twitch...)
"""
import os
import sys
import re
import json
import subprocess
import requests
from concurrent.futures import ThreadPoolExecutor, as_completed
import yt_dlp

FFMPEG_CANDIDATES = [
    os.path.join(os.path.dirname(os.path.abspath(__file__)), "ffmpeg.exe"),
    r"C:\Program Files\DownloadHelper CoApp\ffmpeg.exe",
    r"H:\HongguoDownloader\HongguoDownloader_VIP\current\engine\ffmpeg\ffmpeg.exe",
    r"C:\Program Files\Animiz Animation Maker\ffmpeg\ffmpeg.exe",
    "ffmpeg",
]

XHS_DOWNLOADER_EXE = r"F:\live\XHS-Downloader_V2.7_Windows_X64\main.exe"


def find_ffmpeg():
    for path in FFMPEG_CANDIDATES:
        if path == "ffmpeg" or os.path.exists(path):
            try:
                flags = subprocess.CREATE_NO_WINDOW if os.name == "nt" else 0
                res = subprocess.run(
                    [path, "-version"],
                    stdout=subprocess.PIPE,
                    stderr=subprocess.PIPE,
                    creationflags=flags,
                )
                if res.returncode == 0:
                    return path
            except Exception:
                pass
    return None


def get_python_cli():
    """Trả về python.exe thay vì pythonw.exe để chạy module CLI ổn định."""
    exe = sys.executable
    if exe.lower().endswith("pythonw.exe"):
        candidate = exe[:-11] + "python.exe"
        if os.path.exists(candidate):
            return candidate
    return exe


class _YtdlpLogger:
    def __init__(self):
        self.last_error = ""

    def debug(self, msg):
        pass

    def warning(self, msg):
        pass

    def error(self, msg):
        self.last_error = str(msg).strip()


class SocialBatchDownloader:
    def __init__(self):
        self.ffmpeg_path = find_ffmpeg()
        self.python_cli = get_python_cli()

    def _run_module(self, module_name: str, args: list):
        cmd = [self.python_cli, "-m", module_name] + args
        flags = subprocess.CREATE_NO_WINDOW if os.name == "nt" else 0
        return subprocess.run(
            cmd,
            stdout=subprocess.PIPE,
            stderr=subprocess.PIPE,
            text=True,
            encoding="utf-8",
            errors="ignore",
            creationflags=flags,
        )

    def download_single_url(
        self,
        url: str,
        save_dir: str,
        engine: str = "yt-dlp",
        mode: str = "single",
        cookies_file: str = "",
        audio_only: bool = False,
        status_cb=None,
        log_cb=None,
        max_workers: int = 2,
    ):
        url = url.strip()
        if not url:
            return url, False, "URL trống"

        os.makedirs(save_dir, exist_ok=True)

        if engine == "gallery-dl":
            args = ["-d", save_dir]
            if cookies_file and os.path.exists(cookies_file):
                args.extend(["--cookies", cookies_file])
            args.append(url)
            res = self._run_module("gallery_dl", args)
            if res.returncode == 0:
                return url, True, "Tải thành công"
            err = (res.stderr or res.stdout).strip()[:220]
            return url, False, err or "Không tải được ảnh/album"

        if engine == "you-get":
            args = ["-o", save_dir]
            if cookies_file and os.path.exists(cookies_file):
                args.extend(["-c", cookies_file])
            args.append(url)
            res = self._run_module("you_get", args)
            if res.returncode == 0:
                return url, True, "Tải thành công"
            err = (res.stderr or res.stdout).strip()[:220]
            return url, False, err or "Không tải được video"

        if engine == "streamlink":
            out_file = os.path.join(save_dir, f"live_{abs(hash(url)) % 1000000}.mp4")
            args = [url, "best", "-o", out_file]
            res = self._run_module("streamlink", args)
            if res.returncode == 0:
                return url, True, f"Đã ghi: {out_file}"
            err = (res.stderr or res.stdout).strip()[:220]
            return url, False, err or "Lỗi streamlink"

        if engine == "douyin-nologin":
            try:
                from DrissionPage import ChromiumPage, ChromiumOptions
            except ImportError:
                return url, False, "Chưa cài DrissionPage (pip install DrissionPage)."
            import time as _time
            import re as _re

            co = ChromiumOptions()
            co.headless(True)
            co.set_argument("--mute-audio")

            # Nếu là link kênh (/user/) -> quét DOM lấy danh sách video ID rồi tải từng video qua douyinvod.com
            if "/user/" in url:
                m_ch = _re.search(r"/user/([^/?]+)", url)
                ch_name = m_ch.group(1)[:24] if m_ch else "douyin_channel"
                ch_dir = os.path.join(save_dir, ch_name)
                os.makedirs(ch_dir, exist_ok=True)
                clean_ch_url = url.split("?")[0]
                if log_cb:
                    log_cb(f"🌐 [Bước 1/3] Mở trình duyệt ẩn quét kênh Douyin (Không cần đăng nhập)...")
                page = ChromiumPage(co)
                page.get(clean_ch_url)
                _time.sleep(5)
                video_ids = set(_re.findall(r"/video/(\d{15,22})", page.html))
                # Cuộn thêm để lấy thêm video nếu có
                for _ in range(4):
                    page.scroll.down(1200)
                    _time.sleep(1.5)
                    video_ids.update(_re.findall(r"/video/(\d{15,22})", page.html))
                    if status_cb:
                        status_cb(f"🔍 Quét kênh Douyin: {len(video_ids)} video")

                if log_cb:
                    log_cb(f"✅ [Bước 2/3] Tìm thấy {len(video_ids)} video công khai. Bắt đầu tải qua douyinvod.com...")

                ok_cnt = 0
                vid_list = list(video_ids)
                for idx, vid in enumerate(vid_list, 1):
                    out_file = os.path.join(ch_dir, f"douyin_{vid}.mp4")
                    if os.path.exists(out_file) and os.path.getsize(out_file) > 10240:
                        ok_cnt += 1
                        continue
                    if status_cb:
                        status_cb(f"⬇ Đang tải {idx}/{len(vid_list)}: douyin_{vid}.mp4")
                    page.listen.start(["douyinvod.com", "tos-cn-v", "bytevcloud"])
                    page.get(f"https://www.douyin.com/video/{vid}")
                    pkt = page.listen.wait(timeout=16)
                    if pkt and pkt.url:
                        r = requests.get(pkt.url, headers={"Referer": "https://www.douyin.com/"}, stream=True, timeout=30)
                        with open(out_file, "wb") as vf:
                            for chunk in r.iter_content(1024 * 256):
                                if chunk:
                                    vf.write(chunk)
                        ok_cnt += 1
                        if log_cb:
                            log_cb(f"   ⬇ [Bước 3/3] ({ok_cnt}/{len(vid_list)}) Đã tải: douyin_{vid}.mp4")
                page.quit()
                return url, ok_cnt > 0, f"Đã tải {ok_cnt}/{len(vid_list)} video Douyin vào {ch_dir}"

            # Link video Douyin lẻ -> bắt luồng douyinvod.com trực tiếp không cần đăng nhập
            m_id = _re.search(r"(?:/video/|modal_id=)(\d{15,22})", url)
            vid = m_id.group(1) if m_id else str(abs(hash(url)) % 1000000)
            target_v_url = f"https://www.douyin.com/video/{vid}" if m_id else url
            out_file = os.path.join(save_dir, f"douyin_{vid}.mp4")

            if log_cb:
                log_cb(f"🔍 [Douyin No-Login] Đang bắt luồng douyinvod.com cho video {vid}...")
            page = ChromiumPage(co)
            page.listen.start(["douyinvod.com", "tos-cn-v", "bytevcloud"])
            page.get(target_v_url)
            pkt = page.listen.wait(timeout=16)
            mp4_url = pkt.url if pkt else ""
            page.quit()

            if not mp4_url:
                return url, False, "Không bắt được luồng douyinvod.com (video có thể bị ẩn hoặc cần đăng nhập)."

            r = requests.get(mp4_url, headers={"Referer": "https://www.douyin.com/"}, stream=True, timeout=30)
            r.raise_for_status()
            with open(out_file, "wb") as vf:
                for chunk in r.iter_content(1024 * 256):
                    if chunk:
                        vf.write(chunk)
            return url, True, f"Đã tải Douyin (No-Login): douyin_{vid}.mp4"

        if engine == "tikwm-tiktok":
            try:
                # Nếu ở chế độ channel mà link đang là video lẻ /@user/video/123 -> tự chuyển về link kênh /@user
                if mode == "channel" and "/video/" in url and "@" in url:
                    m_u = re.search(r"tiktok\.com/(@[^/?#]+)", url)
                    if m_u:
                        url = f"https://www.tiktok.com/{m_u.group(1)}"

                # Nếu là link kênh (@username) -> dùng yt-dlp extract_flat quét toàn bộ video cực nhanh (không cần mở Chrome)
                if "/video/" not in url and "vt.tiktok.com" not in url and "@" in url:
                    username = url.split("@")[-1].split("?")[0].strip("/")
                    ch_dir = os.path.join(save_dir, username)
                    os.makedirs(ch_dir, exist_ok=True)
                    if log_cb:
                        log_cb(f"🌐 [Bước 1/3] Đang kết nối quét toàn bộ kênh TikTok @{username}...")

                    with yt_dlp.YoutubeDL({"extract_flat": True, "quiet": True, "no_warnings": True}) as ydl:
                        info = ydl.extract_info(url, download=False)

                    entries = info.get("entries", []) if info else []
                    video_ids = []
                    for ent in entries:
                        vid = str(ent.get("id", "")).strip()
                        if vid and vid not in video_ids:
                            video_ids.append(vid)

                    if log_cb:
                        log_cb(f"✅ [Bước 2/3] Hoàn tất quét kênh @{username}: tổng cộng {len(video_ids)} video. Bắt đầu tải...")

                    ok_cnt = 0
                    for idx, vid in enumerate(video_ids, 1):
                        if status_cb:
                            status_cb(f"⬇ Đang tải {idx}/{len(video_ids)} (ID: {vid})")
                        try:
                            r = requests.post("https://www.tikwm.com/api/", data={"url": f"https://www.tiktok.com/@{username}/video/{vid}"}, timeout=15)
                            d = r.json()
                            if d.get("code") == 0:
                                v = d["data"]
                                title = re.sub(r'[\\/*?:"<>|]', "", v.get("title", "video"))[:50]
                                out_file = os.path.join(ch_dir, f"{title} [{vid}].mp4")
                                if not os.path.exists(out_file) or os.path.getsize(out_file) < 10240:
                                    vr = requests.get(v["play"], stream=True, timeout=30)
                                    with open(out_file, "wb") as vf:
                                        for chunk in vr.iter_content(1024 * 256):
                                            if chunk:
                                                vf.write(chunk)
                                ok_cnt += 1
                                if log_cb:
                                    log_cb(f"   ⬇ [Bước 3/3] ({ok_cnt}/{len(video_ids)}) Đã tải: {os.path.basename(out_file)}")
                                continue
                        except Exception:
                            pass
                    return url, ok_cnt > 0, f"Đã tải {ok_cnt}/{len(video_ids)} video từ @{username} vào {ch_dir}"

                # Link video TikTok lẻ -> tải thẳng qua tikwm.com (không logo)
                r = requests.post("https://www.tikwm.com/api/", data={"url": url}, timeout=15)
                d = r.json()
                if d.get("code") == 0:
                    v = d["data"]
                    vid = v.get("id", abs(hash(url)) % 1000000)
                    title = re.sub(r'[\\/*?:"<>|]', "", v.get("title", "tiktok_video"))[:50]
                    out_file = os.path.join(save_dir, f"{title} [{vid}].mp4")
                    vr = requests.get(v["play"], stream=True, timeout=30)
                    vr.raise_for_status()
                    with open(out_file, "wb") as vf:
                        for chunk in vr.iter_content(1024 * 256):
                            if chunk:
                                vf.write(chunk)
                    return url, True, f"Đã tải TikTok (No-Logo): {os.path.basename(out_file)}"
                return url, False, d.get("msg", "Lỗi tikwm API")
            except Exception as ex:
                return url, False, f"Lỗi TikTok: {str(ex)[:200]}"

        if engine == "xhs-downloader":
            settings_path = r"F:\live\XHS-Downloader_V2.7_Windows_X64\_internal\Volume\settings.json"
            cookie_str = ""
            ua = "Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/143.0.0.0 Safari/537.36 Edg/143.0.0.0"
            if cookies_file and os.path.exists(cookies_file):
                with open(cookies_file, "r", encoding="utf-8", errors="ignore") as cf:
                    cookie_str = cf.read().strip()
            elif os.path.exists(settings_path):
                try:
                    with open(settings_path, "r", encoding="utf-8-sig") as sf:
                        sdata = json.load(sf)
                        cookie_str = sdata.get("cookie", "")
                        ua = sdata.get("user_agent", ua)
                except Exception:
                    pass

            m_id = re.search(r"/(?:item|explore)/([a-zA-Z0-9]+)", url)
            note_id = m_id.group(1) if m_id else ""
            target_url = f"https://www.xiaohongshu.com/explore/{note_id}" if note_id else url.replace("rednote.com", "xiaohongshu.com")

            headers = {"User-Agent": ua, "Referer": "https://www.xiaohongshu.com/"}
            if cookie_str:
                headers["Cookie"] = cookie_str

            try:
                from curl_cffi import requests as cffi_requests
                resp = cffi_requests.get(target_url, headers=headers, impersonate="chrome", timeout=15)
                if "/login" in resp.url:
                    return url, False, "Link này bị Xiaohongshu khóa đăng nhập (/login). Hãy cập nhật cookie mới."

                # Tìm link video MP4 không logo trong __INITIAL_STATE__
                mp4_urls = re.findall(r'"originVideoKey"\s*:\s*"([^"]+)"', resp.text)
                if mp4_urls:
                    v_key = mp4_urls[0].replace("\\u002F", "/").lstrip("/")
                    video_url = f"https://sns-video-bd.xhscdn.com/{v_key}"
                    out_file = os.path.join(save_dir, f"xhs_{note_id or 'video'}.mp4")
                    vr = cffi_requests.get(video_url, headers=headers, impersonate="chrome", timeout=30)
                    vr.raise_for_status()
                    with open(out_file, "wb") as vf:
                        vf.write(vr.content)
                    return url, True, f"Đã tải video XHS (curl_cffi): {os.path.basename(out_file)}"

                # Fallback tìm link mp4 trực tiếp trong HTML
                direct_mp4 = re.findall(r'https?://sns-video[^\s"\'<>\\]+\.mp4[^\s"\'<>\\]*', resp.text)
                if direct_mp4:
                    video_url = direct_mp4[0].replace("\\u002F", "/")
                    out_file = os.path.join(save_dir, f"xhs_{note_id or 'video'}.mp4")
                    vr = cffi_requests.get(video_url, headers=headers, impersonate="chrome", timeout=30)
                    vr.raise_for_status()
                    with open(out_file, "wb") as vf:
                        vf.write(vr.content)
                    return url, True, f"Đã tải video XHS (curl_cffi): {os.path.basename(out_file)}"

                return url, False, "Không tìm thấy luồng video (có thể là bài đăng ảnh hoặc cookie hết hạn)."
            except Exception as ex:
                # Fallback sang yt-dlp (theo cơ chế smile7up/xiaohongshu-downloader)
                pass

            # Fallback yt-dlp với cookies_file nếu có
            try:
                ydl_opts = {
                    "outtmpl": os.path.join(save_dir, "%(title).80s [%(id)s].%(ext)s"),
                    "quiet": True,
                    "no_warnings": True,
                    "format": "bv*+ba/b",
                    "merge_output_format": "mp4",
                }
                if cookies_file and os.path.exists(cookies_file):
                    ydl_opts["cookiefile"] = cookies_file
                with yt_dlp.YoutubeDL(ydl_opts) as ydl:
                    ret = ydl.download([url])
                if ret == 0:
                    return url, True, "Thành công (yt-dlp XHS)"
            except Exception as ex2:
                return url, False, f"Lỗi tải XHS: {str(ex2)[:200]}"
            return url, False, "Không tải được video XHS."

        # Chuyên biệt cho YouTube Channel / Playlist: Quét toàn bộ danh sách + tải đa luồng 3 video cùng lúc
        if ("youtube.com" in url.lower() or "youtu.be" in url.lower()) and mode in ("channel", "playlist"):
            import threading as _threading
            try:
                target_yt_url = url.strip()
                # Nếu bấm Tải toàn bộ kênh khi đang mở 1 video lẻ (/watch, /shorts/, youtu.be/) -> tự tìm URL kênh gốc
                is_single_yt = (
                    ("/watch" in target_yt_url or "/shorts/" in target_yt_url or "youtu.be/" in target_yt_url)
                    and "/@" not in target_yt_url
                    and "/channel/" not in target_yt_url
                    and "/c/" not in target_yt_url
                    and "/user/" not in target_yt_url
                )
                if mode == "channel" and is_single_yt:
                    if status_cb:
                        status_cb("🔎 Đang xác định kênh YouTube từ video đang xem...")
                    if log_cb:
                        log_cb("🔎 [YouTube] Đang lấy đường dẫn kênh gốc từ video...")
                    probe_opts = {"quiet": True, "no_warnings": True, "noplaylist": True, "nocheckcertificate": True}
                    if cookies_file and os.path.exists(cookies_file):
                        probe_opts["cookiefile"] = cookies_file
                    with yt_dlp.YoutubeDL(probe_opts) as ydl:
                        vinfo = ydl.extract_info(target_yt_url, download=False)
                        ch_u = (vinfo or {}).get("channel_url") or (vinfo or {}).get("uploader_url")
                        if ch_u:
                            target_yt_url = ch_u
                            if log_cb:
                                log_cb(f"✅ [YouTube] Đã chuyển sang kênh: {(vinfo or {}).get('channel') or (vinfo or {}).get('uploader')} ({target_yt_url})")

                # Bỏ hậu tố /featured để quét đủ tab Videos + Shorts
                target_yt_url = re.sub(r"/featured/?$", "", target_yt_url, flags=re.IGNORECASE)

                if status_cb:
                    status_cb("🔍 Đang quét toàn bộ danh sách video của kênh/playlist YouTube...")
                if log_cb:
                    log_cb(f"🌐 [Bước 1/3] Đang quét toàn bộ video từ YouTube: {target_yt_url}")

                flat_opts = {
                    "extract_flat": True,
                    "quiet": True,
                    "no_warnings": True,
                    "ignoreerrors": True,
                    "nocheckcertificate": True,
                }
                if cookies_file and os.path.exists(cookies_file):
                    flat_opts["cookiefile"] = cookies_file

                with yt_dlp.YoutubeDL(flat_opts) as ydl:
                    info = ydl.extract_info(target_yt_url, download=False)

                if not info:
                    return url, False, "Không quét được thông tin kênh/playlist YouTube."

                raw_name = info.get("channel") or info.get("uploader") or info.get("playlist_title") or info.get("title") or "YouTube_Channel"
                ch_folder = re.sub(r'[\\/*?:"<>|]', "_", str(raw_name)).strip()[:70] or "YouTube_Channel"
                ch_dir = os.path.join(save_dir, ch_folder)
                os.makedirs(ch_dir, exist_ok=True)

                videos = []
                seen_ids = set()

                def _walk(node):
                    if not node or not isinstance(node, dict):
                        return
                    entries = node.get("entries")
                    if entries is not None:
                        for sub in entries:
                            _walk(sub)
                        return
                    if node.get("live_status") in ("is_upcoming", "is_live"):
                        return
                    vid = str(node.get("id") or "").strip()
                    vurl = str(node.get("url") or "").strip()
                    if not vid and vurl:
                        m_v = re.search(r"(?:v=|/shorts/|youtu\.be/)([A-Za-z0-9_-]{11})", vurl)
                        if m_v:
                            vid = m_v.group(1)
                    if len(vid) == 11 and vid not in seen_ids:
                        seen_ids.add(vid)
                        videos.append((vid, str(node.get("title") or vid)))

                _walk(info)
                total_v = len(videos)
                if total_v == 0:
                    return url, False, f"Không tìm thấy video nào trên kênh/playlist '{ch_folder}'."

                if log_cb:
                    log_cb(f"✅ [Bước 2/3] Quét xong '{ch_folder}': Tìm thấy {total_v} video. Bắt đầu tải hàng loạt (3 luồng song song)...")
                if status_cb:
                    status_cb(f"⬇ Kênh {ch_folder}: 0/{total_v} video (0%)")

                existing_files = os.listdir(ch_dir)
                lock = _threading.Lock()
                done_cnt = 0
                ok_cnt = 0

                def _dl_one_yt(idx_v, item):
                    nonlocal done_cnt, ok_cnt
                    vid, vtitle = item
                    try:
                        # Bỏ qua nếu đã tải sẵn
                        target_ext = ".mp3" if audio_only else ".mp4"
                        for fn in existing_files:
                            if f"[{vid}]" in fn and fn.lower().endswith(target_ext):
                                fp = os.path.join(ch_dir, fn)
                                if os.path.exists(fp) and os.path.getsize(fp) > 10240:
                                    with lock:
                                        done_cnt += 1
                                        ok_cnt += 1
                                        pct = int(done_cnt * 100 / total_v)
                                    if status_cb:
                                        status_cb(f"🎬 Kênh {ch_folder} (Đã quét {total_v} video) | Video {idx_v}/{total_v}: 100% (Đã có) | Tốc độ: — | Lưu: {ch_dir}")
                                    return True

                        import time as _t_hook
                        _last_hook_t = [0.0]

                        def _yt_hook(d):
                            if not status_cb:
                                return
                            now = _t_hook.monotonic()
                            st = d.get("status")
                            if st == "downloading":
                                if now - _last_hook_t[0] < 0.35:
                                    return
                                _last_hook_t[0] = now
                                p = re.sub(r"\x1b\[[0-9;]*m", "", str(d.get("_percent_str", "0%"))).strip()
                                spd = re.sub(r"\x1b\[[0-9;]*m", "", str(d.get("_speed_str", "—"))).strip()
                                status_cb(f"🎬 Kênh {ch_folder} (Đã quét {total_v} video) | Đang tải video thứ {idx_v}/{total_v}: {p} | Tốc độ: {spd} | Lưu: {ch_dir}")
                            elif st == "finished":
                                status_cb(f"🔧 Kênh {ch_folder} (Đã quét {total_v} video) | Đang ghép video thứ {idx_v}/{total_v}... | Lưu: {ch_dir}")

                        single_opts = {
                            "outtmpl": os.path.join(ch_dir, "%(title).80s [%(id)s].%(ext)s"),
                            "noplaylist": True,
                            "ignoreerrors": False,
                            "quiet": True,
                            "no_warnings": True,
                            "noprogress": True,
                            "progress_hooks": [_yt_hook],
                            "retries": 3,
                            "fragment_retries": 3,
                            "nocheckcertificate": True,
                        }
                        if self.ffmpeg_path and os.path.isabs(self.ffmpeg_path):
                            single_opts["ffmpeg_location"] = os.path.dirname(self.ffmpeg_path)
                        if audio_only:
                            single_opts["format"] = "bestaudio/best"
                            single_opts["postprocessors"] = [{
                                "key": "FFmpegExtractAudio",
                                "preferredcodec": "mp3",
                                "preferredquality": "192",
                            }]
                        else:
                            single_opts["format"] = "bv*+ba/b"
                            single_opts["merge_output_format"] = "mp4"
                        if cookies_file and os.path.exists(cookies_file):
                            single_opts["cookiefile"] = cookies_file

                        with yt_dlp.YoutubeDL(single_opts) as ydl_one:
                            ret_one = ydl_one.download([f"https://www.youtube.com/watch?v={vid}"])

                        with lock:
                            done_cnt += 1
                            if ret_one == 0:
                                ok_cnt += 1
                            pct = int(done_cnt * 100 / total_v)
                        if status_cb:
                            status_cb(f"🎬 Kênh {ch_folder} (Đã quét {total_v} video) | Xong video {idx_v}/{total_v} ({pct}%) | Lưu: {ch_dir}")
                        return ret_one == 0
                    except Exception:
                        with lock:
                            done_cnt += 1
                        return False

                if max_workers <= 1:
                    for idx_v, item in enumerate(videos, 1):
                        _dl_one_yt(idx_v, item)
                else:
                    with ThreadPoolExecutor(max_workers=min(max_workers, 10)) as pool:
                        list(pool.map(lambda p: _dl_one_yt(p[0], p[1]), enumerate(videos, 1)))

                return url, ok_cnt > 0, f"Hoàn tất {ok_cnt}/{total_v} video kênh '{ch_folder}' tại {ch_dir}"
            except Exception as yt_ex:
                return url, False, f"Lỗi quét/tải kênh YouTube: {str(yt_ex)[:200]}"

        # === WEIBO NO-LOGIN: Tự động lấy cookie khách (genvisitor/incarnate) + tv/api/component & ajax/statuses/show ===
        _wb_low = url.lower()
        if "weibo.com" in _wb_low or "m.weibo.cn" in _wb_low or "video.weibo.com" in _wb_low:
            import re as _re
            import json as _json
            import time as _time
            import urllib.parse as _uparse
            import requests as _req

            # Chuẩn hóa link video.weibo.com/show?fid=1034:... sang weibo.com/tv/show/1034:...
            m_fid = _re.search(r"[?&]fid=(1034:[0-9a-zA-Z]+)", url)
            if m_fid:
                url = f"https://weibo.com/tv/show/{m_fid.group(1)}"
                _wb_low = url.lower()

            # Nếu là trang cá nhân weibo.com/u/... (Weibo khóa danh sách bài đăng khi chưa đăng nhập)
            if ("weibo.com/u/" in _wb_low or "m.weibo.cn/u/" in _wb_low) and "/tv/" not in _wb_low:
                return url, False, "Trang cá nhân Weibo yêu cầu đăng nhập để xem danh sách video. Hãy dán trực tiếp link video để tải không cần đăng nhập."

            if status_cb:
                status_cb(f"⏳ Đang lấy thông tin video Weibo (không cần đăng nhập)... | Lưu: {save_dir}")

            # 1) Thử tải nhanh qua trình trích xuất chuẩn (tự động lấy cookie khách)
            wb_opts = {
                "outtmpl": os.path.join(save_dir, "%(title).80s [%(id)s].%(ext)s"),
                "noplaylist": True,
                "ignoreerrors": False,
                "quiet": True,
                "no_warnings": True,
                "noprogress": True,
                "retries": 3,
                "fragment_retries": 3,
                "nocheckcertificate": True,
                "format": "bestaudio/best" if audio_only else "bv*+ba/b",
                "merge_output_format": "mp4",
                "http_headers": {"Referer": "https://weibo.com/"},
            }
            if self.ffmpeg_path and os.path.isabs(self.ffmpeg_path):
                wb_opts["ffmpeg_location"] = os.path.dirname(self.ffmpeg_path)
            if cookies_file and os.path.exists(cookies_file):
                wb_opts["cookiefile"] = cookies_file

            try:
                with yt_dlp.YoutubeDL(wb_opts) as ydl:
                    ret = ydl.download([url])
                if ret == 0:
                    return url, True, "Tải thành công video Weibo (không cần đăng nhập)"
            except Exception:
                pass

            # 2) Dự phòng trực tiếp bằng thuật toán Visitor Cookie (genvisitor -> incarnate -> SUB/SUBP)
            try:
                ua = "Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/124.0.0.0 Safari/537.36"
                sess = _req.Session()
                sess.headers.update({"User-Agent": ua, "Referer": "https://weibo.com/"})

                r1 = sess.post(
                    "https://passport.weibo.com/visitor/genvisitor",
                    data={
                        "cb": "gen_callback",
                        "fp": _json.dumps({"os": "1", "browser": "Chrome124,0,0,0", "fonts": "undefined", "screenInfo": "1920*1080*24", "plugins": ""}),
                    },
                    timeout=15,
                )
                m_tid = _re.search(r'"tid"\s*:\s*"([^"]+)"', r1.text)
                if not m_tid:
                    return url, False, "Không thể khởi tạo phiên khách Weibo."

                r2 = sess.get(
                    "https://passport.weibo.com/visitor/visitor",
                    params={"a": "incarnate", "t": m_tid.group(1), "w": "2", "c": "095", "gc": "", "cb": "cross_domain", "from": "weibo", "_rand": str(_time.time())},
                    timeout=15,
                )
                m_sub = _re.search(r'"sub"\s*:\s*"([^"]+)"', r2.text)
                m_subp = _re.search(r'"subp"\s*:\s*"([^"]+)"', r2.text)
                if m_sub:
                    sess.cookies.set("SUB", m_sub.group(1), domain=".weibo.com")
                    sess.cookies.set("SUB", m_sub.group(1), domain=".weibo.cn")
                if m_subp:
                    sess.cookies.set("SUBP", m_subp.group(1), domain=".weibo.com")
                    sess.cookies.set("SUBP", m_subp.group(1), domain=".weibo.cn")

                stream_url = ""
                vid_id = str(abs(hash(url)) % 10000000)

                m_oid = _re.search(r"(1034:[0-9a-zA-Z]+)", url)
                if m_oid:
                    oid = m_oid.group(1)
                    vid_id = oid.replace(":", "_")
                    r_tv = sess.post(
                        f"https://weibo.com/tv/api/component?page=/tv/show/{oid}",
                        data={"data": _json.dumps({"Component_Play_Playinfo": {"oid": oid}})},
                        headers={"Referer": f"https://weibo.com/tv/show/{oid}"},
                        timeout=15,
                    )
                    j_tv = r_tv.json()
                    urls_map = ((j_tv.get("data") or {}).get("Component_Play_Playinfo") or {}).get("urls") or {}
                    for q_key in ["超清 4K", "超清 2K60", "超清 2K", "高清 1080P", "高清 720P", "标清 480P", "流畅 360P"]:
                        if q_key in urls_map and urls_map[q_key]:
                            u_cand = urls_map[q_key]
                            stream_url = ("https:" + u_cand) if u_cand.startswith("//") else u_cand
                            break
                    if not stream_url and urls_map:
                        first_u = next(iter(urls_map.values()))
                        stream_url = ("https:" + first_u) if first_u.startswith("//") else first_u
                else:
                    m_mid = _re.search(r"/(?:detail|status)/([0-9a-zA-Z]+)", url) or _re.search(r"weibo\.com/\d+/([0-9a-zA-Z]+)", url)
                    if m_mid:
                        vid_id = m_mid.group(1)
                        r_st = sess.get(f"https://weibo.com/ajax/statuses/show?id={vid_id}", headers={"X-Requested-With": "XMLHttpRequest"}, timeout=15)
                        j_st = r_st.json()
                        mi = (j_st.get("page_info") or {}).get("media_info") or {}
                        stream_url = (
                            mi.get("mp4_1080p_mp4")
                            or mi.get("mp4_720p_mp4")
                            or mi.get("mp4_hd_url")
                            or mi.get("mp4_sd_url")
                            or mi.get("stream_url_hd")
                            or mi.get("stream_url")
                            or ""
                        )
                        if not stream_url and mi.get("playback_list"):
                            for pb in mi["playback_list"]:
                                u_pb = (pb.get("play_info") or {}).get("url")
                                if u_pb:
                                    stream_url = u_pb
                                    break

                if not stream_url:
                    return url, False, "Không tìm thấy luồng video công khai trên Weibo."

                out_file = os.path.join(save_dir, f"weibo_{vid_id}.mp4")
                if status_cb:
                    status_cb(f"⏳ Đang tải video Weibo 1/1... | Lưu: {save_dir}")
                with sess.get(stream_url, headers={"Referer": "https://weibo.com/"}, stream=True, timeout=45) as r_dl:
                    r_dl.raise_for_status()
                    with open(out_file, "wb") as vf:
                        for chunk in r_dl.iter_content(1024 * 256):
                            if chunk:
                                vf.write(chunk)
                return url, True, f"Tải thành công video Weibo: weibo_{vid_id}.mp4"
            except Exception as wb_ex:
                return url, False, f"Lỗi tải video Weibo: {str(wb_ex)[:180]}"

        # === XIGUA / TOUTIAO VIDEO (ixigua.com & toutiao.com): _ROUTER_DATA (videodl) + Desktop Toutiao/Xigua stream ===
        if "ixigua.com" in _wb_low or "toutiao.com" in _wb_low:
            import re as _re
            import json as _json
            import requests as _req
            from urllib.parse import urlparse as _urlparse

            if status_cb:
                status_cb(f"⏳ Đang lấy thông tin video Xigua... | Lưu: {save_dir}")

            try:
                m_vid = _re.search(r"/(?:dx|video|share/video)/(\d{15,22})", url) or _re.search(r"ixigua\.com/(\d{15,22})", url)
                vid = m_vid.group(1) if m_vid else _urlparse(url).path.strip("/").split("/")[-1]
                if not vid or not vid.isdigit():
                    return url, False, "Link video Xigua không hợp lệ."

                parse_headers = {
                    "User-Agent": "Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/142.0.0.0 Safari/537.36",
                }
                dl_headers = {
                    "User-Agent": "Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/134.0.0.0 Safari/537.36",
                    "Referer": "https://www.toutiao.com/",
                }

                download_url = ""
                safe_title = f"xigua_{vid}"

                # 1) Thử nhanh qua _ROUTER_DATA (CharlesPikachu/videodl)
                try:
                    share_u = f"https://m.ixigua.com/douyin/share/video/{vid}?aweme_type=107&schema_type=1&utm_source=copy&utm_campaign=client_share&utm_medium=android&app=aweme"
                    resp = _req.get(share_u, headers=parse_headers, timeout=15)
                    matches = _re.findall(r"window\._ROUTER_DATA\s*=\s*(.*?)</script>", resp.text)
                    if matches:
                        raw_str = matches[0].strip().rstrip(";")
                        try:
                            import json_repair as _jr
                            raw_data = _jr.loads(raw_str)
                        except Exception:
                            raw_data = _json.loads(raw_str)
                        item_list = (((raw_data.get("loaderData") or {}).get("video_(id)/page") or {}).get("videoInfoRes") or {}).get("item_list") or []
                        if item_list:
                            item0 = item_list[0]
                            download_url = (((item0.get("video") or {}).get("play_addr") or {}).get("url_list") or [""])[0]
                            desc = (item0.get("desc") or "").strip()
                            if desc:
                                safe_title = _re.sub(r'[\\/:*?"<>|\r\n]+', "_", desc)[:80].strip(" .") or safe_title
                except Exception:
                    pass

                # 2) Nếu item_list rỗng -> lấy trực tiếp từ cổng PC toutiao.com/video/<vid>/ (hoặc m.ixigua.com/dx/<vid>)
                if not download_url:
                    from playwright.sync_api import sync_playwright as _sync_pw
                    with _sync_pw() as _p:
                        _browser = _p.chromium.launch(channel="msedge", headless=True)
                        _ctx = _browser.new_context(user_agent=dl_headers["User-Agent"], viewport={"width": 1280, "height": 800})
                        _page = _ctx.new_page()
                        _caps = []
                        def _on_resp(r):
                            ru = r.url
                            if "bytednsdoc" in ru or "earth_v" in ru or "audio" in ru.lower():
                                return
                            if "video/" in (r.headers or {}).get("content-type", "") or "/video/tos/" in ru or "toutiaovod" in ru or "zjcdn" in ru:
                                _caps.append(ru)
                        _page.on("response", _on_resp)
                        target_u = f"https://www.toutiao.com/video/{vid}/" if "toutiao.com" in _wb_low else url
                        _page.goto(target_u, wait_until="domcontentloaded", timeout=25000)
                        for _ in range(12):
                            _page.wait_for_timeout(500)
                            if _caps:
                                download_url = _caps[-1]
                                break
                            dom_s = _page.evaluate("(() => { for (const v of document.querySelectorAll('video')) { const s = v.currentSrc || v.src || ''; if (s.startsWith('http') && !s.startsWith('blob:') && !s.includes('bytednsdoc') && !s.includes('earth_v')) return s; } return ''; })()")
                            if dom_s:
                                download_url = dom_s
                                break
                        _browser.close()

                if not download_url:
                    return url, False, "Không tìm thấy luồng phát video Xigua."

                out_file = os.path.join(save_dir, f"{safe_title}.mp4")
                if os.path.exists(out_file) and os.path.getsize(out_file) > 10240:
                    return url, True, f"Đã có sẵn: {os.path.basename(out_file)}"

                if status_cb:
                    status_cb(f"⏳ Đang tải video Xigua 1/1... | Lưu: {save_dir}")

                with _req.get(download_url, headers=dl_headers, stream=True, timeout=45) as r_dl:
                    r_dl.raise_for_status()
                    with open(out_file, "wb") as vf:
                        for chunk in r_dl.iter_content(1024 * 256):
                            if chunk:
                                vf.write(chunk)

                return url, True, f"Tải thành công video Xigua: {os.path.basename(out_file)}"
            except Exception as xg_ex:
                return url, False, f"Lỗi tải video Xigua: {str(xg_ex)[:180]}"

        # Default: yt-dlp
        logger = _YtdlpLogger()
        if mode == "channel":
            outtmpl = os.path.join(save_dir, "%(uploader,channel,creator|Channel)s", "%(title).80s [%(id)s].%(ext)s")
        elif mode == "playlist":
            outtmpl = os.path.join(save_dir, "%(playlist_title|Playlist)s", "%(playlist_index|)s - %(title).80s [%(id)s].%(ext)s")
        else:
            outtmpl = os.path.join(save_dir, "%(title).80s [%(id)s].%(ext)s")

        def _progress_hook(d):
            if not status_cb:
                return
            if d.get("status") == "downloading":
                pct = d.get("_percent_str", "0%").strip()
                spd = d.get("_speed_str", "—").strip()
                status_cb(f"⏳ Đang tải video 1/1: {pct} | Tốc độ: {spd} | Lưu: {save_dir}")
            elif d.get("status") == "finished":
                status_cb(f"🔧 Đang ghép hoàn tất video 1/1... | Lưu: {save_dir}")

        ydl_opts = {
            "outtmpl": outtmpl,
            "noplaylist": (mode == "single"),
            "ignoreerrors": (mode != "single"),
            "quiet": True,
            "no_warnings": True,
            "noprogress": True,
            "logger": logger,
            "progress_hooks": [_progress_hook],
            "retries": 3,
            "fragment_retries": 3,
            "nocheckcertificate": True,
        }

        if self.ffmpeg_path and os.path.isabs(self.ffmpeg_path):
            ydl_opts["ffmpeg_location"] = os.path.dirname(self.ffmpeg_path)

        if audio_only:
            ydl_opts["format"] = "bestaudio/best"
            ydl_opts["postprocessors"] = [{
                "key": "FFmpegExtractAudio",
                "preferredcodec": "mp3",
                "preferredquality": "192",
            }]
        else:
            ydl_opts["format"] = "bv*+ba/b"
            ydl_opts["merge_output_format"] = "mp4"

        if cookies_file and os.path.exists(cookies_file):
            ydl_opts["cookiefile"] = cookies_file

        try:
            with yt_dlp.YoutubeDL(ydl_opts) as ydl:
                ret = ydl.download([url])
            if ret == 0:
                return url, True, "Tải thành công"
            return url, False, logger.last_error or f"Không tải được video (mã {ret})"
        except Exception as e:
            return url, False, logger.last_error or str(e)[:220]

    def download_batch(
        self,
        urls: list,
        save_dir: str,
        engine: str = "yt-dlp",
        mode: str = "single",
        max_workers: int = 3,
        cookies_file: str = "",
        audio_only: bool = False,
        log_cb=None,
        progress_cb=None,
        status_cb=None,
        stop_flag=None,
    ):
        clean_urls = [u.strip() for u in urls if u.strip() and not u.strip().startswith("#")]
        total = len(clean_urls)
        if total == 0:
            return 0, 0

        if log_cb:
            log_cb(f"🚀 [{engine} | Chế độ: {mode}] Bắt đầu tải {total} link | Lưu tại: {save_dir}")

        done = 0
        success_cnt = 0

        with ThreadPoolExecutor(max_workers=max_workers) as executor:
            futures = {}
            for u in clean_urls:
                if stop_flag and stop_flag():
                    break
                fut = executor.submit(
                    self.download_single_url, u, save_dir, engine, mode, cookies_file, audio_only, status_cb, log_cb
                )
                futures[fut] = u

            for fut in as_completed(futures):
                if stop_flag and stop_flag():
                    break
                u = futures[fut]
                done += 1
                try:
                    _, ok, msg = fut.result()
                    if ok:
                        success_cnt += 1
                        if log_cb:
                            log_cb(f"  ✅ [{done}/{total}] {msg}: {u}")
                    else:
                        if log_cb:
                            log_cb(f"  ❌ [{done}/{total}] Lỗi ({u}): {msg}")
                except Exception as e:
                    if log_cb:
                        log_cb(f"  ❌ [{done}/{total}] Lỗi ({u}): {e}")

                if progress_cb:
                    progress_cb(done, total)

        return success_cnt, total
