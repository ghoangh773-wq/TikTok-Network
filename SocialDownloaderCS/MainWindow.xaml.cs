using System;
using System.Diagnostics;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using Microsoft.Win32;

namespace SocialDownloaderCS
{
    public partial class MainWindow : Window
    {
        private const string LicenseHmacSecret = "SocialDownloaderPro_LifetimeVIP_Secret_2026!@#";
        private const string AppVersion = "1.0.0";
        private string _saveRoot = "";
        private string _currentTab = "tiktok";
        private string _cookiesFile = "";
        private record DownloadJob(Guid Id, string Url, string Tab, bool IsBatch, bool IsMultiBox, string SelectedMode, string SelectedEngine);

        public class QueueDisplayItem : System.ComponentModel.INotifyPropertyChanged
        {
            private double _progressPercent;
            private string _progressText = "0%";
            private Visibility _progressVisibility = Visibility.Collapsed;

            public Guid Id { get; set; }
            public string Url { get; set; } = "";
            public string PlatformBadge { get; set; } = "";
            public string StatusText { get; set; } = "";
            public Brush StatusColor { get; set; } = Brushes.Gold;
            public Visibility CanRemove { get; set; } = Visibility.Visible;
            public Visibility CanRetry { get; set; } = Visibility.Collapsed;

            public double ProgressPercent
            {
                get => _progressPercent;
                set { _progressPercent = value; OnPropertyChanged(nameof(ProgressPercent)); }
            }
            public string ProgressText
            {
                get => _progressText;
                set { _progressText = value; OnPropertyChanged(nameof(ProgressText)); }
            }
            public Visibility ProgressVisibility
            {
                get => _progressVisibility;
                set { _progressVisibility = value; OnPropertyChanged(nameof(ProgressVisibility)); }
            }

            public event System.ComponentModel.PropertyChangedEventHandler? PropertyChanged;
            private void OnPropertyChanged(string name) => PropertyChanged?.Invoke(this, new System.ComponentModel.PropertyChangedEventArgs(name));
        }

        private bool _isLicensed = false;
        private TaskCompletionSource<bool>? _channelBatchTcs;
        private readonly System.Collections.Concurrent.ConcurrentQueue<DownloadJob> _jobQueue = new();
        private readonly System.Collections.Concurrent.ConcurrentDictionary<Guid, DownloadJob> _queueJobsById = new();
        private readonly System.Collections.ObjectModel.ObservableCollection<QueueDisplayItem> _queueDisplay = new();
        private Guid? _activeJobId = null;
        private bool _isQueueRunning = false;
        private readonly object _queueLock = new();
        private readonly string _pythonExe = ResolvePythonExe();
        private readonly string _engineDir = ResolveEngineDir();

        private static string ResolveEngineDir()
        {
            string baseDir = AppContext.BaseDirectory;
            if (File.Exists(Path.Combine(baseDir, "social_engine.py")))
                return baseDir.TrimEnd('\\');
            string parent = Path.GetFullPath(Path.Combine(baseDir, "..", "..", "..", ".."));
            if (File.Exists(Path.Combine(parent, "social_engine.py")))
                return parent;
            return @"h:\wweb phim ai test xem sao\tai_video_mang_xa_hoi";
        }

        private static string ResolvePythonExe()
        {
            string baseDir = AppContext.BaseDirectory;
            string localPy = Path.Combine(baseDir, "python_runtime", "python.exe");
            if (File.Exists(localPy)) return localPy;

            string localApp = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
            foreach (var ver in new[] { "Python314", "Python313", "Python312", "Python311", "Python310" })
            {
                string cand1 = Path.Combine(localApp, "Programs", "Python", ver, "python.exe");
                if (File.Exists(cand1)) return cand1;
                string cand2 = $@"C:\{ver}\python.exe";
                if (File.Exists(cand2)) return cand2;
            }
            string pathEnv = Environment.GetEnvironmentVariable("PATH") ?? "";
            foreach (var dir in pathEnv.Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries))
            {
                try
                {
                    string p = Path.Combine(dir.Trim(), "python.exe");
                    if (File.Exists(p) && !p.Contains("WindowsApps", StringComparison.OrdinalIgnoreCase))
                        return p;
                }
                catch { }
            }
            return "python";
        }
        private readonly System.Collections.Concurrent.ConcurrentDictionary<string, string> _capturedDouyinVideos = new();
        private readonly System.Collections.Concurrent.ConcurrentDictionary<string, string> _lastCapturedMediaByTab = new();
        private volatile string _bgCapturedMedia = "";
        private readonly System.Collections.Concurrent.ConcurrentDictionary<string, System.Collections.Generic.List<Process>> _activeProcsByTab = new();
        private readonly System.Collections.Concurrent.ConcurrentDictionary<string, bool> _stopByTab = new();
        private readonly System.Collections.Concurrent.ConcurrentDictionary<string, DownloadJob> _lastJobByTab = new();
        private readonly System.Collections.Concurrent.ConcurrentDictionary<string, bool> _hasFailedByTab = new();

        public MainWindow()
        {
            InitializeComponent();
            LstQueue.ItemsSource = _queueDisplay;
            PbDownload.ValueChanged += (_, _) =>
            {
                double val = PbDownload.Value;
                string txt = $"{val:F0}%";
                TxtProgressPercent.Text = txt;
                if (_activeJobId is Guid aid)
                {
                    var activeItem = System.Linq.Enumerable.FirstOrDefault(_queueDisplay, x => x.Id == aid);
                    if (activeItem != null)
                    {
                        activeItem.ProgressVisibility = Visibility.Visible;
                        activeItem.ProgressPercent = val;
                        activeItem.ProgressText = txt;
                    }
                }
            };
            LoadSavedFolder();
            CheckSavedLicense();
            InitializeWebView();
            _ = EnsurePythonReadyAsync();
        }

        private async Task EnsurePythonReadyAsync()
        {
            await Task.Run(() =>
            {
                try
                {
                    var chk = new ProcessStartInfo
                    {
                        FileName = _pythonExe,
                        Arguments = "-c \"import yt_dlp, requests, curl_cffi, json_repair\"",
                        UseShellExecute = false,
                        CreateNoWindow = true,
                        RedirectStandardError = true,
                        RedirectStandardOutput = true,
                    };
                    using var p = Process.Start(chk);
                    p?.WaitForExit(8000);
                    if (p != null && p.ExitCode == 0) return;

                    AppendLog("⏳ Đang tự động chuẩn bị thư viện tải video cho lần đầu sử dụng...");
                    var inst = new ProcessStartInfo
                    {
                        FileName = _pythonExe,
                        Arguments = "-m pip install --quiet yt-dlp requests curl_cffi json_repair gallery-dl streamlink you-get",
                        UseShellExecute = false,
                        CreateNoWindow = true,
                    };
                    using var pi = Process.Start(inst);
                    pi?.WaitForExit(180000);
                    if (pi != null && pi.ExitCode == 0)
                        AppendLog("✅ Đã chuẩn bị xong toàn bộ thư viện tải video!");
                }
                catch { }
            });
        }

        private async void InitializeWebView()
        {
            try
            {
                await TikTokWebView.EnsureCoreWebView2Async();
                TikTokWebView.CoreWebView2.IsMuted = true;
                TikTokWebView.CoreWebView2.Settings.UserAgent = "Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/124.0.0.0 Safari/537.36";
                TikTokWebView.CoreWebView2.NewWindowRequested += (s, e) =>
                {
                    e.Handled = true;
                    if (!string.IsNullOrEmpty(e.Uri))
                        TikTokWebView.CoreWebView2.Navigate(e.Uri);
                };
                TikTokWebView.CoreWebView2.DownloadStarting += (s, e) =>
                {
                    string dlUri = e.DownloadOperation?.Uri ?? "";
                    string dlPath = e.ResultFilePath ?? "";
                    if (dlUri.Contains(".apk", StringComparison.OrdinalIgnoreCase) ||
                        dlPath.EndsWith(".apk", StringComparison.OrdinalIgnoreCase))
                    {
                        e.Cancel = true;
                        e.Handled = true;
                    }
                };
                TikTokWebView.CoreWebView2.NavigationStarting += (s, e) =>
                {
                    string uri = e.Uri ?? "";
                    if (!uri.StartsWith("http", StringComparison.OrdinalIgnoreCase))
                    {
                        e.Cancel = true;
                        return;
                    }
                    if (_currentTab == "xigua" && (uri.Contains("ixigua.com/app", StringComparison.OrdinalIgnoreCase) || uri.Contains("apps.apple.com", StringComparison.OrdinalIgnoreCase) || uri.Contains(".apk", StringComparison.OrdinalIgnoreCase)))
                    {
                        e.Cancel = true;
                        if (uri.Contains("ixigua.com/app", StringComparison.OrdinalIgnoreCase))
                            Dispatcher.InvokeAsync(() => TikTokWebView.CoreWebView2?.Navigate("https://www.toutiao.com/?channel=video"));
                    }
                };
                TikTokWebView.CoreWebView2.SourceChanged += (s, e) =>
                {
                    Dispatcher.Invoke(() =>
                    {
                        TxtUrl.Text = TikTokWebView.CoreWebView2.Source;
                    });
                };
                TikTokWebView.CoreWebView2.WebResourceResponseReceived += (s, e) =>
                {
                    try
                    {
                        string uri = e.Request?.Uri ?? "";
                        if (!uri.StartsWith("http", StringComparison.OrdinalIgnoreCase)) return;
                        if (uri.Contains("fe-static") || uri.Contains("bytednsdoc.com") || uri.Contains("earth_v") || uri.Contains(".js") || uri.Contains(".css") || uri.Contains(".png") || uri.Contains(".jpg") || uri.Contains(".webp") || uri.Contains("audio", StringComparison.OrdinalIgnoreCase)) return;
                        bool isVideoHost = uri.Contains("kwaicdn.com") || uri.Contains("zjcdn.com") || uri.Contains("ixigua.com") || uri.Contains("bytevcloud") || uri.Contains("toutiaovod.com") || uri.Contains("weibocdn.com") || uri.Contains("sinaimg.cn") || uri.Contains("bdstatic.com") || uri.Contains("xhscdn.com");
                        bool isMp4 = uri.Contains(".mp4", StringComparison.OrdinalIgnoreCase) || uri.Contains("/video/tos/", StringComparison.OrdinalIgnoreCase);
                        string ct = "";
                        long clen = 0;
                        try
                        {
                            ct = e.Response?.Headers?.GetHeader("Content-Type") ?? "";
                            if (long.TryParse(e.Response?.Headers?.GetHeader("Content-Length") ?? "0", out long parsedLen)) clen = parsedLen;
                        }
                        catch { }
                        if (clen > 0 && clen < 120000) return;
                        if ((isVideoHost && isMp4) || ct.StartsWith("video/", StringComparison.OrdinalIgnoreCase))
                        {
                            _lastCapturedMediaByTab[_currentTab] = uri;
                        }
                    }
                    catch { }
                };
                TikTokWebView.CoreWebView2.NavigationCompleted += async (s, e) =>
                {
                    try
                    {
                        string cur = TikTokWebView.CoreWebView2.Source ?? "";
                        if (cur.Contains("tiktok.com", StringComparison.OrdinalIgnoreCase))
                            await TikTokWebView.CoreWebView2.ExecuteScriptAsync(TIKTOK_ACTIVE_TRACKER_JS);
                        else if (cur.Contains("toutiao.com", StringComparison.OrdinalIgnoreCase) || cur.Contains("ixigua.com", StringComparison.OrdinalIgnoreCase))
                            await TikTokWebView.CoreWebView2.ExecuteScriptAsync(XIGUA_ACTIVE_TRACKER_JS);
                        else if (cur.Contains("xiaohongshu.com", StringComparison.OrdinalIgnoreCase) || cur.Contains("rednote.com", StringComparison.OrdinalIgnoreCase))
                            await TikTokWebView.CoreWebView2.ExecuteScriptAsync(XHS_ACTIVE_TRACKER_JS);
                        else if (cur.Contains("kuaishou.com", StringComparison.OrdinalIgnoreCase))
                            await TikTokWebView.CoreWebView2.ExecuteScriptAsync(KUAISHOU_ACTIVE_TRACKER_JS);
                    }
                    catch { }
                };
                TikTokWebView.CoreWebView2.WebMessageReceived += async (s, e) =>
                {
                    await HandleWebMessageAsync(e.TryGetWebMessageAsString());
                };

                await BgWebView.EnsureCoreWebView2Async();
                BgWebView.CoreWebView2.IsMuted = true;
                BgWebView.CoreWebView2.Settings.UserAgent = "Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/124.0.0.0 Safari/537.36";
                BgWebView.CoreWebView2.NewWindowRequested += (s, e) =>
                {
                    e.Handled = true;
                    if (!string.IsNullOrEmpty(e.Uri))
                        BgWebView.CoreWebView2.Navigate(e.Uri);
                };
                BgWebView.CoreWebView2.DownloadStarting += (s, e) =>
                {
                    string dlUri = e.DownloadOperation?.Uri ?? "";
                    string dlPath = e.ResultFilePath ?? "";
                    if (dlUri.Contains(".apk", StringComparison.OrdinalIgnoreCase) ||
                        dlPath.EndsWith(".apk", StringComparison.OrdinalIgnoreCase))
                    {
                        e.Cancel = true;
                        e.Handled = true;
                    }
                };
                BgWebView.CoreWebView2.NavigationStarting += (s, e) =>
                {
                    string uri = e.Uri ?? "";
                    if (!uri.StartsWith("http", StringComparison.OrdinalIgnoreCase) || uri.Contains(".apk", StringComparison.OrdinalIgnoreCase))
                        e.Cancel = true;
                };
                BgWebView.CoreWebView2.WebResourceResponseReceived += (s, e) =>
                {
                    try
                    {
                        string uri = e.Request?.Uri ?? "";
                        if (!uri.StartsWith("http", StringComparison.OrdinalIgnoreCase)) return;
                        if (uri.Contains("fe-static") || uri.Contains("bytednsdoc.com") || uri.Contains("earth_v") || uri.Contains(".js") || uri.Contains(".css") || uri.Contains(".png") || uri.Contains(".jpg") || uri.Contains(".webp") || uri.Contains("audio", StringComparison.OrdinalIgnoreCase)) return;
                        bool isVideoHost = uri.Contains("kwaicdn.com") || uri.Contains("zjcdn.com") || uri.Contains("ixigua.com") || uri.Contains("bytevcloud") || uri.Contains("toutiaovod.com") || uri.Contains("weibocdn.com") || uri.Contains("sinaimg.cn") || uri.Contains("bdstatic.com") || uri.Contains("xhscdn.com");
                        bool isMp4 = uri.Contains(".mp4", StringComparison.OrdinalIgnoreCase) || uri.Contains("/video/tos/", StringComparison.OrdinalIgnoreCase);
                        string ct = "";
                        long clen = 0;
                        try
                        {
                            ct = e.Response?.Headers?.GetHeader("Content-Type") ?? "";
                            if (long.TryParse(e.Response?.Headers?.GetHeader("Content-Length") ?? "0", out long parsedLen)) clen = parsedLen;
                        }
                        catch { }
                        if (clen > 0 && clen < 120000) return;
                        if ((isVideoHost && isMp4) || ct.StartsWith("video/", StringComparison.OrdinalIgnoreCase))
                        {
                            _bgCapturedMedia = uri;
                        }
                    }
                    catch { }
                };
                BgWebView.CoreWebView2.WebMessageReceived += async (s, e) =>
                {
                    await HandleWebMessageAsync(e.TryGetWebMessageAsString());
                };
            }
            catch (Exception ex)
            {
                AppendLog($"⚠️ Lỗi khởi tạo trình duyệt tích hợp: {ex.Message}");
            }
        }

        private async Task HandleWebMessageAsync(string raw)
        {
                    try
                    {
                        if (string.IsNullOrEmpty(raw)) return;
                        using var doc = System.Text.Json.JsonDocument.Parse(raw);
                        var root = doc.RootElement;
                        string type = root.GetProperty("type").GetString() ?? "";
                        if (type == "log")
                        {
                            AppendLog(root.GetProperty("msg").GetString() ?? "");
                        }
                        else if (type == "tiktok_active_url")
                        {
                            string activeUrl = root.GetProperty("url").GetString() ?? "";
                            if (!string.IsNullOrEmpty(activeUrl))
                            {
                                Dispatcher.Invoke(() =>
                                {
                                    if (_currentTab == "tiktok" && !TxtUrl.IsKeyboardFocused && TxtUrl.Text != activeUrl)
                                        TxtUrl.Text = activeUrl;
                                });
                            }
                        }
                        else if (type == "xigua_active_url")
                        {
                            string activeUrl = root.GetProperty("url").GetString() ?? "";
                            string stream = root.TryGetProperty("stream", out var stEl) ? (stEl.GetString() ?? "") : "";
                            if (!string.IsNullOrEmpty(stream))
                                _lastCapturedMediaByTab["xigua"] = stream;
                            if (!string.IsNullOrEmpty(activeUrl))
                            {
                                Dispatcher.Invoke(() =>
                                {
                                    if (_currentTab == "xigua" && !TxtUrl.IsKeyboardFocused && TxtUrl.Text != activeUrl)
                                        TxtUrl.Text = activeUrl;
                                });
                            }
                        }
                        else if (type == "xhs_active_url")
                        {
                            string activeUrl = root.GetProperty("url").GetString() ?? "";
                            if (!string.IsNullOrEmpty(activeUrl))
                            {
                                Dispatcher.Invoke(() =>
                                {
                                    if (_currentTab == "xiaohongshu" && !TxtUrl.IsKeyboardFocused && TxtUrl.Text != activeUrl)
                                        TxtUrl.Text = activeUrl;
                                });
                            }
                        }
                        else if (type == "kuaishou_active_url")
                        {
                            string activeUrl = root.GetProperty("url").GetString() ?? "";
                            string stream = root.TryGetProperty("stream", out var stEl) ? (stEl.GetString() ?? "") : "";
                            if (!string.IsNullOrEmpty(stream))
                                _lastCapturedMediaByTab["kuaishou"] = stream;
                            if (!string.IsNullOrEmpty(activeUrl))
                            {
                                Dispatcher.Invoke(() =>
                                {
                                    if (_currentTab == "kuaishou" && !TxtUrl.IsKeyboardFocused && TxtUrl.Text != activeUrl)
                                        TxtUrl.Text = activeUrl;
                                });
                            }
                        }
                        else if (type == "douyin_single")
                        {
                            string streamUrl = root.GetProperty("url").GetString() ?? "";
                            string vidId = root.GetProperty("id").GetString() ?? "";
                            if (!string.IsNullOrEmpty(streamUrl))
                                await DownloadDirectStreamAsync(streamUrl, $"https://www.douyin.com/video/{vidId}", Path.Combine(_saveRoot, "douyin"));
                            else
                            {
                                MarkTabFailed("douyin");
                                AppendLog($"❌ [douyin] Không lấy được luồng MP4 cho video {vidId}. Hãy đảm bảo đã đăng nhập Douyin trên trình duyệt.");
                            }
                        }
                        else if (type == "xhs_single")
                        {
                            string streamUrl = root.GetProperty("url").GetString() ?? "";
                            string vidId = root.GetProperty("id").GetString() ?? "";
                            if (!string.IsNullOrEmpty(streamUrl))
                                await DownloadDirectStreamAsync(streamUrl, $"https://www.xiaohongshu.com/explore/{vidId}", Path.Combine(_saveRoot, "xiaohongshu"), "xhs");
                            else
                            {
                                MarkTabFailed("xiaohongshu");
                                AppendLog($"❌ [xiaohongshu] Không tìm thấy video cho bài {vidId} (có thể là bài ảnh hoặc chưa đăng nhập).");
                            }
                        }
                        else if (type == "xhs_channel")
                        {
                            string chName = root.GetProperty("channel").GetString() ?? "xhs_channel";
                            var items = root.GetProperty("items");
                            string chDir = Path.Combine(_saveRoot, "xiaohongshu", chName);
                            Directory.CreateDirectory(chDir);
                            int total = items.GetArrayLength();
                            AppendLog($"🔍 [xiaohongshu] Kênh {chName}: Đã quét {total} video. Bắt đầu tải vào: {chDir}");
                            int done = 0;
                            foreach (var item in items.EnumerateArray())
                            {
                                if (_stopByTab.TryGetValue("xiaohongshu", out bool stopped) && stopped) break;
                                string vUrl = item.GetProperty("url").GetString() ?? "";
                                string vId = item.GetProperty("id").GetString() ?? "";
                                if (string.IsNullOrEmpty(vUrl)) continue;
                                done++;
                                await DownloadDirectStreamAsync(vUrl, $"https://www.xiaohongshu.com/explore/{vId}", chDir, "xhs", done, total, chName);
                            }
                            AppendLog($"✅ [xiaohongshu] Hoàn tất {done}/{total} video kênh {chName} tại: {chDir}");
                            _channelBatchTcs?.TrySetResult(true);
                        }
                        else if (type == "douyin_channel")
                        {
                            string chName = root.GetProperty("channel").GetString() ?? "douyin_channel";
                            var items = root.GetProperty("items");
                            string chDir = Path.Combine(_saveRoot, "douyin", chName);
                            Directory.CreateDirectory(chDir);
                            int total = items.GetArrayLength();
                            AppendLog($"🔍 [douyin] Kênh {chName}: Đã quét {total} video. Bắt đầu tải vào: {chDir}");
                            int done = 0;
                            foreach (var item in items.EnumerateArray())
                            {
                                if (_stopByTab.TryGetValue("douyin", out bool stopped) && stopped) break;
                                string vUrl = item.GetProperty("url").GetString() ?? "";
                                string vId = item.GetProperty("id").GetString() ?? "";
                                if (string.IsNullOrEmpty(vUrl)) continue;
                                done++;
                                await DownloadDirectStreamAsync(vUrl, $"https://www.douyin.com/video/{vId}", chDir, "douyin", done, total, chName);
                            }
                            AppendLog($"✅ [douyin] Hoàn tất {done}/{total} video kênh {chName} tại: {chDir}");
                            _channelBatchTcs?.TrySetResult(true);
                        }
                        else if (type == "bili_single")
                        {
                            string bvid = root.GetProperty("id").GetString() ?? "";
                            string videoUrl = root.GetProperty("videoUrl").GetString() ?? "";
                            string audioUrl = root.GetProperty("audioUrl").GetString() ?? "";
                            if (!string.IsNullOrEmpty(videoUrl))
                                await DownloadBilibiliDashAsync(videoUrl, audioUrl, bvid, Path.Combine(_saveRoot, "bilibili"));
                            else
                                AppendLog($"❌ [bilibili] Không tìm thấy video cho {bvid} (có thể cần đăng nhập hoặc video trả phí).");
                        }
                        else if (type == "bili_channel")
                        {
                            string chName = SanitizeFolderName(root.GetProperty("channel").GetString() ?? "", "bili_channel");
                            var items = root.GetProperty("items");
                            string chDir = Path.Combine(_saveRoot, "bilibili", chName);
                            Directory.CreateDirectory(chDir);
                            int total = items.GetArrayLength();
                            AppendLog($"🔍 [bilibili] Đã quét {total} video. Đang tải về: {chDir}");
                            int done = 0;
                            using var sem = new System.Threading.SemaphoreSlim(GetThreadCount());
                            var tasks = new System.Collections.Generic.List<Task>();
                            foreach (var item in items.EnumerateArray())
                            {
                                string bvid = item.GetProperty("id").GetString() ?? "";
                                string vUrl = item.GetProperty("videoUrl").GetString() ?? "";
                                string aUrl = item.GetProperty("audioUrl").GetString() ?? "";
                                if (string.IsNullOrEmpty(vUrl)) continue;
                                tasks.Add(Task.Run(async () =>
                                {
                                    await sem.WaitAsync();
                                    try
                                    {
                                        if (_stopByTab.TryGetValue("bilibili", out bool stopped) && stopped) return;
                                        await DownloadBilibiliDashAsync(vUrl, aUrl, bvid, chDir);
                                    }
                                    finally
                                    {
                                        sem.Release();
                                        int cur = System.Threading.Interlocked.Increment(ref done);
                                        int pct = total > 0 ? (cur * 100 / total) : 100;
                                        Dispatcher.Invoke(() => { PbDownload.Value = pct; TxtProgressStatus.Text = $"⬇ [bilibili] Đang tải video {cur}/{total} ({pct}%) | Lưu: {chDir}"; });
                                    }
                                }));
                            }
                            await Task.WhenAll(tasks);
                            AppendLog($"✅ [bilibili] Hoàn tất {done}/{total} video tại: {chDir}");
                            _channelBatchTcs?.TrySetResult(true);
                        }
                        else if (type == "ig_channel")
                        {
                            string chName = root.GetProperty("channel").GetString() ?? "ig_channel";
                            var items = root.GetProperty("items");
                            string chDir = Path.Combine(_saveRoot, "instagram", chName);
                            Directory.CreateDirectory(chDir);
                            int total = items.GetArrayLength();
                            AppendLog($"🚀 [instagram] Đang tải song song 3 luồng ({total} bài) vào: {chDir}");
                            int done = 0;
                            using var sem = new System.Threading.SemaphoreSlim(GetThreadCount());
                            var tasks = new System.Collections.Generic.List<Task>();
                            foreach (var item in items.EnumerateArray())
                            {
                                string postUrl = item.GetString() ?? "";
                                if (string.IsNullOrEmpty(postUrl)) continue;
                                tasks.Add(Task.Run(async () =>
                                {
                                    await sem.WaitAsync();
                                    try
                                    {
                                        if (_stopByTab.TryGetValue("gallery", out bool stopped) && stopped) return;
                                        await RunDownloadAsync(postUrl, "gallery", chDir);
                                    }
                                    finally
                                    {
                                        sem.Release();
                                        int cur = System.Threading.Interlocked.Increment(ref done);
                                        int pct = total > 0 ? (cur * 100 / total) : 100;
                                        Dispatcher.Invoke(() => { PbDownload.Value = pct; TxtProgressStatus.Text = $"⬇ [instagram] Kênh: {cur}/{total} ({pct}%) | {chDir}"; });
                                    }
                                }));
                            }
                            await Task.WhenAll(tasks);
                            AppendLog($"🎉 [instagram] Hoàn tất {done}/{total} bài tại: {chDir}");
                            _channelBatchTcs?.TrySetResult(true);
                        }
                        else if (type == "haokan_single")
                        {
                            string streamUrl = root.GetProperty("url").GetString() ?? "";
                            string vidId = root.GetProperty("id").GetString() ?? "";
                            if (!string.IsNullOrEmpty(streamUrl))
                                await DownloadDirectStreamAsync(streamUrl, $"https://haokan.baidu.com/v?vid={vidId}", Path.Combine(_saveRoot, "haokan"), "haokan");
                            else
                            {
                                MarkTabFailed("haokan");
                                AppendLog($"❌ [haokan] Không tìm thấy luồng MP4 cho video {vidId}.");
                            }
                        }
                        else if (type == "haokan_channel")
                        {
                            string chName = root.GetProperty("channel").GetString() ?? "haokan_channel";
                            var items = root.GetProperty("items");
                            string chDir = Path.Combine(_saveRoot, "haokan", chName);
                            Directory.CreateDirectory(chDir);
                            int total = items.GetArrayLength();
                            AppendLog($"🔍 [haokan] Kênh {chName}: Đã quét {total} video. Bắt đầu tải vào: {chDir}");
                            int done = 0;
                            foreach (var item in items.EnumerateArray())
                            {
                                if (_stopByTab.TryGetValue("haokan", out bool stopped) && stopped) break;
                                string vUrl = item.GetProperty("url").GetString() ?? "";
                                string vId = item.GetProperty("id").GetString() ?? "";
                                if (string.IsNullOrEmpty(vUrl)) continue;
                                done++;
                                await DownloadDirectStreamAsync(vUrl, $"https://haokan.baidu.com/v?vid={vId}", chDir, "haokan", done, total, chName);
                            }
                            AppendLog($"✅ [haokan] Hoàn tất {done}/{total} video kênh {chName} tại: {chDir}");
                            _channelBatchTcs?.TrySetResult(true);
                        }
                        else if (type == "kuaishou_single")
                        {
                            string streamUrl = root.GetProperty("url").GetString() ?? "";
                            string vidId = root.GetProperty("id").GetString() ?? "";
                            if (string.IsNullOrEmpty(streamUrl) && _lastCapturedMediaByTab.TryGetValue("kuaishou", out string? sniffedKs) && !string.IsNullOrEmpty(sniffedKs))
                                streamUrl = sniffedKs;
                            if (!string.IsNullOrEmpty(streamUrl))
                                await DownloadDirectStreamAsync(streamUrl, $"https://www.kuaishou.com/short-video/{vidId}", Path.Combine(_saveRoot, "kuaishou"), "kuaishou");
                            else
                            {
                                MarkTabFailed("kuaishou");
                                AppendLog($"❌ [kuaishou] Không tìm thấy video {vidId} (hãy phát thử video trên màn hình rồi bấm tải).");
                            }
                        }
                        else if (type == "xigua_single")
                        {
                            string streamUrl = root.GetProperty("url").GetString() ?? "";
                            string vidId = root.GetProperty("id").GetString() ?? "";
                            string pageUrl = root.TryGetProperty("pageUrl", out var pEl) ? (pEl.GetString() ?? "") : "";
                            if (string.IsNullOrEmpty(streamUrl) && !string.IsNullOrEmpty(_bgCapturedMedia))
                                streamUrl = _bgCapturedMedia;
                            if (string.IsNullOrEmpty(streamUrl) && _lastCapturedMediaByTab.TryGetValue("xigua", out string? sniffedXg) && !string.IsNullOrEmpty(sniffedXg))
                                streamUrl = sniffedXg;
                            if (!string.IsNullOrEmpty(streamUrl))
                                await DownloadDirectStreamAsync(streamUrl, string.IsNullOrEmpty(pageUrl) ? $"https://www.toutiao.com/video/{vidId}/" : pageUrl, Path.Combine(_saveRoot, "xigua"), "xigua");
                            else
                                await RunDownloadAsync(!string.IsNullOrEmpty(pageUrl) ? pageUrl : $"https://www.toutiao.com/video/{vidId}/", "xigua");
                        }
                        else if (type == "weibo_single")
                        {
                            string streamUrl = root.GetProperty("url").GetString() ?? "";
                            string vidId = root.GetProperty("id").GetString() ?? "";
                            string pageUrl = root.TryGetProperty("pageUrl", out var pEl) ? (pEl.GetString() ?? "") : "";
                            if (string.IsNullOrEmpty(streamUrl) && _lastCapturedMediaByTab.TryGetValue("weibo", out string? sniffedWb) && !string.IsNullOrEmpty(sniffedWb))
                                streamUrl = sniffedWb;
                            if (!string.IsNullOrEmpty(streamUrl))
                                await DownloadDirectStreamAsync(streamUrl, string.IsNullOrEmpty(pageUrl) ? $"https://weibo.com/tv/show/{vidId}" : pageUrl, Path.Combine(_saveRoot, "weibo"), "weibo");
                            else
                                await RunDownloadAsync(!string.IsNullOrEmpty(pageUrl) ? pageUrl : (TikTokWebView.CoreWebView2?.Source ?? $"https://weibo.com/{vidId}"), "weibo");
                        }
                        else if (type == "kuaishou_channel")
                        {
                            string chName = root.GetProperty("channel").GetString() ?? "kuaishou_channel";
                            var items = root.GetProperty("items");
                            string chDir = Path.Combine(_saveRoot, "kuaishou", chName);
                            Directory.CreateDirectory(chDir);
                            int total = items.GetArrayLength();
                            AppendLog($"🔍 [kuaishou] Kênh {chName}: Đã quét {total} video. Bắt đầu tải vào: {chDir}");
                            int done = 0;
                            foreach (var item in items.EnumerateArray())
                            {
                                if (_stopByTab.TryGetValue("kuaishou", out bool stopped) && stopped) break;
                                string vUrl = item.GetProperty("url").GetString() ?? "";
                                string vId = item.GetProperty("id").GetString() ?? "";
                                if (string.IsNullOrEmpty(vUrl)) continue;
                                done++;
                                await DownloadDirectStreamAsync(vUrl, $"https://www.kuaishou.com/short-video/{vId}", chDir, "kuaishou", done, total, chName);
                            }
                            AppendLog($"✅ [kuaishou] Hoàn tất {done}/{total} video kênh {chName} tại: {chDir}");
                            _channelBatchTcs?.TrySetResult(true);
                        }
                        else if (type == "xigua_channel")
                        {
                            string chName = root.GetProperty("channel").GetString() ?? "xigua_channel";
                            var items = root.GetProperty("items");
                            string chDir = Path.Combine(_saveRoot, "xigua", chName);
                            Directory.CreateDirectory(chDir);
                            int total = items.GetArrayLength();
                            AppendLog($"🔍 [xigua] Kênh {chName}: Đã quét {total} video. Đang tải về: {chDir}");
                            int done = 0;
                            var urlList = new System.Collections.Generic.List<string>();
                            foreach (var item in items.EnumerateArray())
                            {
                                string u = item.GetString() ?? "";
                                if (!string.IsNullOrEmpty(u)) urlList.Add(u);
                            }
                            foreach (var postUrl in urlList)
                            {
                                if (_stopByTab.TryGetValue("xigua", out bool stopped) && stopped) break;
                                done++;
                                _bgCapturedMedia = "";
                                string captured = "";
                                var bgCore = BgWebView.CoreWebView2 ?? TikTokWebView.CoreWebView2;
                                if (bgCore != null)
                                {
                                    Dispatcher.Invoke(() => bgCore.Navigate(postUrl));
                                    for (int w = 0; w < 14; w++)
                                    {
                                        if (_stopByTab.TryGetValue("xigua", out bool st) && st) break;
                                        await Task.Delay(500);
                                        if (!string.IsNullOrEmpty(_bgCapturedMedia))
                                        {
                                            captured = _bgCapturedMedia;
                                            break;
                                        }
                                        try
                                        {
                                            string domRes = await bgCore.ExecuteScriptAsync("(() => { const vids = Array.from(document.querySelectorAll('video')); for (const v of vids) { const s = v.currentSrc || v.src || ''; if (s && s.startsWith('http') && !s.startsWith('blob:') && !s.includes('bytednsdoc') && !s.includes('earth_v')) return s; } return ''; })()");
                                            string domUrl = domRes.Trim('"');
                                            if (!string.IsNullOrEmpty(domUrl)) { captured = domUrl; break; }
                                        }
                                        catch { }
                                    }
                                }
                                if (!string.IsNullOrEmpty(captured))
                                    await DownloadDirectStreamAsync(captured, postUrl, chDir, "xigua", done, total, chName);
                                else
                                    AppendLog($"⚠️ [xigua] Bỏ qua video {done}/{total} (không bắt được luồng phát): {postUrl}");
                                int pct = total > 0 ? (done * 100 / total) : 100;
                                Dispatcher.Invoke(() => { PbDownload.Value = pct; TxtProgressStatus.Text = $"⬇ [xigua] Đang tải video {done}/{total} ({pct}%) | Lưu: {chDir}"; });
                            }
                            AppendLog($"✅ [xigua] Hoàn tất {done}/{total} video tại: {chDir}");
                            _channelBatchTcs?.TrySetResult(true);
                        }
                        else if (type == "weibo_channel")
                        {
                            string plat = "weibo";
                            string chName = root.GetProperty("channel").GetString() ?? $"{plat}_channel";
                            var items = root.GetProperty("items");
                            string chDir = Path.Combine(_saveRoot, plat, chName);
                            Directory.CreateDirectory(chDir);
                            int total = items.GetArrayLength();
                            AppendLog($"🔍 [{plat}] Kênh {chName}: Đã quét {total} video. Đang tải về: {chDir}");
                            int done = 0;
                            using var sem = new System.Threading.SemaphoreSlim(GetThreadCount());
                            var tasks = new System.Collections.Generic.List<Task>();
                            foreach (var item in items.EnumerateArray())
                            {
                                string postUrl = item.GetString() ?? "";
                                if (string.IsNullOrEmpty(postUrl)) continue;
                                tasks.Add(Task.Run(async () =>
                                {
                                    await sem.WaitAsync();
                                    try
                                    {
                                        if (_stopByTab.TryGetValue(plat, out bool stopped) && stopped) return;
                                        await RunDownloadAsync(postUrl, plat, chDir, "single", "yt-dlp");
                                    }
                                    finally
                                    {
                                        sem.Release();
                                        int cur = System.Threading.Interlocked.Increment(ref done);
                                        int pct = total > 0 ? (cur * 100 / total) : 100;
                                        Dispatcher.Invoke(() => { PbDownload.Value = pct; TxtProgressStatus.Text = $"⬇ [{plat}] Đang tải video {cur}/{total} ({pct}%) | Lưu: {chDir}"; });
                                    }
                                }));
                            }
                            await Task.WhenAll(tasks);
                            AppendLog($"✅ [{plat}] Hoàn tất {done}/{total} video tại: {chDir}");
                            _channelBatchTcs?.TrySetResult(true);
                        }
                    }
                    catch (Exception ex)
                    {
                        MarkTabFailed(_activeJobTab ?? _currentTab);
                        _channelBatchTcs?.TrySetResult(false);
                        AppendLog($"⚠️ Lỗi WebMessage: {ex.Message}");
                    }
        }

        private void TxtUrl_KeyDown(object sender, System.Windows.Input.KeyEventArgs e)
        {
            if (e.Key == System.Windows.Input.Key.Enter && TikTokWebView.CoreWebView2 != null)
            {
                string u = TxtUrl.Text.Trim();
                if (u.StartsWith("http"))
                {
                    TikTokWebView.Visibility = Visibility.Visible;
                    TxtBatchUrls.Visibility = Visibility.Collapsed;
                    TikTokWebView.CoreWebView2.Navigate(u);
                }
            }
        }

        private void AppendLog(string msg)
        {
            Dispatcher.Invoke(() =>
            {
                TxtLog.AppendText($"\n{msg}");
                TxtLog.ScrollToEnd();
            });
        }

        private string GetTargetDir() => string.IsNullOrEmpty(_saveRoot)
            ? ""
            : Path.Combine(_saveRoot, _currentTab == "gallery" ? "instagram" : _currentTab);

        private void UpdateAuthNote(string tab)
        {
            var (text, hex) = tab switch
            {
                "tiktok" => ("ℹ️ TikTok: Video lẻ & Kênh công khai KHÔNG cần đăng nhập (trừ video riêng tư/giới hạn).", "#15803D"),
                "youtube" => ("ℹ️ YouTube: Video lẻ, Playlist & Kênh công khai KHÔNG cần đăng nhập (trừ video giới hạn tuổi/thành viên).", "#15803D"),
                "douyin" => ("ℹ️ Douyin: Video lẻ KHÔNG cần đăng nhập | Tải toàn bộ kênh BẮT BUỘC đăng nhập trên trình duyệt để cuộn đủ danh sách.", "#B45309"),
                "xiaohongshu" => ("ℹ️ Xiaohongshu / RedNote: Video lẻ & Toàn bộ kênh BẮT BUỘC đăng nhập trên trình duyệt.", "#BE123C"),
                "bilibili" => ("ℹ️ Bilibili: Video lẻ KHÔNG cần đăng nhập | Toàn bộ kênh & 1080p60/4K BẮT BUỘC đăng nhập trên trình duyệt.", "#B45309"),
                "gallery" => ("ℹ️ Instagram: Reel / Video lẻ công khai KHÔNG cần đăng nhập | Toàn bộ kênh, Ảnh/Album & Story BẮT BUỘC đăng nhập trên trình duyệt.", "#B45309"),
                "haokan" => ("ℹ️ Haokan (Baidu): Video lẻ & Kênh công khai thường KHÔNG cần đăng nhập.", "#15803D"),
                "xigua" => ("ℹ️ Toutiao (今日头条): Video lẻ thường KHÔNG cần đăng nhập | Kênh & chất lượng cao nên đăng nhập trên trình duyệt.", "#B45309"),
                "kuaishou" => ("ℹ️ Kuaishou (快手): Video lẻ công khai KHÔNG cần đăng nhập | Toàn bộ kênh nên đăng nhập trên trình duyệt để cuộn đủ.", "#B45309"),
                "weibo" => ("ℹ️ Weibo (微博): Video công khai thường KHÔNG cần đăng nhập | Kênh & bài giới hạn cần đăng nhập trên trình duyệt.", "#B45309"),
                _ => ("ℹ️ Tổng hợp: Dán nhiều link (mỗi dòng 1 link); link kênh cần đăng nhập sẵn trên tab tương ứng.", "#0369A1"),
            };
            TxtAuthNote.Text = text;
            TxtAuthNote.Foreground = new SolidColorBrush((Color)ColorConverter.ConvertFromString(hex));
        }

        private void SelectTab(string tab, int engineIndex, string homeUrl, Button activeBtn)
        {
            _currentTab = tab;
            CmbEngine.SelectedIndex = engineIndex;

            foreach (var b in new[] { NavTikTok, NavYouTube, NavDouyin, NavXhs, NavBilibili, NavGallery, NavLive, NavXigua, NavKuaishou, NavWeibo, NavAll })
            {
                b.Tag = null;
                b.ClearValue(Control.BackgroundProperty);
                b.ClearValue(Control.ForegroundProperty);
                b.ClearValue(Control.FontWeightProperty);
            }
            NavQueue.Tag = "QueueIdle";
            NavQueue.ClearValue(Control.BackgroundProperty);
            NavQueue.ClearValue(Control.ForegroundProperty);
            NavQueue.ClearValue(Control.FontWeightProperty);

            activeBtn.Tag = "Active";

            QueuePanel.Visibility = Visibility.Collapsed;
            bool showWeb = !string.IsNullOrEmpty(homeUrl);
            TikTokWebView.Visibility = showWeb ? Visibility.Visible : Visibility.Collapsed;
            TxtBatchUrls.Visibility = showWeb ? Visibility.Collapsed : Visibility.Visible;
            BtnToggleBatch.Content = showWeb ? "📋 Nhập nhiều link" : "🌐 Quay lại Web";
            BtnStopTab.Content = "⏹ Dừng ▾";
            TxtStatusInfo.Text = string.IsNullOrEmpty(_saveRoot) ? "Lưu: Chưa chọn (Bấm tải để chọn)" : $"Lưu: {GetTargetDir()}";
            UpdateAuthNote(tab);
            UpdateRetryButtonUI();
            if (TikTokWebView.CoreWebView2 != null)
            {
                try
                {
                    TikTokWebView.CoreWebView2.Settings.UserAgent = "Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/124.0.0.0 Safari/537.36";
                    string tDir = GetTargetDir();
                    if (!string.IsNullOrEmpty(tDir))
                    {
                        Directory.CreateDirectory(tDir);
                        TikTokWebView.CoreWebView2.Profile.DefaultDownloadFolderPath = tDir;
                    }
                }
                catch { }
            }
            if (showWeb)
            {
                TxtUrl.Text = homeUrl;
                if (TikTokWebView.CoreWebView2 != null)
                    TikTokWebView.CoreWebView2.Navigate(homeUrl);
                else
                    TikTokWebView.Source = new Uri(homeUrl);
            }
        }

        private void BtnToggleBatch_Click(object sender, RoutedEventArgs e)
        {
            QueuePanel.Visibility = Visibility.Collapsed;
            bool showingWeb = TikTokWebView.Visibility == Visibility.Visible;
            TikTokWebView.Visibility = showingWeb ? Visibility.Collapsed : Visibility.Visible;
            TxtBatchUrls.Visibility = showingWeb ? Visibility.Visible : Visibility.Collapsed;
            BtnToggleBatch.Content = showingWeb ? "🌐 Quay lại Web" : "📋 Nhập nhiều link";
        }

        private void BtnQueue_Click(object sender, RoutedEventArgs e)
        {
            foreach (var b in new[] { NavTikTok, NavYouTube, NavDouyin, NavXhs, NavBilibili, NavGallery, NavLive, NavXigua, NavKuaishou, NavWeibo, NavAll })
            {
                b.Tag = null;
                b.ClearValue(Control.BackgroundProperty);
                b.ClearValue(Control.ForegroundProperty);
                b.ClearValue(Control.FontWeightProperty);
            }
            NavQueue.Tag = "Active";
            NavQueue.ClearValue(Control.BackgroundProperty);
            NavQueue.ClearValue(Control.ForegroundProperty);
            NavQueue.ClearValue(Control.FontWeightProperty);
            TikTokWebView.Visibility = Visibility.Collapsed;
            TxtBatchUrls.Visibility = Visibility.Collapsed;
            QueuePanel.Visibility = Visibility.Visible;
        }

        private void BtnBackToWeb_Click(object sender, RoutedEventArgs e)
        {
            QueuePanel.Visibility = Visibility.Collapsed;
            TxtBatchUrls.Visibility = Visibility.Collapsed;
            TikTokWebView.Visibility = Visibility.Visible;
            BtnToggleBatch.Content = "📋 Nhập nhiều link";
        }

        private void BtnClearQueue_Click(object sender, RoutedEventArgs e)
        {
            while (_jobQueue.TryDequeue(out _)) { }
            Dispatcher.Invoke(() =>
            {
                for (int i = _queueDisplay.Count - 1; i >= 0; i--)
                {
                    if (_queueDisplay[i].Id != _activeJobId)
                        _queueDisplay.RemoveAt(i);
                }
                RefreshQueueHeader();
            });
            AppendLog("🗑 Đã xóa toàn bộ tác vụ đang chờ trong hàng đợi.");
        }

        private void BtnRemoveQueueItem_Click(object sender, RoutedEventArgs e)
        {
            if (sender is not Button b || b.Tag is not Guid id || id == _activeJobId) return;
            var kept = new System.Collections.Generic.List<DownloadJob>();
            while (_jobQueue.TryDequeue(out var j))
            {
                if (j.Id != id) kept.Add(j);
            }
            foreach (var j in kept) _jobQueue.Enqueue(j);
            _queueJobsById.TryRemove(id, out _);
            Dispatcher.Invoke(() =>
            {
                var disp = System.Linq.Enumerable.FirstOrDefault(_queueDisplay, x => x.Id == id);
                if (disp != null) _queueDisplay.Remove(disp);
                RefreshQueueHeader();
            });
        }

        private void BtnRetryQueueItem_Click(object sender, RoutedEventArgs e)
        {
            if (!EnsureLicensed()) return;
            if (sender is not Button b || b.Tag is not Guid id || id == _activeJobId) return;
            if (!_queueJobsById.TryGetValue(id, out var oldJob)) return;
            Dispatcher.Invoke(() =>
            {
                var disp = System.Linq.Enumerable.FirstOrDefault(_queueDisplay, x => x.Id == id);
                if (disp != null) _queueDisplay.Remove(disp);
                RefreshQueueHeader();
            });
            _queueJobsById.TryRemove(id, out _);
            _stopByTab[oldJob.Tab] = false;
            ClearTabFailed(oldJob.Tab);
            AppendLog($"🔄 [{oldJob.Tab}] Đang tải lại từ hàng chờ: {oldJob.Url}");
            EnqueueJobs(new[] { oldJob with { Id = Guid.NewGuid() } });
        }

        private void BtnRetryAllQueue_Click(object sender, RoutedEventArgs e)
        {
            if (!EnsureLicensed()) return;
            var toRetry = new System.Collections.Generic.List<DownloadJob>();
            for (int i = _queueDisplay.Count - 1; i >= 0; i--)
            {
                var item = _queueDisplay[i];
                if (item.Id == _activeJobId) continue;
                if (item.CanRetry == Visibility.Visible && _queueJobsById.TryGetValue(item.Id, out var job))
                {
                    _queueDisplay.RemoveAt(i);
                    _queueJobsById.TryRemove(item.Id, out _);
                    _stopByTab[job.Tab] = false;
                    ClearTabFailed(job.Tab);
                    toRetry.Add(job with { Id = Guid.NewGuid() });
                }
            }
            if (toRetry.Count > 0)
            {
                toRetry.Reverse();
                RefreshQueueHeader();
                AppendLog($"🔄 [Hàng đợi] Đang tải lại {toRetry.Count} mục lỗi/đã dừng...");
                EnqueueJobs(toRetry);
            }
        }

        private void BtnResumeQueue_Click(object sender, RoutedEventArgs e)
        {
            if (!EnsureLicensed()) return;
            BtnRetryAllQueue_Click(sender, e);
            bool shouldStart = false;
            lock (_queueLock)
            {
                if (!_isQueueRunning && !_jobQueue.IsEmpty)
                {
                    _isQueueRunning = true;
                    shouldStart = true;
                }
            }
            if (shouldStart)
            {
                AppendLog("▶ [Hàng đợi] Tiếp tục tải các mục đang chờ...");
                _ = ProcessQueueAsync();
            }
        }

        private void RefreshQueueHeader()
        {
            int cnt = _queueDisplay.Count;
            NavQueue.Content = $"📋 Hàng chờ tải ({cnt})";
            TxtQueueHeader.Text = $"📋 Danh sách hàng chờ tải video / kênh ({cnt} mục)";
        }

        private void BtnTikTok_Click(object sender, RoutedEventArgs e) => SelectTab("tiktok", 1, "https://www.tiktok.com/", NavTikTok);
        private void BtnYouTube_Click(object sender, RoutedEventArgs e) => SelectTab("youtube", 0, "https://www.youtube.com/", NavYouTube);
        private void BtnDouyin_Click(object sender, RoutedEventArgs e) => SelectTab("douyin", 6, "https://www.douyin.com/", NavDouyin);
        private void BtnXhs_Click(object sender, RoutedEventArgs e) => SelectTab("xiaohongshu", 2, "https://www.xiaohongshu.com/", NavXhs);
        private void BtnBilibili_Click(object sender, RoutedEventArgs e) => SelectTab("bilibili", 4, "https://www.bilibili.com/", NavBilibili);
        private void BtnGallery_Click(object sender, RoutedEventArgs e) => SelectTab("gallery", 0, "https://www.instagram.com/", NavGallery);
        private void BtnLive_Click(object sender, RoutedEventArgs e) => SelectTab("haokan", 0, "https://haokan.baidu.com/", NavLive);
        private void BtnXigua_Click(object sender, RoutedEventArgs e) => SelectTab("xigua", 0, "https://www.toutiao.com/?channel=video", NavXigua);
        private void BtnKuaishou_Click(object sender, RoutedEventArgs e) => SelectTab("kuaishou", 0, "https://www.kuaishou.com/new-reco", NavKuaishou);
        private void BtnWeibo_Click(object sender, RoutedEventArgs e) => SelectTab("weibo", 0, "https://weibo.com/tv", NavWeibo);
        private void BtnAll_Click(object sender, RoutedEventArgs e) => SelectTab("all", 0, "https://www.google.com/", NavAll);

        private static string GetSaveFolderConfigPath()
        {
            string dir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "SocialDownloaderPro");
            Directory.CreateDirectory(dir);
            return Path.Combine(dir, "save_folder.txt");
        }

        private void LoadSavedFolder()
        {
            try
            {
                string cfg = GetSaveFolderConfigPath();
                if (File.Exists(cfg))
                {
                    string saved = File.ReadAllText(cfg, Encoding.UTF8).Trim();
                    string root = string.IsNullOrEmpty(saved) ? "" : (Path.GetPathRoot(saved) ?? "");
                    if (!string.IsNullOrEmpty(saved) && !string.IsNullOrEmpty(root) && Directory.Exists(root))
                    {
                        _saveRoot = saved;
                        TxtStatusInfo.Text = $"Lưu: {GetTargetDir()}";
                        return;
                    }
                }
            }
            catch { }
            _saveRoot = "";
            TxtStatusInfo.Text = "Lưu: Chưa chọn (Bấm tải để chọn)";
        }

        private void SaveFolderConfig(string folder)
        {
            try { File.WriteAllText(GetSaveFolderConfigPath(), folder, new UTF8Encoding(false)); } catch { }
        }

        private bool EnsureSaveRootSelected()
        {
            string root = string.IsNullOrEmpty(_saveRoot) ? "" : (Path.GetPathRoot(_saveRoot) ?? "");
            if (!string.IsNullOrEmpty(_saveRoot) && !string.IsNullOrEmpty(root) && Directory.Exists(root))
                return true;

            var dlg = new OpenFolderDialog { Title = "Chọn thư mục lưu video tải xuống" };
            if (dlg.ShowDialog() == true && !string.IsNullOrWhiteSpace(dlg.FolderName))
            {
                _saveRoot = dlg.FolderName.Trim();
                SaveFolderConfig(_saveRoot);
                TxtStatusInfo.Text = $"Lưu: {GetTargetDir()}";
                if (TikTokWebView.CoreWebView2 != null)
                {
                    try
                    {
                        Directory.CreateDirectory(GetTargetDir());
                        TikTokWebView.CoreWebView2.Profile.DefaultDownloadFolderPath = GetTargetDir();
                    }
                    catch { }
                }
                AppendLog($"📁 Đã chọn thư mục lưu: {_saveRoot}");
                return true;
            }
            AppendLog("⚠️ Bạn chưa chọn thư mục lưu video.");
            return false;
        }

        private void BtnPickFolder_Click(object sender, RoutedEventArgs e)
        {
            var dlg = new OpenFolderDialog { Title = "Chọn thư mục lưu video tải xuống" };
            if (dlg.ShowDialog() == true)
            {
                _saveRoot = dlg.FolderName;
                SaveFolderConfig(_saveRoot);
                TxtStatusInfo.Text = $"Lưu: {GetTargetDir()}";
                if (TikTokWebView.CoreWebView2 != null)
                {
                    try
                    {
                        Directory.CreateDirectory(GetTargetDir());
                        TikTokWebView.CoreWebView2.Profile.DefaultDownloadFolderPath = GetTargetDir();
                    }
                    catch { }
                }
                AppendLog($"📁 Đã đổi thư mục gốc: {_saveRoot}");
            }
        }

        private void BtnOpenFolder_Click(object sender, RoutedEventArgs e)
        {
            if (!EnsureSaveRootSelected()) return;
            string dir = GetTargetDir();
            Directory.CreateDirectory(dir);
            Process.Start("explorer.exe", dir);
        }

        private void BtnUpdateApp_Click(object sender, RoutedEventArgs e) => ShowUpdateDialog();

        private void ShowUpdateDialog()
        {
            var dlg = new Window
            {
                Title = "Cập Nhật Ứng Dụng — TikTok Network",
                Width = 490,
                Height = 320,
                WindowStartupLocation = WindowStartupLocation.CenterOwner,
                Owner = this,
                ResizeMode = ResizeMode.NoResize,
                Background = new SolidColorBrush((Color)ColorConverter.ConvertFromString("#0F172A"))
            };
            var root = new StackPanel { Margin = new Thickness(22, 18, 22, 18) };
            root.Children.Add(new TextBlock
            {
                Text = $"🔄 Cập Nhật TikTok Network (v{AppVersion})",
                FontSize = 17,
                FontWeight = FontWeights.Bold,
                Foreground = new SolidColorBrush((Color)ColorConverter.ConvertFromString("#38BDF8")),
                Margin = new Thickness(0, 0, 0, 6)
            });
            root.Children.Add(new TextBlock
            {
                Text = "Khi có bản nâng cấp mới, toàn bộ Key bản quyền và Thư mục lưu của bạn sẽ được giữ nguyên tự động, không cần nhập lại.",
                FontSize = 12,
                Foreground = new SolidColorBrush((Color)ColorConverter.ConvertFromString("#CBD5E1")),
                TextWrapping = TextWrapping.Wrap,
                Margin = new Thickness(0, 0, 0, 12)
            });
            root.Children.Add(new TextBlock
            {
                Text = "Link kiểm tra cập nhật Online (file JSON hoặc link tải .exe trực tiếp):",
                FontSize = 11.5,
                Foreground = new SolidColorBrush((Color)ColorConverter.ConvertFromString("#94A3B8")),
                Margin = new Thickness(0, 0, 0, 5)
            });
            var txtUpdateUrl = new TextBox
            {
                Text = "",
                FontSize = 12.5,
                Padding = new Thickness(10, 7, 10, 7),
                Background = new SolidColorBrush((Color)ColorConverter.ConvertFromString("#020617")),
                Foreground = Brushes.White,
                BorderBrush = new SolidColorBrush((Color)ColorConverter.ConvertFromString("#334155")),
                BorderThickness = new Thickness(1),
                Margin = new Thickness(0, 0, 0, 10)
            };
            root.Children.Add(txtUpdateUrl);

            var lblStatus = new TextBlock
            {
                Text = $"Phiên bản hiện tại: v{AppVersion} — Sẵn sàng cập nhật.",
                FontSize = 12,
                Foreground = new SolidColorBrush((Color)ColorConverter.ConvertFromString("#34D399")),
                TextWrapping = TextWrapping.Wrap,
                Margin = new Thickness(0, 0, 0, 14)
            };
            root.Children.Add(lblStatus);

            var btnRow = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right };
            var btnPickLocal = new Button
            {
                Content = "📂 Chọn file nâng cấp (.exe)",
                Background = new SolidColorBrush((Color)ColorConverter.ConvertFromString("#0284C7")),
                Foreground = Brushes.White,
                FontWeight = FontWeights.SemiBold,
                Padding = new Thickness(12, 8, 12, 8),
                Margin = new Thickness(0, 0, 8, 0),
                BorderThickness = new Thickness(0),
                Cursor = System.Windows.Input.Cursors.Hand
            };
            var btnCheckOnline = new Button
            {
                Content = "🌐 Tải bản mới Online",
                Background = new SolidColorBrush((Color)ColorConverter.ConvertFromString("#059669")),
                Foreground = Brushes.White,
                FontWeight = FontWeights.SemiBold,
                Padding = new Thickness(12, 8, 12, 8),
                Margin = new Thickness(0, 0, 8, 0),
                BorderThickness = new Thickness(0),
                Cursor = System.Windows.Input.Cursors.Hand
            };
            var btnClose = new Button
            {
                Content = "Đóng",
                Background = new SolidColorBrush((Color)ColorConverter.ConvertFromString("#334155")),
                Foreground = Brushes.White,
                Padding = new Thickness(12, 8, 12, 8),
                BorderThickness = new Thickness(0),
                Cursor = System.Windows.Input.Cursors.Hand
            };
            btnClose.Click += (_, _) => dlg.Close();
            btnPickLocal.Click += (_, _) =>
            {
                var ofd = new OpenFileDialog
                {
                    Title = "Chọn file TikTokNetwork.exe bản mới",
                    Filter = "Ứng dụng (*.exe)|*.exe"
                };
                if (ofd.ShowDialog() == true && File.Exists(ofd.FileName))
                {
                    try
                    {
                        Process.Start(new ProcessStartInfo { FileName = ofd.FileName, UseShellExecute = true });
                        Application.Current.Shutdown();
                    }
                    catch (Exception ex)
                    {
                        lblStatus.Text = $"❌ Không mở được file cập nhật: {ex.Message}";
                        lblStatus.Foreground = new SolidColorBrush((Color)ColorConverter.ConvertFromString("#FB7185"));
                    }
                }
            };
            btnCheckOnline.Click += async (_, _) =>
            {
                string u = txtUpdateUrl.Text.Trim();
                if (!u.StartsWith("http", StringComparison.OrdinalIgnoreCase))
                {
                    lblStatus.Text = "ℹ️ Vui lòng dán link tải bản mới (hoặc bấm 'Chọn file nâng cấp (.exe)' nếu bạn đã tải sẵn về máy).";
                    lblStatus.Foreground = new SolidColorBrush((Color)ColorConverter.ConvertFromString("#FBBF24"));
                    return;
                }
                btnCheckOnline.IsEnabled = false;
                lblStatus.Text = "⏳ Đang kiểm tra & tải bản cập nhật...";
                lblStatus.Foreground = new SolidColorBrush((Color)ColorConverter.ConvertFromString("#38BDF8"));
                try
                {
                    using var http = new System.Net.Http.HttpClient { Timeout = TimeSpan.FromMinutes(3) };
                    string dlUrl = u;
                    if (u.EndsWith(".json", StringComparison.OrdinalIgnoreCase))
                    {
                        string json = await http.GetStringAsync(u);
                        using var jdoc = System.Text.Json.JsonDocument.Parse(json);
                        string ver = jdoc.RootElement.TryGetProperty("version", out var vEl) ? (vEl.GetString() ?? "") : "";
                        dlUrl = jdoc.RootElement.TryGetProperty("url", out var uEl) ? (uEl.GetString() ?? "") : "";
                        if (string.Equals(ver, AppVersion, StringComparison.OrdinalIgnoreCase))
                        {
                            lblStatus.Text = $"✅ Bạn đang dùng phiên bản mới nhất (v{AppVersion}).";
                            lblStatus.Foreground = new SolidColorBrush((Color)ColorConverter.ConvertFromString("#34D399"));
                            btnCheckOnline.IsEnabled = true;
                            return;
                        }
                    }
                    if (string.IsNullOrEmpty(dlUrl))
                    {
                        lblStatus.Text = "❌ Không tìm thấy đường dẫn tải bản mới.";
                        lblStatus.Foreground = new SolidColorBrush((Color)ColorConverter.ConvertFromString("#FB7185"));
                        btnCheckOnline.IsEnabled = true;
                        return;
                    }
                    string tmpExe = Path.Combine(Path.GetTempPath(), $"TikTokNetwork_Update_{DateTimeOffset.UtcNow.ToUnixTimeSeconds()}.exe");
                    byte[] bytes = await http.GetByteArrayAsync(dlUrl);
                    await File.WriteAllBytesAsync(tmpExe, bytes);
                    lblStatus.Text = "✅ Tải xong bản mới! Đang khởi động bản nâng cấp...";
                    Process.Start(new ProcessStartInfo { FileName = tmpExe, UseShellExecute = true });
                    Application.Current.Shutdown();
                }
                catch (Exception ex)
                {
                    lblStatus.Text = $"❌ Lỗi kiểm tra cập nhật: {ex.Message}";
                    lblStatus.Foreground = new SolidColorBrush((Color)ColorConverter.ConvertFromString("#FB7185"));
                    btnCheckOnline.IsEnabled = true;
                }
            };

            btnRow.Children.Add(btnPickLocal);
            btnRow.Children.Add(btnCheckOnline);
            btnRow.Children.Add(btnClose);
            root.Children.Add(btnRow);
            dlg.Content = root;
            dlg.ShowDialog();
        }

        private static string SanitizeFolderName(string name, string fallback = "channel")
        {
            string clean = Regex.Replace((name ?? "").Trim(), @"[\\/:*?""<>|\r\n]+", "_").Trim(' ', '.');
            return string.IsNullOrEmpty(clean) ? fallback : clean;
        }

        private string NormalizeUrl(string url)
        {
            if (url.Contains("douyin.com") && url.Contains("modal_id="))
            {
                var m = Regex.Match(url, @"modal_id=(\d+)");
                if (m.Success)
                    return $"https://www.douyin.com/video/{m.Groups[1].Value}";
            }
            return url;
        }

        private string? _activeJobTab = null;

        private void BtnStopTab_Click(object sender, RoutedEventArgs e)
        {
            if (BtnStopTab.ContextMenu != null)
            {
                BtnStopTab.ContextMenu.PlacementTarget = BtnStopTab;
                BtnStopTab.ContextMenu.Placement = System.Windows.Controls.Primitives.PlacementMode.Bottom;
                BtnStopTab.ContextMenu.IsOpen = true;
            }
        }

        private void BtnStopPlatformMenu_Click(object sender, RoutedEventArgs e)
        {
            if (sender is not MenuItem mi || mi.Tag is not string tag) return;
            string targetTab = tag == "current" ? _currentTab : tag;
            StopPlatform(targetTab);
        }

        private void StopPlatform(string tab)
        {
            _stopByTab[tab] = true;
            if (string.Equals(_activeJobTab, tab, StringComparison.OrdinalIgnoreCase))
                _channelBatchTcs?.TrySetResult(false);

            if (_activeProcsByTab.TryGetValue(tab, out var list))
            {
                lock (list)
                {
                    foreach (var p in list)
                    {
                        try { if (!p.HasExited) p.Kill(true); } catch { }
                    }
                    list.Clear();
                }
            }
            AppendLog($"⏹ Đã dừng riêng nền tảng [{tab}] (Hàng chờ tải vẫn được giữ nguyên).");
            TxtProgressStatus.Text = $"⏹ Đã dừng [{tab}] — Hàng chờ vẫn giữ nguyên";
        }

        private static string GetPlatformDisplayName(string tab) => tab switch
        {
            "tiktok" => "TikTok",
            "youtube" => "YouTube",
            "douyin" => "Douyin",
            "xiaohongshu" => "Xiaohongshu",
            "bilibili" => "Bilibili",
            "gallery" => "Instagram",
            "haokan" => "Haokan",
            "xigua" => "Toutiao",
            "kuaishou" => "Kuaishou",
            "weibo" => "Weibo",
            _ => "Tổng hợp"
        };

        private void UpdateRetryButtonUI()
        {
            Dispatcher.Invoke(() =>
            {
                bool hasFail = _hasFailedByTab.TryGetValue(_currentTab, out bool f) && f && _lastJobByTab.ContainsKey(_currentTab);
                BtnRetryTab.Visibility = hasFail ? Visibility.Visible : Visibility.Collapsed;
                if (hasFail)
                    BtnRetryTab.Content = $"🔄 Tải lại {GetPlatformDisplayName(_currentTab)}";
            });
        }

        private void MarkTabFailed(string tab)
        {
            _hasFailedByTab[tab] = true;
            UpdateRetryButtonUI();
        }

        private void ClearTabFailed(string tab)
        {
            _hasFailedByTab[tab] = false;
            UpdateRetryButtonUI();
        }

        private void BtnRetryTab_Click(object sender, RoutedEventArgs e)
        {
            if (!EnsureLicensed()) return;
            if (_lastJobByTab.TryGetValue(_currentTab, out var lastJob))
            {
                _stopByTab[_currentTab] = false;
                ClearTabFailed(_currentTab);
                AppendLog($"🔄 [{_currentTab}] Đang tải lại: {lastJob.Url}");
                EnqueueJobs(new[] { lastJob with { Id = Guid.NewGuid() } });
            }
            else
            {
                AppendLog($"ℹ️ [{_currentTab}] Chưa có tác vụ lỗi nào để tải lại.");
            }
        }

        private void EnqueueJobs(System.Collections.Generic.IEnumerable<DownloadJob> jobs)
        {
            int added = 0;
            var addedList = new System.Collections.Generic.List<DownloadJob>();
            foreach (var job in jobs)
            {
                _queueJobsById[job.Id] = job;
                _jobQueue.Enqueue(job);
                addedList.Add(job);
                added++;
            }
            if (added == 0) return;

            Dispatcher.Invoke(() =>
            {
                foreach (var j in addedList)
                {
                    _queueDisplay.Add(new QueueDisplayItem
                    {
                        Id = j.Id,
                        Url = j.Url,
                        PlatformBadge = $"[{j.Tab}] " + (j.IsBatch ? "(Kênh / Hàng loạt)" : "(Video đang xem)"),
                        StatusText = "⏳ Đang chờ",
                        StatusColor = new SolidColorBrush((Color)ColorConverter.ConvertFromString("#FBBF24")),
                        CanRemove = Visibility.Visible
                    });
                }
                RefreshQueueHeader();
            });

            bool shouldStart = false;
            lock (_queueLock)
            {
                if (!_isQueueRunning)
                {
                    _isQueueRunning = true;
                    shouldStart = true;
                }
            }

            if (!shouldStart)
            {
                AppendLog($"📥 [Hàng đợi] Đã thêm {added} tác vụ vào hàng chờ (Tổng chờ: {_queueDisplay.Count} mục).");
            }
            else
            {
                _ = ProcessQueueAsync();
            }
        }

        private async Task ProcessQueueAsync()
        {
            try
            {
                while (_jobQueue.TryDequeue(out var job))
                {
                    if (_stopByTab.TryGetValue(job.Tab, out bool stopped) && stopped)
                    {
                        Dispatcher.Invoke(() =>
                        {
                            var d = System.Linq.Enumerable.FirstOrDefault(_queueDisplay, x => x.Id == job.Id);
                            if (d != null) _queueDisplay.Remove(d);
                            RefreshQueueHeader();
                        });
                        continue;
                    }

                    _activeJobId = job.Id;
                    _activeJobTab = job.Tab;
                    Dispatcher.Invoke(() =>
                    {
                        var d = System.Linq.Enumerable.FirstOrDefault(_queueDisplay, x => x.Id == job.Id);
                        if (d != null)
                        {
                            int idx = _queueDisplay.IndexOf(d);
                            _queueDisplay[idx] = new QueueDisplayItem
                            {
                                Id = d.Id,
                                Url = d.Url,
                                PlatformBadge = d.PlatformBadge,
                                StatusText = "▶ Đang tải",
                                StatusColor = new SolidColorBrush((Color)ColorConverter.ConvertFromString("#059669")),
                                CanRemove = Visibility.Collapsed,
                                CanRetry = Visibility.Collapsed,
                                ProgressVisibility = Visibility.Visible,
                                ProgressPercent = 0,
                                ProgressText = "0%"
                            };
                        }
                        RefreshQueueHeader();
                    });

                    await ExecuteDownloadJobAsync(job);

                    bool wasStopped = _stopByTab.TryGetValue(job.Tab, out bool stFlag) && stFlag;
                    bool hasErr = _hasFailedByTab.TryGetValue(job.Tab, out bool errFlag) && errFlag;
                    _activeJobId = null;
                    _activeJobTab = null;
                    Dispatcher.Invoke(() =>
                    {
                        var d = System.Linq.Enumerable.FirstOrDefault(_queueDisplay, x => x.Id == job.Id);
                        if (d != null)
                        {
                            if (wasStopped || hasErr)
                            {
                                int idx = _queueDisplay.IndexOf(d);
                                _queueDisplay[idx] = new QueueDisplayItem
                                {
                                    Id = d.Id,
                                    Url = d.Url,
                                    PlatformBadge = d.PlatformBadge,
                                    StatusText = wasStopped ? "⏹ Đã dừng (Bấm Tiếp tục / Tải lại)" : "❌ Lỗi tải (Bấm Tải lại)",
                                    StatusColor = new SolidColorBrush((Color)ColorConverter.ConvertFromString(wasStopped ? "#D97706" : "#E11D48")),
                                    CanRemove = Visibility.Visible,
                                    CanRetry = Visibility.Visible
                                };
                            }
                            else
                            {
                                _queueDisplay.Remove(d);
                                _queueJobsById.TryRemove(job.Id, out _);
                            }
                        }
                        RefreshQueueHeader();
                    });
                }
            }
            finally
            {
                _activeJobId = null;
                lock (_queueLock) { _isQueueRunning = false; }
            }
        }

        private int GetThreadCount()
        {
            string raw = Dispatcher.Invoke(() => TxtThreads.Text.Trim());
            return int.TryParse(raw, out int n) ? Math.Clamp(n, 1, 10) : 2;
        }

        private async void BtnDownloadCurrent_Click(object sender, RoutedEventArgs e)
        {
            if (!EnsureLicensed()) return;
            if (!EnsureSaveRootSelected()) return;
            string url = await ResolveActiveUrlAsync(TxtUrl.Text.Trim(), _currentTab);
            if (string.IsNullOrEmpty(url)) return;
            string tab = _currentTab;
            _stopByTab[tab] = false;
            string mode = ((ComboBoxItem)CmbMode.SelectedItem)?.Tag?.ToString() ?? "single";
            string engine = ((ComboBoxItem)CmbEngine.SelectedItem)?.Tag?.ToString() ?? "yt-dlp";
            EnqueueJobs(new[] { new DownloadJob(Guid.NewGuid(), url, tab, false, false, mode, engine) });
        }

        private async Task<string> ResolveActiveUrlAsync(string currentText, string tab)
        {
            if (tab == "tiktok" && TikTokWebView.CoreWebView2 != null &&
                currentText.Contains("tiktok.com", StringComparison.OrdinalIgnoreCase) &&
                !currentText.Contains("/video/", StringComparison.OrdinalIgnoreCase) &&
                !currentText.Contains("/@", StringComparison.OrdinalIgnoreCase))
            {
                try
                {
                    await TikTokWebView.CoreWebView2.ExecuteScriptAsync(TIKTOK_ACTIVE_TRACKER_JS);
                    string res = await TikTokWebView.CoreWebView2.ExecuteScriptAsync("window.__getActiveTikTokUrl ? window.__getActiveTikTokUrl() : ''");
                    string detected = res.Trim('"');
                    if (!string.IsNullOrEmpty(detected) && detected.Contains("/video/"))
                    {
                        Dispatcher.Invoke(() => TxtUrl.Text = detected);
                        return detected;
                    }
                }
                catch { }
            }
            if (tab == "xigua" && TikTokWebView.CoreWebView2 != null &&
                (currentText.Contains("toutiao.com", StringComparison.OrdinalIgnoreCase) || currentText.Contains("ixigua.com", StringComparison.OrdinalIgnoreCase)) &&
                !Regex.IsMatch(currentText, @"/(?:dx|video)/\d{15,22}|ixigua\.com/\d{15,22}") &&
                !currentText.Contains("/home/", StringComparison.OrdinalIgnoreCase) &&
                !currentText.Contains("/c/user/", StringComparison.OrdinalIgnoreCase) &&
                !currentText.Contains("/dx/user/", StringComparison.OrdinalIgnoreCase) &&
                !currentText.Contains("/user/", StringComparison.OrdinalIgnoreCase) &&
                !currentText.Contains("/space/", StringComparison.OrdinalIgnoreCase))
            {
                try
                {
                    await TikTokWebView.CoreWebView2.ExecuteScriptAsync(XIGUA_ACTIVE_TRACKER_JS);
                    string res = await TikTokWebView.CoreWebView2.ExecuteScriptAsync("window.__getActiveXiguaUrl ? window.__getActiveXiguaUrl() : ''");
                    string detected = res.Trim('"');
                    if (!string.IsNullOrEmpty(detected) && Regex.IsMatch(detected, @"\d{15,22}"))
                    {
                        Dispatcher.Invoke(() => TxtUrl.Text = detected);
                        return detected;
                    }
                }
                catch { }
            }
            if (tab == "xiaohongshu" && TikTokWebView.CoreWebView2 != null &&
                (currentText.Contains("xiaohongshu.com", StringComparison.OrdinalIgnoreCase) || currentText.Contains("rednote.com", StringComparison.OrdinalIgnoreCase)) &&
                !Regex.IsMatch(currentText, @"/(?:explore|discovery/item|item)/[a-fA-Z0-9]{24}") &&
                !currentText.Contains("/user/profile/", StringComparison.OrdinalIgnoreCase) &&
                !currentText.Contains("/board/", StringComparison.OrdinalIgnoreCase) &&
                !currentText.Contains("/search_result", StringComparison.OrdinalIgnoreCase))
            {
                try
                {
                    await TikTokWebView.CoreWebView2.ExecuteScriptAsync(XHS_ACTIVE_TRACKER_JS);
                    string res = await TikTokWebView.CoreWebView2.ExecuteScriptAsync("window.__getActiveXhsUrl ? window.__getActiveXhsUrl() : ''");
                    string detected = res.Trim('"');
                    if (!string.IsNullOrEmpty(detected) && Regex.IsMatch(detected, @"[a-fA-Z0-9]{24}"))
                    {
                        Dispatcher.Invoke(() => TxtUrl.Text = detected);
                        return detected;
                    }
                }
                catch { }
            }
            if (tab == "kuaishou" && TikTokWebView.CoreWebView2 != null &&
                currentText.Contains("kuaishou.com", StringComparison.OrdinalIgnoreCase) &&
                !Regex.IsMatch(currentText, @"/(?:short-video|fw/photo)/[a-zA-Z0-9_-]+") &&
                !currentText.Contains("/profile/", StringComparison.OrdinalIgnoreCase))
            {
                try
                {
                    await TikTokWebView.CoreWebView2.ExecuteScriptAsync(KUAISHOU_ACTIVE_TRACKER_JS);
                    string res = await TikTokWebView.CoreWebView2.ExecuteScriptAsync("window.__getActiveKuaishouUrl ? window.__getActiveKuaishouUrl() : ''");
                    string detected = res.Trim('"');
                    if (!string.IsNullOrEmpty(detected) && Regex.IsMatch(detected, @"/(?:short-video|fw/photo)/[a-zA-Z0-9_-]+"))
                    {
                        Dispatcher.Invoke(() => TxtUrl.Text = detected);
                        return detected;
                    }
                }
                catch { }
            }
            return currentText;
        }

        private async Task ExecuteDownloadJobAsync(DownloadJob job)
        {
            _lastJobByTab[job.Tab] = job;
            ClearTabFailed(job.Tab);
            if (job.IsBatch)
            {
                await ExecuteBatchSingleUrlAsync(job.Url, job.Tab, job.IsMultiBox, job.SelectedMode, job.SelectedEngine);
                return;
            }

            string url = job.Url;
            string tab = job.Tab;
            _stopByTab[tab] = false;

            if (tab == "douyin" && TikTokWebView.CoreWebView2 != null)
            {
                if (url.Contains("douyin.com/user/"))
                {
                    AppendLog("🚀 [douyin] Đang quét toàn bộ video kênh bằng phiên đã đăng nhập trên trình duyệt...");
                    await NavigateAndRunChannelScriptAsync(url, DOUYIN_BATCH_JS);
                    return;
                }
                var mId = Regex.Match(NormalizeUrl(url), @"/video/(\d+)");
                if (mId.Success)
                {
                    string awemeId = mId.Groups[1].Value;
                    AppendLog($"🔍 [douyin] Đang lấy luồng MP4 video lẻ {awemeId}...");
                    string js = $@"(async () => {{
                        let found = '';
                        try {{
                            const r = await fetch('https://www.douyin.com/aweme/v1/web/aweme/detail/?aweme_id={awemeId}&device_platform=webapp&aid=6383&channel=channel_pc_web', {{ headers: {{ 'accept': 'application/json, text/plain, */*' }}, credentials: 'include' }});
                            const d = await r.json();
                            const u = d?.aweme_detail?.video?.play_addr?.url_list?.[0];
                            if (u) found = u.replace('http://', 'https://');
                        }} catch (e) {{}}
                        window.chrome.webview.postMessage(JSON.stringify({{ type: 'douyin_single', id: '{awemeId}', url: found }}));
                    }})();";
                    await TikTokWebView.CoreWebView2.ExecuteScriptAsync(js);
                    return;
                }
            }

            if (tab == "xiaohongshu" && TikTokWebView.CoreWebView2 != null)
            {
                var mXhs = Regex.Match(url, @"/(?:explore|discovery/item|item|user/profile/[a-zA-Z0-9]+)/([a-fA-Z0-9]{24})");
                if (!mXhs.Success && (url.Contains("/user/profile/") || url.Contains("/board/") || url.Contains("/search_result")))
                {
                    AppendLog("🚀 [xiaohongshu] Đang quét toàn bộ video của kênh/trang theo chuẩn XHS-Downloader...");
                    await NavigateAndRunChannelScriptAsync(url, XHS_CHANNEL_JS);
                    return;
                }
                if (mXhs.Success)
                {
                    string noteId = mXhs.Groups[1].Value;
                    AppendLog($"🔍 [xiaohongshu] Đang lấy luồng MP4 bài viết {noteId}...");
                    string js = $@"(async () => {{
                        let found = '';
                        const pickVideoFromNote = (note) => {{
                            if (!note) return '';
                            const key = note.video?.consumer?.originVideoKey;
                            if (key) return 'https://sns-video-bd.xhscdn.com/' + key.replace(/\\u002F/g, '/').replace(/^\/+/, '');
                            const streams = Object.values(note.video?.media?.stream || {{}}).flat().filter(Boolean);
                            if (streams.length > 0) {{
                                streams.sort((a, b) => (b.height || 0) - (a.height || 0));
                                const best = streams[0];
                                const u = best.backupUrls?.[0] || best.masterUrl || '';
                                if (u) return u.replace('http://', 'https://');
                            }}
                            return '';
                        }};
                        const extractFromHtml = (h) => {{
                            const mKey = h.match(/""originVideoKey""\s*:\s*""([^""]+)""/);
                            if (mKey) return 'https://sns-video-bd.xhscdn.com/' + mKey[1].replace(/\\u002F/g, '/').replace(/^\/+/, '');
                            const mMaster = h.match(/""masterUrl""\s*:\s*""([^""]+)""/);
                            if (mMaster) return mMaster[1].replace(/\\u002F/g, '/').replace('http://', 'https://');
                            const mUrl = h.match(/https?:\/\/sns-video[^\s""'<>\\]+\.mp4[^\s""'<>\\]*/);
                            if (mUrl) return mUrl[0].replace(/\\u002F/g, '/');
                            return '';
                        }};
                        try {{
                            const st = window.__INITIAL_STATE__;
                            const note = st?.noteData?.data?.noteData
                                || st?.note?.noteDetailMap?.['{noteId}']?.note
                                || Object.values(st?.note?.noteDetailMap || {{}}).pop()?.note;
                            found = pickVideoFromNote(note);
                            if (!found) {{
                                const v = document.querySelector('video');
                                const s = v ? (v.currentSrc || v.src) : '';
                                if (s && s.startsWith('http') && !s.startsWith('blob:')) found = s;
                            }}
                            if (!found) found = extractFromHtml(document.documentElement.innerHTML);
                            if (!found) {{
                                const r = await fetch(location.href, {{ credentials: 'include' }});
                                found = extractFromHtml(await r.text());
                            }}
                        }} catch (e) {{}}
                        window.chrome.webview.postMessage(JSON.stringify({{ type: 'xhs_single', id: '{noteId}', url: found }}));
                    }})();";
                    await TikTokWebView.CoreWebView2.ExecuteScriptAsync(js);
                    return;
                }
            }

            if (tab == "bilibili" && TikTokWebView.CoreWebView2 != null)
            {
                if (url.Contains("space.bilibili.com/"))
                {
                    AppendLog("🚀 [bilibili] Đang quét toàn bộ video của kênh trên Bilibili...");
                    await NavigateAndRunChannelScriptAsync(url, BILI_CHANNEL_JS);
                    return;
                }
                var mBili = Regex.Match(url, @"/(?:en/)?video/(BV[a-zA-Z0-9]+)");
                if (mBili.Success)
                {
                    string bvid = mBili.Groups[1].Value;
                    AppendLog($"🔍 [bilibili] Đang chuẩn bị tải video {bvid}...");
                    await TikTokWebView.CoreWebView2.ExecuteScriptAsync(BuildBiliSingleJs(bvid));
                    return;
                }
            }

            if (tab == "gallery" && TikTokWebView.CoreWebView2 != null && url.Contains("instagram.com/"))
            {
                if (!Regex.IsMatch(url, @"/(?:reel|p|tv|stories|explore)/", RegexOptions.IgnoreCase))
                {
                    AppendLog("🚀 [instagram] Đang quét toàn bộ Reel/Bài viết của kênh trên trình duyệt...");
                    await NavigateAndRunChannelScriptAsync(url, IG_CHANNEL_JS);
                    return;
                }
            }

            if (tab == "haokan" && TikTokWebView.CoreWebView2 != null)
            {
                if (url.Contains("haokan.baidu.com/author/"))
                {
                    AppendLog("🚀 [haokan] Đang quét toàn bộ video của kênh trên trình duyệt...");
                    await NavigateAndRunChannelScriptAsync(url, HAOKAN_CHANNEL_JS);
                    return;
                }
                var mHk = Regex.Match(url, @"[?&]vid=(\d+)");
                if (mHk.Success)
                {
                    string vid = mHk.Groups[1].Value;
                    AppendLog($"🔍 [haokan] Đang lấy luồng MP4 video {vid}...");
                    await TikTokWebView.CoreWebView2.ExecuteScriptAsync(BuildHaokanSingleJs(vid));
                    return;
                }
            }

            if (tab == "xigua" && (BgWebView.CoreWebView2 != null || TikTokWebView.CoreWebView2 != null))
            {
                if (url.Contains("toutiao.com/c/user/", StringComparison.OrdinalIgnoreCase) || url.Contains("ixigua.com/home/", StringComparison.OrdinalIgnoreCase) || url.Contains("ixigua.com/c/user/", StringComparison.OrdinalIgnoreCase) || url.Contains("ixigua.com/dx/user/", StringComparison.OrdinalIgnoreCase) || url.Contains("ixigua.com/user/", StringComparison.OrdinalIgnoreCase) || url.Contains("ixigua.com/space/", StringComparison.OrdinalIgnoreCase))
                {
                    string chUrl = url;
                    if (chUrl.Contains("toutiao.com/c/user/", StringComparison.OrdinalIgnoreCase) && !chUrl.Contains("tab=video", StringComparison.OrdinalIgnoreCase))
                        chUrl = chUrl.Split('?')[0].TrimEnd('/') + "/?tab=video";
                    AppendLog("🚀 [xigua] Đang quét & tải ngầm toàn bộ video của kênh...");
                    await NavigateAndRunBgChannelScriptAsync(chUrl, XIGUA_CHANNEL_JS);
                    return;
                }
                string curXgSrc = "";
                bool isMainOnSameVideo = false;
                var mXg = Regex.Match(url, @"/(?:dx|video)/(\d{15,22})|ixigua\.com/(\d{15,22})");
                string xid = mXg.Groups[1].Success ? mXg.Groups[1].Value : (mXg.Groups[2].Success ? mXg.Groups[2].Value : "xigua_" + DateTimeOffset.UtcNow.ToUnixTimeSeconds());
                Dispatcher.Invoke(() =>
                {
                    curXgSrc = TikTokWebView.CoreWebView2?.Source ?? "";
                    isMainOnSameVideo = _currentTab == "xigua" && mXg.Success && curXgSrc.Contains(xid);
                });
                var targetWv = isMainOnSameVideo
                    ? (TikTokWebView.CoreWebView2 ?? BgWebView.CoreWebView2)
                    : (BgWebView.CoreWebView2 ?? TikTokWebView.CoreWebView2);
                if (!isMainOnSameVideo && mXg.Success && targetWv != null)
                {
                    _bgCapturedMedia = "";
                    string navTarget = url.Contains("toutiao.com") || url.Contains("/dx/") || url.Contains("/video/") ? url : $"https://www.toutiao.com/video/{xid}/";
                    Dispatcher.Invoke(() => targetWv.Navigate(navTarget));
                    for (int w = 0; w < 12; w++)
                    {
                        await Task.Delay(500);
                        if (!string.IsNullOrEmpty(_bgCapturedMedia)) break;
                    }
                }
                string jsXg = $@"(() => {{
                    const videos = Array.from(document.querySelectorAll('video')).filter(v => {{
                        const s = v.currentSrc || v.src || '';
                        return !s.includes('bytednsdoc') && !s.includes('earth_v');
                    }});
                    const midY = window.innerHeight / 2;
                    let best = null, bestD = Infinity;
                    for (const v of videos) {{
                        const r = v.getBoundingClientRect();
                        if (r.width < 80 || r.height < 80) continue;
                        const d = Math.abs((r.top + r.bottom) / 2 - midY) - (v.paused ? 0 : 400);
                        if (d < bestD) {{ bestD = d; best = v; }}
                    }}
                    const v = best || videos[0];
                    const s = v ? (v.currentSrc || v.src) : '';
                    let u = (s && s.startsWith('http') && !s.startsWith('blob:')) ? s : '';
                    window.chrome.webview.postMessage(JSON.stringify({{ type: 'xigua_single', id: '{xid}', url: u, pageUrl: '{url.Replace("'", "\\'")}' }}));
                }})();";
                if (targetWv != null)
                    await targetWv.ExecuteScriptAsync(jsXg);
                return;
            }

            if (tab == "kuaishou" && TikTokWebView.CoreWebView2 != null)
            {
                if (url.Contains("kuaishou.com/profile/"))
                {
                    AppendLog("🚀 [kuaishou] Đang quét toàn bộ video của kênh trên trình duyệt...");
                    await NavigateAndRunChannelScriptAsync(url, KUAISHOU_CHANNEL_JS);
                    return;
                }
                AppendLog("🔍 [kuaishou] Đang lấy video đang xem...");
                await TikTokWebView.CoreWebView2.ExecuteScriptAsync(BuildKuaishouSingleJs(url));
                return;
            }

            if (tab == "weibo")
            {
                if ((url.Contains("weibo.com/u/") || url.Contains("m.weibo.cn/u/")) && !url.Contains("/tv/") && TikTokWebView.CoreWebView2 != null)
                {
                    AppendLog("🚀 [weibo] Đang quét toàn bộ video của kênh trên trình duyệt...");
                    await NavigateAndRunChannelScriptAsync(url, WEIBO_CHANNEL_JS);
                    return;
                }
                string currentSrc = "";
                Dispatcher.Invoke(() => { currentSrc = TikTokWebView.CoreWebView2?.Source ?? ""; });
                bool isDirectPastedWeibo = !string.IsNullOrEmpty(url) && !string.Equals(url.TrimEnd('/'), currentSrc.TrimEnd('/'), StringComparison.OrdinalIgnoreCase);
                if (isDirectPastedWeibo || TikTokWebView.CoreWebView2 == null)
                {
                    await RunDownloadAsync(NormalizeUrl(url), "weibo");
                    return;
                }
                string wbId = "wb_" + DateTimeOffset.UtcNow.ToUnixTimeSeconds();
                string jsWb = $@"(() => {{
                    let found = '';
                    const v = document.querySelector('video');
                    const s = v ? (v.currentSrc || v.src) : '';
                    if (s && s.startsWith('http') && !s.startsWith('blob:')) found = s;
                    if (!found) {{
                        const m = document.documentElement.innerHTML.match(/https?:\/\/[^\s""'<>\\]+?(?:weibocdn|sinaimg)[^\s""'<>\\]*?\.mp4[^\s""'<>\\]*/);
                        if (m) found = m[0].replace(/&amp;/g, '&').replace(/\\u002F/g, '/').replace(/\\\//g, '/');
                    }}
                    window.chrome.webview.postMessage(JSON.stringify({{ type: 'weibo_single', id: '{wbId}', url: found, pageUrl: window.location.href }}));
                }})();";
                await TikTokWebView.CoreWebView2.ExecuteScriptAsync(jsWb);
                return;
            }

            await RunDownloadAsync(NormalizeUrl(url), tab);
        }

        private async Task DownloadDirectStreamAsync(string streamUrl, string pageUrl, string customDir = "", string prefix = "douyin", int idx = 1, int total = 1, string chLabel = "")
        {
            string targetDir = string.IsNullOrEmpty(customDir) ? GetTargetDir() : customDir;
            Directory.CreateDirectory(targetDir);
            var m = Regex.Match(pageUrl, @"([a-zA-Z0-9]{15,24})");
            string vidId = m.Success ? m.Groups[1].Value : DateTimeOffset.UtcNow.ToUnixTimeSeconds().ToString();
            string outFile = Path.Combine(targetDir, $"{prefix}_{vidId}.mp4");
            string scope = string.IsNullOrEmpty(chLabel) ? $"[{prefix}]" : $"[{prefix}] Kênh {chLabel} (Đã quét {total} video)";

            if (File.Exists(outFile) && new FileInfo(outFile).Length > 10240)
            {
                if (total <= 1) AppendLog($"⏭ Đã có sẵn: {outFile}");
                Dispatcher.Invoke(() => { PbDownload.Value = total > 0 ? (idx * 100.0 / total) : 100; TxtProgressStatus.Text = $"{scope} | Video {idx}/{total}: 100% (Đã có) | Lưu: {targetDir}"; });
                return;
            }

            if (total <= 1) AppendLog($"🚀 [{prefix}] Đang tải video 1/1 -> {outFile}");

            try
            {
                using var http = new System.Net.Http.HttpClient { Timeout = prefix == "haokan" ? TimeSpan.FromMinutes(10) : TimeSpan.FromSeconds(45) };
                http.DefaultRequestHeaders.Add("User-Agent", "Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/124.0.0.0 Safari/537.36");
                string referer = (prefix == "xhs" || streamUrl.Contains("xhscdn"))
                    ? "https://www.xiaohongshu.com/"
                    : (prefix == "haokan" || streamUrl.Contains("bdstatic.com"))
                        ? "https://haokan.baidu.com/"
                        : (prefix == "kuaishou" || streamUrl.Contains("kuaishou") || streamUrl.Contains("kwimgs") || streamUrl.Contains("kwaicdn"))
                            ? "https://www.kuaishou.com/"
                            : (prefix == "xigua" || streamUrl.Contains("zjcdn") || streamUrl.Contains("ixigua") || streamUrl.Contains("toutiaovod"))
                            ? "https://www.toutiao.com/"
                                : (prefix == "weibo" || streamUrl.Contains("weibocdn") || streamUrl.Contains("sinaimg"))
                                    ? "https://weibo.com/"
                                    : "https://www.douyin.com/";
                http.DefaultRequestHeaders.Add("Referer", referer);
                using var resp = await http.GetAsync(streamUrl, System.Net.Http.HttpCompletionOption.ResponseHeadersRead);
                resp.EnsureSuccessStatusCode();

                long? totalBytes = resp.Content.Headers.ContentLength;
                using var stream = await resp.Content.ReadAsStreamAsync();
                using var fs = new FileStream(outFile, FileMode.Create, FileAccess.Write, FileShare.None, 262144, true);
                byte[] buf = new byte[262144];
                int read;
                long downloaded = 0;
                var sw = Stopwatch.StartNew();
                long lastUiMs = 0;

                string stopKey = prefix == "xhs" ? "xiaohongshu" : prefix;
                while ((read = await stream.ReadAsync(buf, 0, buf.Length)) > 0)
                {
                    if (_stopByTab.TryGetValue(stopKey, out bool stopped) && stopped) return;
                    await fs.WriteAsync(buf, 0, read);
                    downloaded += read;
                    long nowMs = sw.ElapsedMilliseconds;
                    if (nowMs - lastUiMs >= 250)
                    {
                        lastUiMs = nowMs;
                        double sec = Math.Max(0.1, nowMs / 1000.0);
                        double mbps = downloaded / 1024.0 / 1024.0 / sec;
                        string spd = mbps >= 1.0 ? $"{mbps:F2} MB/s" : $"{(mbps * 1024):F0} KB/s";
                        double pct = totalBytes is > 0 ? Math.Min(100.0, downloaded * 100.0 / totalBytes.Value) : 0;
                        string pctStr = totalBytes is > 0 ? $"{pct:F1}%" : $"{downloaded / 1024.0 / 1024.0:F1} MB";
                        Dispatcher.Invoke(() =>
                        {
                            if (totalBytes is > 0) PbDownload.Value = pct;
                            TxtProgressStatus.Text = $"{scope} | Đang tải video thứ {idx}/{total}: {pctStr} | Tốc độ: {spd} | Lưu: {targetDir}";
                        });
                    }
                }

                long finalBytes = new FileInfo(outFile).Length;
                ClearTabFailed(prefix == "xhs" ? "xiaohongshu" : prefix);
                Dispatcher.Invoke(() => { PbDownload.Value = 100; TxtProgressStatus.Text = $"{scope} | Xong video {idx}/{total} (100%) | Lưu: {targetDir}"; });
                if (total <= 1) AppendLog($"✅ [{prefix}] Hoàn tất: {outFile} ({finalBytes / 1024 / 1024.0:F2} MB)");
            }
            catch (Exception ex)
            {
                MarkTabFailed(prefix == "xhs" ? "xiaohongshu" : prefix);
                Dispatcher.Invoke(() => { TxtProgressStatus.Text = $"❌ {scope} Lỗi video {idx}/{total}: {ex.Message}"; });
                AppendLog($"❌ [{prefix}] Lỗi video {idx}/{total}: {ex.Message}");
            }
        }

        private string FindFfmpegPath()
        {
            string localFfmpeg = Path.Combine(AppContext.BaseDirectory, "ffmpeg.exe");
            if (File.Exists(localFfmpeg)) return localFfmpeg;
            string coApp = @"C:\Program Files\DownloadHelper CoApp\ffmpeg.exe";
            if (File.Exists(coApp)) return coApp;
            return "ffmpeg";
        }

        private async Task DownloadBilibiliDashAsync(string videoUrl, string audioUrl, string bvid, string customDir = "")
        {
            string targetDir = string.IsNullOrEmpty(customDir) ? GetTargetDir() : customDir;
            Directory.CreateDirectory(targetDir);
            string outFile = Path.Combine(targetDir, $"bili_{bvid}.mp4");
            if (File.Exists(outFile) && new FileInfo(outFile).Length > 10240)
            {
                AppendLog($"⏭ Đã có sẵn: {outFile}");
                return;
            }

            string uid = Guid.NewGuid().ToString("N").Substring(0, 8);
            string vTemp = Path.Combine(Path.GetTempPath(), $"bili_{bvid}_{uid}_v.m4s");
            string aTemp = Path.Combine(Path.GetTempPath(), $"bili_{bvid}_{uid}_a.m4s");

            try
            {
                Dispatcher.Invoke(() => { PbDownload.Value = 15; TxtProgressStatus.Text = $"⏳ [bilibili] Đang tải video {bvid}..."; });
                AppendLog($"🚀 [bilibili] Đang tải video {bvid} -> {outFile}");

                using var http = new System.Net.Http.HttpClient { Timeout = TimeSpan.FromSeconds(120) };
                http.DefaultRequestHeaders.Add("User-Agent", "Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/124.0.0.0 Safari/537.36");
                http.DefaultRequestHeaders.Add("Referer", "https://www.bilibili.com/");

                async Task DownloadPart(string partUrl, string dest)
                {
                    long start = 0;
                    const long chunk = 2 * 1024 * 1024; // 2MB bounded Range (required by Bilibili Akamai CDN)
                    long? totalLen = null;
                    using var fs = new FileStream(dest, FileMode.Create, FileAccess.Write, FileShare.None, 81920, true);
                    while (totalLen == null || start < totalLen.Value)
                    {
                        long end = totalLen == null ? (start + chunk - 1) : Math.Min(start + chunk - 1, totalLen.Value - 1);
                        using var req = new System.Net.Http.HttpRequestMessage(System.Net.Http.HttpMethod.Get, partUrl);
                        req.Headers.Range = new System.Net.Http.Headers.RangeHeaderValue(start, end);
                        using var resp = await http.SendAsync(req, System.Net.Http.HttpCompletionOption.ResponseHeadersRead);
                        resp.EnsureSuccessStatusCode();
                        if (resp.Content.Headers.ContentRange?.Length is long len)
                            totalLen = len;
                        else if (resp.StatusCode == System.Net.HttpStatusCode.OK && resp.Content.Headers.ContentLength is long fullLen)
                            totalLen = fullLen;

                        using var s = await resp.Content.ReadAsStreamAsync();
                        byte[] buf = new byte[81920];
                        int read;
                        long written = 0;
                        while ((read = await s.ReadAsync(buf, 0, buf.Length)) > 0)
                        {
                            await fs.WriteAsync(buf, 0, read);
                            written += read;
                        }
                        if (written == 0) break;
                        start += written;
                        if (resp.StatusCode == System.Net.HttpStatusCode.OK) break;
                    }
                }

                if (string.IsNullOrEmpty(audioUrl))
                {
                    await DownloadPart(videoUrl, outFile);
                }
                else
                {
                    await Task.WhenAll(DownloadPart(videoUrl, vTemp), DownloadPart(audioUrl, aTemp));
                    Dispatcher.Invoke(() => { PbDownload.Value = 75; TxtProgressStatus.Text = $"🔧 [bilibili] Đang xử lý hoàn tất video {bvid}..."; });

                    string ffmpeg = FindFfmpegPath();
                    var psi = new ProcessStartInfo
                    {
                        FileName = ffmpeg,
                        Arguments = $"-y -i \"{vTemp}\" -i \"{aTemp}\" -c copy -movflags +faststart \"{outFile}\"",
                        UseShellExecute = false,
                        RedirectStandardError = true,
                        RedirectStandardOutput = true,
                        CreateNoWindow = true
                    };
                    using var proc = Process.Start(psi);
                    if (proc != null)
                    {
                        var list = _activeProcsByTab.GetOrAdd("bilibili", _ => new System.Collections.Generic.List<Process>());
                        lock (list) list.Add(proc);
                        string err = await proc.StandardError.ReadToEndAsync();
                        await proc.WaitForExitAsync();
                        lock (list) list.Remove(proc);
                        if (proc.ExitCode != 0 || !File.Exists(outFile))
                        {
                            AppendLog($"❌ [bilibili] Không thể xử lý hoàn tất video {bvid}.");
                            return;
                        }
                    }
                }

                long bytes = new FileInfo(outFile).Length;
                Dispatcher.Invoke(() => { PbDownload.Value = 100; TxtProgressStatus.Text = $"✅ [bilibili] Hoàn thành! Lưu tại: {outFile}"; });
                AppendLog($"✅ Đã tải xong Bilibili: {outFile} ({bytes / 1024 / 1024.0:F2} MB)");
            }
            catch (Exception ex)
            {
                Dispatcher.Invoke(() => { TxtProgressStatus.Text = $"❌ [bilibili] Lỗi tải {bvid}: {ex.Message}"; });
                AppendLog($"❌ [bilibili] Lỗi tải {bvid}: {ex.Message}");
            }
            finally
            {
                try { if (File.Exists(vTemp)) File.Delete(vTemp); } catch { }
                try { if (File.Exists(aTemp)) File.Delete(aTemp); } catch { }
            }
        }

        private string BuildBiliSingleJs(string bvid) => $@"(async () => {{
            let videoUrl = '', audioUrl = '';
            const pickFromPlayinfo = (pi) => {{
                const d = pi?.data || pi;
                if (d?.dash?.video?.length) {{
                    const vids = [...d.dash.video].sort((a, b) => ((b.height || b.id || 0) - (a.height || a.id || 0)) || ((b.bandwidth || 0) - (a.bandwidth || 0)));
                    const v = vids[0];
                    videoUrl = (v.baseUrl || v.base_url || v.backupUrl?.[0] || v.backup_url?.[0] || '').replace('http://', 'https://');
                    if (d.dash.audio?.length) {{
                        const auds = [...d.dash.audio].sort((a, b) => (b.bandwidth || 0) - (a.bandwidth || 0));
                        const a = auds[0];
                        audioUrl = (a.baseUrl || a.base_url || a.backupUrl?.[0] || a.backup_url?.[0] || '').replace('http://', 'https://');
                    }}
                    return Boolean(videoUrl);
                }}
                if (d?.durl?.[0]?.url) {{
                    videoUrl = d.durl[0].url.replace('http://', 'https://');
                    return true;
                }}
                return false;
            }};
            try {{
                const curBv = window.__INITIAL_STATE__?.bvid || window.__INITIAL_STATE__?.videoData?.bvid || '';
                if (curBv === '{bvid}' && window.__playinfo__) {{
                    pickFromPlayinfo(window.__playinfo__);
                }}
                if (!videoUrl) {{
                    const r = await fetch('https://www.bilibili.com/video/{bvid}', {{ credentials: 'include' }});
                    const html = await r.text();
                    const m = html.match(/window\.__playinfo__\s*=\s*(\{{[\s\S]*?\}})\s*<\/script>/);
                    if (m) pickFromPlayinfo(JSON.parse(m[1]));
                }}
                if (!videoUrl) {{
                    const vr = await fetch('https://api.bilibili.com/x/web-interface/view?bvid={bvid}', {{ credentials: 'include' }});
                    const vd = await vr.json();
                    const cid = vd?.data?.cid;
                    if (cid) {{
                        const pr = await fetch('https://api.bilibili.com/x/player/playurl?bvid={bvid}&cid=' + cid + '&qn=80&fnval=16', {{ credentials: 'include' }});
                        pickFromPlayinfo(await pr.json());
                    }}
                }}
            }} catch (e) {{}}
            window.chrome.webview.postMessage(JSON.stringify({{ type: 'bili_single', id: '{bvid}', videoUrl, audioUrl }}));
        }})();";

        private const string BILI_CHANNEL_JS = @"
(async () => {
    const sleep = ms => new Promise(r => setTimeout(r, ms));
    const logCS = (msg) => window.chrome.webview.postMessage(JSON.stringify({ type: 'log', msg }));
    const createUI = (title, body) => {
        let ui = document.getElementById('bili-progress-ui');
        if (!ui) {
            ui = document.createElement('div');
            ui.id = 'bili-progress-ui';
            ui.style = 'position:fixed;top:20px;left:20px;z-index:10000;background:#161823;color:#fff;padding:16px;border-radius:12px;font-family:Segoe UI,sans-serif;min-width:260px;box-shadow:0 8px 24px rgba(0,0,0,0.5);border:2px solid #00aeec;line-height:1.5;';
            document.body.appendChild(ui);
        }
        ui.innerHTML = `<div style='color:#00aeec;font-weight:bold;font-size:15px;margin-bottom:6px;'>📺 ${title}</div><div style='font-size:13px;'>${body}</div>`;
    };

    const bvSet = new Set();
    const mMid = location.pathname.match(/\/(\d+)/);
    const mid = mMid ? mMid[1] : 'bili_channel';
    const nameEl = document.querySelector('#h-name, .h-name, .nickname, .user-name');
    const channelName = (nameEl?.textContent || mid).replace(/[\\/:*?""<>|]/g, '_').trim() || mid;

    const collectPage = () => {
        document.querySelectorAll('a[href*=""/video/BV""]').forEach(a => {
            const m = (a.href || '').match(/\/video\/(BV[a-zA-Z0-9]+)/);
            if (m) bvSet.add(m[1]);
        });
    };

    createUI('Đang quét kênh Bilibili', 'Đang thu thập danh sách BV...');
    let page = 1;
    while (page <= 50) {
        collectPage();
        createUI('Đang quét kênh Bilibili', `Trang ${page}: Đã thấy <b style='color:#00aeec'>${bvSet.size}</b> video`);
        const nextBtn = Array.from(document.querySelectorAll('.be-pager-next:not(.be-pager-disabled), .vui_pagenation--btn-next:not(.vui_button--disabled), button, a'))
            .find(el => {
                const txt = (el.textContent || '').trim();
                const cls = el.className || '';
                const isNext = txt === '下一页' || txt === 'Next' || cls.includes('be-pager-next') || cls.includes('btn-next');
                const disabled = el.disabled || cls.includes('disabled') || el.getAttribute('aria-disabled') === 'true';
                return isNext && !disabled && el.offsetParent !== null;
            });
        if (!nextBtn) break;
        const prevSize = bvSet.size;
        nextBtn.click();
        await sleep(1800);
        collectPage();
        if (bvSet.size === prevSize && page > 1) break;
        page++;
    }

    const bvList = Array.from(bvSet);
    logCS(`🔍 [bilibili] Quét được ${bvList.length} video trên kênh ${channelName}. Đang trích xuất luồng DASH...`);
    const items = [];
    let idx = 0;

    const pickFromPlayinfo = (pi) => {
        const d = pi?.data || pi;
        let videoUrl = '', audioUrl = '';
        if (d?.dash?.video?.length) {
            const vids = [...d.dash.video].sort((a, b) => ((b.height || b.id || 0) - (a.height || a.id || 0)) || ((b.bandwidth || 0) - (a.bandwidth || 0)));
            const v = vids[0];
            videoUrl = (v.baseUrl || v.base_url || v.backupUrl?.[0] || v.backup_url?.[0] || '').replace('http://', 'https://');
            if (d.dash.audio?.length) {
                const auds = [...d.dash.audio].sort((a, b) => (b.bandwidth || 0) - (a.bandwidth || 0));
                const a = auds[0];
                audioUrl = (a.baseUrl || a.base_url || a.backupUrl?.[0] || a.backup_url?.[0] || '').replace('http://', 'https://');
            }
        } else if (d?.durl?.[0]?.url) {
            videoUrl = d.durl[0].url.replace('http://', 'https://');
        }
        return { videoUrl, audioUrl };
    };

    for (const bvid of bvList) {
        idx++;
        createUI('Đang lấy link DASH', `Đang xử lý ${idx}/${bvList.length} (Sẵn sàng ${items.length} video)...`);
        try {
            let res = { videoUrl: '', audioUrl: '' };
            const r = await fetch(`https://www.bilibili.com/video/${bvid}`, { credentials: 'include' });
            const html = await r.text();
            const m = html.match(/window\.__playinfo__\s*=\s*(\{[\s\S]*?\})\s*<\/script>/);
            if (m) res = pickFromPlayinfo(JSON.parse(m[1]));
            if (!res.videoUrl) {
                const vr = await fetch(`https://api.bilibili.com/x/web-interface/view?bvid=${bvid}`, { credentials: 'include' });
                const vd = await vr.json();
                const cid = vd?.data?.cid;
                if (cid) {
                    const pr = await fetch(`https://api.bilibili.com/x/player/playurl?bvid=${bvid}&cid=${cid}&qn=80&fnval=16`, { credentials: 'include' });
                    res = pickFromPlayinfo(await pr.json());
                }
            }
            if (res.videoUrl) items.push({ id: bvid, videoUrl: res.videoUrl, audioUrl: res.audioUrl });
        } catch (e) {}
        await sleep(180);
    }

    createUI('Hoàn tất quét Bilibili', `Đang chuyển <b>${items.length}</b> video sang C# tải & ghép ffmpeg!`);
    window.chrome.webview.postMessage(JSON.stringify({ type: 'bili_channel', channel: channelName, items }));
})();";

        private const string IG_CHANNEL_JS = @"
(async () => {
    const sleep = ms => new Promise(r => setTimeout(r, ms));
    const logCS = (msg) => window.chrome.webview.postMessage(JSON.stringify({ type: 'log', msg }));
    const createUI = (title, body) => {
        let ui = document.getElementById('ig-progress-ui');
        if (!ui) {
            ui = document.createElement('div');
            ui.id = 'ig-progress-ui';
            ui.style = 'position:fixed;top:20px;left:20px;z-index:10000;background:#161823;color:#fff;padding:16px;border-radius:12px;font-family:Segoe UI,sans-serif;min-width:260px;box-shadow:0 8px 24px rgba(0,0,0,0.5);border:2px solid #e1306c;line-height:1.5;';
            document.body.appendChild(ui);
        }
        ui.innerHTML = `<div style='color:#e1306c;font-weight:bold;font-size:15px;margin-bottom:6px;'>📸 ${title}</div><div style='font-size:13px;'>${body}</div>`;
    };

    const parts = location.pathname.split('/').filter(Boolean);
    const channelName = (parts[0] || 'ig_channel').replace(/[\\/:*?""<>|]/g, '_');
    const postLinks = new Map();

    const collect = () => {
        document.querySelectorAll('a[href*=""/reel/""], a[href*=""/p/""], a[href*=""/tv/""]').forEach(a => {
            const m = (a.href || '').match(/https?:\/\/(?:www\.)?instagram\.com\/(?:[^\/]+\/)?(reel|p|tv)\/([a-zA-Z0-9_-]+)/i);
            if (m) {
                const cleanUrl = `https://www.instagram.com/${m[1].toLowerCase()}/${m[2]}/`;
                if (!postLinks.has(m[2])) postLinks.set(m[2], cleanUrl);
            }
        });
    };

    let stuck = 0, lastSize = 0;
    createUI('Đang quét kênh Instagram', 'Đang thu thập danh sách Reel/Post...');
    while (stuck < 4) {
        collect();
        createUI('Đang quét kênh Instagram', `Đã thấy: <b style='color:#e1306c'>${postLinks.size}</b> bài`);
        if (postLinks.size === lastSize) stuck++; else stuck = 0;
        lastSize = postLinks.size;
        window.scrollBy(0, 1400);
        await sleep(1100);
    }

    const items = Array.from(postLinks.values());
    logCS(`🔍 [instagram] Quét được ${items.length} Reel/Post trên kênh ${channelName}. Đang tải về...`);
    createUI('Hoàn tất quét Instagram', `Đang chuyển <b>${items.length}</b> bài sang C# tải về!`);
    window.chrome.webview.postMessage(JSON.stringify({ type: 'ig_channel', channel: channelName, items }));
})();";

        private string BuildHaokanSingleJs(string vid) => $@"(async () => {{
            let found = '';
            const extractFromHtml = (h) => {{
                const clarities = h.match(/""url""\s*:\s*""(https?:[^""]+?\.mp4[^""]*)""/g);
                if (clarities && clarities.length) {{
                    const last = clarities[clarities.length - 1].match(/""(https?:[^""]+)""/);
                    if (last) return last[1].replace(/\\u002F/g, '/').replace(/\\\//g, '/');
                }}
                const mPlay = h.match(/""playurl""\s*:\s*""(https?:[^""]+)""/);
                if (mPlay) return mPlay[1].replace(/\\u002F/g, '/').replace(/\\\//g, '/');
                const mMp4 = h.match(/https?:\/\/vd[0-9a-zA-Z]*\.bdstatic\.com\/[^\s""'<>\\]+\.mp4[^\s""'<>\\]*/);
                if (mMp4) return mMp4[0].replace(/\\u002F/g, '/').replace(/\\\//g, '/');
                return '';
            }};
            try {{
                const v = document.querySelector('video');
                const s = v ? (v.currentSrc || v.src) : '';
                if (s && s.startsWith('http') && !s.startsWith('blob:')) found = s;
                if (!found) found = extractFromHtml(document.documentElement.innerHTML);
                if (!found) {{
                    const r = await fetch('https://haokan.baidu.com/v?vid={vid}', {{ credentials: 'include' }});
                    found = extractFromHtml(await r.text());
                }}
            }} catch (e) {{}}
            window.chrome.webview.postMessage(JSON.stringify({{ type: 'haokan_single', id: '{vid}', url: found }}));
        }})();";

        private const string HAOKAN_CHANNEL_JS = @"
(async () => {
    const sleep = ms => new Promise(r => setTimeout(r, ms));
    const logCS = (msg) => window.chrome.webview.postMessage(JSON.stringify({ type: 'log', msg }));
    const createUI = (title, body) => {
        let ui = document.getElementById('hk-progress-ui');
        if (!ui) {
            ui = document.createElement('div');
            ui.id = 'hk-progress-ui';
            ui.style = 'position:fixed;top:20px;left:20px;z-index:10000;background:#161823;color:#fff;padding:16px;border-radius:12px;font-family:Segoe UI,sans-serif;min-width:260px;box-shadow:0 8px 24px rgba(0,0,0,0.5);border:2px solid #ff5e00;line-height:1.5;';
            document.body.appendChild(ui);
        }
        ui.innerHTML = `<div style='color:#ff5e00;font-weight:bold;font-size:15px;margin-bottom:6px;'>🎬 ${title}</div><div style='font-size:13px;'>${body}</div>`;
    };

    const mAuth = location.pathname.match(/\/author\/(\d+)/);
    const authorId = mAuth ? mAuth[1] : 'haokan_channel';
    const nameEl = document.querySelector('.author-name, .name, h1');
    const channelName = (nameEl?.textContent || authorId).replace(/[\\/:*?""<>|]/g, '_').trim() || authorId;

    const vidSet = new Set();
    const collect = () => {
        document.querySelectorAll('a[href*=""vid=""]').forEach(a => {
            const m = (a.href || '').match(/[?&]vid=(\d+)/);
            if (m) vidSet.add(m[1]);
        });
    };

    let stuck = 0, lastSize = 0;
    createUI('Đang quét kênh Haokan', 'Đang thu thập danh sách video...');
    while (stuck < 4) {
        collect();
        createUI('Đang quét kênh Haokan', `Đã thấy: <b style='color:#ff5e00'>${vidSet.size}</b> video`);
        if (vidSet.size === lastSize) stuck++; else stuck = 0;
        lastSize = vidSet.size;
        window.scrollBy(0, 1400);
        await sleep(1000);
    }

    const vidList = Array.from(vidSet);
    logCS(`🔍 [haokan] Quét được ${vidList.length} video trên kênh ${channelName}. Đang lấy link MP4...`);
    const items = [];
    let idx = 0;
    for (const vid of vidList) {
        idx++;
        createUI('Đang lấy link MP4', `Đang xử lý ${idx}/${vidList.length} (Sẵn sàng ${items.length} video)...`);
        try {
            let vUrl = '';
            try {
                const ar = await fetch(`https://haokan.baidu.com/v?vid=${vid}&_format=json`, { credentials: 'include' });
                const ad = await ar.json();
                const meta = ad?.data?.apiData?.curVideoMeta || ad?.data?.curVideoMeta || ad?.curVideoMeta || {};
                const cl = meta.clarityUrl || [];
                if (Array.isArray(cl) && cl.length) vUrl = cl[cl.length - 1]?.url || '';
                if (!vUrl) vUrl = meta.playurl || '';
            } catch (e) {}
            if (!vUrl) {
                const r = await fetch(`https://haokan.baidu.com/v?vid=${vid}`, { credentials: 'include' });
                const h = await r.text();
                const clarities = h.match(/""url""\s*:\s*""(https?:[^""]+?\.mp4[^""]*)""/g);
                if (clarities && clarities.length) {
                    const last = clarities[clarities.length - 1].match(/""(https?:[^""]+)""/);
                    if (last) vUrl = last[1].replace(/\\u002F/g, '/').replace(/\\\//g, '/');
                }
                if (!vUrl) {
                    const mPlay = h.match(/""playurl""\s*:\s*""(https?:[^""]+)""/);
                    if (mPlay) vUrl = mPlay[1].replace(/\\u002F/g, '/').replace(/\\\//g, '/');
                }
                if (!vUrl) {
                    const mMp4 = h.match(/https?:\/\/vd[0-9a-zA-Z]*\.bdstatic\.com\/[^\s""'<>\\]+\.mp4[^\s""'<>\\]*/);
                    if (mMp4) vUrl = mMp4[0].replace(/\\u002F/g, '/').replace(/\\\//g, '/');
                }
            }
            if (vUrl) items.push({ id: vid, url: vUrl });
        } catch (e) {}
        await sleep(80);
    }
    createUI('Hoàn tất quét Haokan', `Đang chuyển <b>${items.length}</b> video sang C# tải về!`);
    window.chrome.webview.postMessage(JSON.stringify({ type: 'haokan_channel', channel: channelName, items }));
})();";

        private string BuildKuaishouSingleJs(string pageUrl) => $@"(async () => {{
            let found = '';
            let vid = (location.pathname.match(/\/(?:short-video|fw\/photo)\/([a-zA-Z0-9_-]+)/) || [])[1] || '';
            const pickFromHtml = (h) => {{
                const m1 = h.match(/""photoUrl""\s*:\s*""(https?:[^""]+)""/);
                if (m1) return m1[1].replace(/&amp;/g, '&').replace(/\\u002F/g, '/').replace(/\\\//g, '/');
                const m2 = h.match(/https?:\/\/[^\s""'<>\\]+?kwaicdn[^\s""'<>\\]+?\.mp4[^\s""'<>\\]*/);
                if (m2) return m2[0].replace(/&amp;/g, '&').replace(/\\u002F/g, '/').replace(/\\\//g, '/');
                return '';
            }};
            try {{
                const midY = window.innerHeight / 2;
                const vids = Array.from(document.querySelectorAll('video')).filter(v => {{
                    const r = v.getBoundingClientRect();
                    return r.height > 100 && r.bottom > 0 && r.top < window.innerHeight;
                }});
                vids.sort((a, b) => Math.abs((a.getBoundingClientRect().top + a.getBoundingClientRect().bottom)/2 - midY) - Math.abs((b.getBoundingClientRect().top + b.getBoundingClientRect().bottom)/2 - midY));
                const activeV = vids[0];
                const s = activeV ? (activeV.currentSrc || activeV.src) : '';
                if (s && s.startsWith('http') && !s.startsWith('blob:')) found = s;
                if (!vid && window.__APOLLO_STATE__ && found) {{
                    const fname = found.split('?')[0].split('/').pop() || '';
                    for (const [k, val] of Object.entries(window.__APOLLO_STATE__)) {{
                        if (val && typeof val === 'object' && val.id && JSON.stringify(val).includes(fname)) {{
                            vid = val.id;
                            break;
                        }}
                    }}
                }}
                if (!found) found = pickFromHtml(document.documentElement.innerHTML);
                if (!found && location.href.startsWith('http')) {{
                    const r = await fetch(location.href, {{ credentials: 'include' }});
                    found = pickFromHtml(await r.text());
                }}
            }} catch (e) {{}}
            if (!vid) vid = 'ks_' + Date.now();
            window.chrome.webview.postMessage(JSON.stringify({{ type: 'kuaishou_single', id: vid, url: found }}));
        }})();";

        private const string KUAISHOU_CHANNEL_JS = @"
(async () => {
    const sleep = ms => new Promise(r => setTimeout(r, ms));
    const logCS = (msg) => window.chrome.webview.postMessage(JSON.stringify({ type: 'log', msg }));
    const uid = (location.pathname.match(/\/profile\/([a-zA-Z0-9_-]+)/) || [])[1] || 'kuaishou_channel';
    const links = new Map();
    const collect = () => {
        document.querySelectorAll('a[href*=""/short-video/""], a[href*=""/fw/photo/""]').forEach(a => {
            const m = (a.href || '').match(/\/(?:short-video|fw\/photo)\/([a-zA-Z0-9_-]+)/);
            if (m && !links.has(m[1])) links.set(m[1], a.href);
        });
    };
    let stuck = 0, lastSize = 0;
    while (stuck < 4) {
        collect();
        if (links.size === lastSize) stuck++; else stuck = 0;
        lastSize = links.size;
        window.scrollBy(0, 1400);
        await sleep(1000);
    }
    logCS(`🔍 [kuaishou] Đã quét được ${links.size} bài viết. Đang lấy video...`);
    const items = [];
    for (const [id, u] of links.entries()) {
        try {
            const r = await fetch(u, { credentials: 'include' });
            const h = await r.text();
            let vUrl = '';
            const m1 = h.match(/""photoUrl""\s*:\s*""(https?:[^""]+)""/);
            if (m1) vUrl = m1[1].replace(/&amp;/g, '&').replace(/\\u002F/g, '/').replace(/\\\//g, '/');
            if (!vUrl) {
                const m2 = h.match(/https?:\/\/[^\s""'<>\\]+?\.mp4[^\s""'<>\\]*/);
                if (m2) vUrl = m2[0].replace(/&amp;/g, '&').replace(/\\u002F/g, '/').replace(/\\\//g, '/');
            }
            if (vUrl) items.push({ id, url: vUrl });
        } catch (e) {}
        await sleep(150);
    }
    if (items.length === 0) {
        const seenUrls = new Set();
        document.querySelectorAll('video').forEach((v, i) => {
            const s = v.currentSrc || v.src || '';
            if (s.startsWith('http') && !s.startsWith('blob:') && !seenUrls.has(s)) {
                seenUrls.add(s);
                items.push({ id: 'ks_feed_' + (i + 1), url: s });
            }
        });
        const rawMatches = document.documentElement.innerHTML.match(/https?:\/\/[^\s""'<>\\]+?kwaicdn[^\s""'<>\\]+?\.mp4[^\s""'<>\\]*/g) || [];
        rawMatches.forEach((rawU, i) => {
            const cleanU = rawU.replace(/&amp;/g, '&').replace(/\\u002F/g, '/').replace(/\\\//g, '/');
            if (!seenUrls.has(cleanU)) {
                seenUrls.add(cleanU);
                items.push({ id: 'ks_cdn_' + (i + 1), url: cleanU });
            }
        });
    }
    window.chrome.webview.postMessage(JSON.stringify({ type: 'kuaishou_channel', channel: uid, items }));
})();";

        private const string XIGUA_CHANNEL_JS = @"
(async () => {
    const sleep = ms => new Promise(r => setTimeout(r, ms));
    const rawTitle = (document.title || '').split(' - ')[0].split('_')[0].trim();
    const safeTitle = rawTitle.replace(/[\\/:*?""<>|]+/g, '_').slice(0, 40);
    const uid = safeTitle || (location.href.match(/\/(?:home|dx\/user|c\/user\/token|c\/user|user|space)\/([^/?#]+)/) || [])[1] || 'xigua_channel';
    const links = new Set();
    const collect = () => {
        document.querySelectorAll('a[href*=""/video/""], a[href*=""ixigua.com/""], a[href*=""/dx/""]').forEach(a => {
            const href = a.href || '';
            const mTt = href.match(/https?:\/\/(?:www\.)?toutiao\.com\/video\/(\d{15,22})/);
            if (mTt) { links.add(`https://www.toutiao.com/video/${mTt[1]}/`); return; }
            const mXg = href.match(/https?:\/\/(?:www\.|m\.)?ixigua\.com\/(?:video\/|dx\/)?(\d{15,22})/);
            if (mXg) links.add(`https://www.toutiao.com/video/${mXg[1]}/`);
        });
    };
    let stuck = 0, lastSize = 0;
    while (stuck < 4) {
        collect();
        if (links.size === lastSize) stuck++; else stuck = 0;
        lastSize = links.size;
        window.scrollBy(0, 1400);
        await sleep(1000);
    }
    window.chrome.webview.postMessage(JSON.stringify({ type: 'xigua_channel', channel: uid, items: Array.from(links) }));
})();";

        private const string XIGUA_ACTIVE_TRACKER_JS = @"
(() => {
    const findActiveXigua = () => {
        const cleanVids = Array.from(document.querySelectorAll('video')).filter(v => {
            const s = v.currentSrc || v.src || '';
            return !s.includes('bytednsdoc') && !s.includes('earth_v');
        });
        if (/\/(?:dx|video)\/\d{15,22}|^\/\d{15,22}/.test(location.pathname)) {
            const v = cleanVids[0];
            const s = v ? (v.currentSrc || v.src) : '';
            return { url: location.href.split('?')[0], stream: (s && s.startsWith('http') && !s.startsWith('blob:')) ? s : '' };
        }
        const midY = window.innerHeight / 2;
        let best = null, bestD = Infinity;
        for (const v of cleanVids) {
            const r = v.getBoundingClientRect();
            if (r.width < 100 || r.height < 80) continue;
            if (r.bottom < 0 || r.top > window.innerHeight) continue;
            const d = Math.abs((r.top + r.bottom) / 2 - midY) - (v.paused ? 0 : 400);
            if (d < bestD) { bestD = d; best = v; }
        }
        if (!best) return { url: '', stream: '' };
        const s = best.currentSrc || best.src || '';
        const stream = (s && s.startsWith('http') && !s.startsWith('blob:')) ? s : '';
        let node = best;
        for (let i = 0; i < 14 && node; i++) {
            const a = node.querySelector?.('a[href*=""/video/""], a[href*=""/dx/""], a[href*=""ixigua.com/""]');
            if (a && a.href) {
                const mTt = a.href.match(/https?:\/\/(?:www\.)?toutiao\.com\/video\/(\d{15,22})/);
                if (mTt) return { url: `https://www.toutiao.com/video/${mTt[1]}/`, stream };
                const mXg = a.href.match(/https?:\/\/(?:www\.|m\.)?ixigua\.com\/(?:video\/|dx\/)?(\d{15,22})/);
                if (mXg) return { url: `https://www.ixigua.com/${mXg[1]}`, stream };
            }
            node = node.parentElement;
        }
        return { url: '', stream };
    };
    window.__getActiveXiguaUrl = () => findActiveXigua().url || '';
    if (window.__xiguaTrackerInstalled) return;
    window.__xiguaTrackerInstalled = true;
    let lastSent = '';
    const emit = () => {
        const res = findActiveXigua();
        if (res.url && res.url !== lastSent) {
            lastSent = res.url;
            try { window.chrome.webview.postMessage(JSON.stringify({ type: 'xigua_active_url', url: res.url, stream: res.stream })); } catch (e) {}
        }
    };
    const wrapHist = (fn) => function() {
        const ret = fn.apply(this, arguments);
        setTimeout(emit, 120);
        return ret;
    };
    history.pushState = wrapHist(history.pushState);
    history.replaceState = wrapHist(history.replaceState);
    window.addEventListener('popstate', () => setTimeout(emit, 120));
    document.addEventListener('play', () => setTimeout(emit, 100), true);
    document.addEventListener('click', () => setTimeout(emit, 220), true);
    let st = null;
    window.addEventListener('scroll', () => { clearTimeout(st); st = setTimeout(emit, 220); }, { passive: true });
    setInterval(emit, 1500);
    setTimeout(emit, 400);
})();";

        private const string XHS_ACTIVE_TRACKER_JS = @"
(() => {
    const findActiveXhs = () => {
        if (/\/(?:explore|discovery\/item|item)\/[a-fA-Z0-9]{24}/.test(location.pathname)) {
            return location.href;
        }
        const modalLink = document.querySelector('.note-detail-mask a[href*=""/explore/""], .note-detail-dialog a[href*=""/explore/""]');
        if (modalLink && modalLink.href) return modalLink.href;
        const midY = window.innerHeight / 2;
        const midX = window.innerWidth / 2;
        const videos = Array.from(document.querySelectorAll('video'));
        let best = null, bestD = Infinity;
        for (const v of videos) {
            const r = v.getBoundingClientRect();
            if (r.width < 80 || r.height < 80) continue;
            if (r.bottom < 0 || r.top > window.innerHeight) continue;
            const d = Math.abs((r.top + r.bottom) / 2 - midY) + Math.abs((r.left + r.right) / 2 - midX) * 0.3 - (v.paused ? 0 : 350);
            if (d < bestD) { bestD = d; best = v; }
        }
        if (best) {
            let node = best;
            for (let i = 0; i < 12 && node; i++) {
                const a = node.querySelector?.('a[href*=""/explore/""], a[href*=""/discovery/item/""]');
                if (a && a.href && /[a-fA-Z0-9]{24}/.test(a.href)) return a.href;
                node = node.parentElement;
            }
        }
        return '';
    };
    window.__getActiveXhsUrl = findActiveXhs;
    if (window.__xhsTrackerInstalled) return;
    window.__xhsTrackerInstalled = true;
    let lastSent = '';
    const emit = () => {
        const u = findActiveXhs();
        if (u && u !== lastSent) {
            lastSent = u;
            try { window.chrome.webview.postMessage(JSON.stringify({ type: 'xhs_active_url', url: u })); } catch (e) {}
        }
    };
    const wrapHist = (fn) => function() {
        const ret = fn.apply(this, arguments);
        setTimeout(emit, 120);
        return ret;
    };
    history.pushState = wrapHist(history.pushState);
    history.replaceState = wrapHist(history.replaceState);
    window.addEventListener('popstate', () => setTimeout(emit, 120));
    document.addEventListener('play', () => setTimeout(emit, 100), true);
    document.addEventListener('click', () => setTimeout(emit, 250), true);
    let st = null;
    window.addEventListener('scroll', () => { clearTimeout(st); st = setTimeout(emit, 220); }, { passive: true });
    setInterval(emit, 1500);
    setTimeout(emit, 400);
})();";

        private const string KUAISHOU_ACTIVE_TRACKER_JS = @"
(() => {
    const findActiveKuaishou = () => {
        if (/\/(?:short-video|fw\/photo)\/[a-zA-Z0-9_-]+/.test(location.pathname)) {
            const v = document.querySelector('video');
            const s = v ? (v.currentSrc || v.src) : '';
            return { url: location.href.split('?')[0], stream: (s && s.startsWith('http') && !s.startsWith('blob:')) ? s : '' };
        }
        const midY = window.innerHeight / 2;
        const midX = window.innerWidth / 2;
        const videos = Array.from(document.querySelectorAll('video'));
        let best = null, bestD = Infinity;
        for (const v of videos) {
            const r = v.getBoundingClientRect();
            if (r.width < 100 || r.height < 100) continue;
            if (r.bottom < 0 || r.top > window.innerHeight) continue;
            const d = Math.abs((r.top + r.bottom) / 2 - midY) + Math.abs((r.left + r.right) / 2 - midX) * 0.2 - (v.paused ? 0 : 400);
            if (d < bestD) { bestD = d; best = v; }
        }
        if (!best) return { url: '', stream: '' };
        const s = best.currentSrc || best.src || '';
        const stream = (s && s.startsWith('http') && !s.startsWith('blob:')) ? s : '';
        let node = best;
        for (let i = 0; i < 14 && node; i++) {
            const a = node.querySelector?.('a[href*=""/short-video/""], a[href*=""/fw/photo/""]');
            if (a && a.href) {
                const m = a.href.match(/https?:\/\/[^/]+\/(?:short-video|fw\/photo)\/([a-zA-Z0-9_-]+)/);
                if (m) return { url: `https://www.kuaishou.com/short-video/${m[1]}`, stream };
            }
            const rKey = Object.keys(node).find(k => k.startsWith('__reactFiber') || k.startsWith('__reactProps'));
            if (rKey) {
                try {
                    let f = node[rKey];
                    for (let step = 0; step < 6 && f; step++) {
                        const mp = f.memoizedProps || f;
                        const pid = mp?.photo?.id || mp?.data?.id || mp?.photoId || mp?.workId || mp?.item?.id;
                        if (pid && /^[a-zA-Z0-9_-]{8,24}$/.test(String(pid))) {
                            return { url: `https://www.kuaishou.com/short-video/${pid}`, stream };
                        }
                        f = f.return;
                    }
                } catch (e) {}
            }
            const v3 = node.__vueParentComponent;
            if (v3) {
                try {
                    let cur = v3;
                    for (let step = 0; step < 8 && cur; step++) {
                        const pr = cur.props || cur.ctx || {};
                        const pid = pr?.photo?.id || pr?.feed?.photo?.id || pr?.data?.id || pr?.photoId;
                        if (pid && /^[a-zA-Z0-9_-]{8,24}$/.test(String(pid))) {
                            return { url: `https://www.kuaishou.com/short-video/${pid}`, stream };
                        }
                        cur = cur.parent;
                    }
                } catch (e) {}
            }
            const v2 = node.__vue__;
            if (v2) {
                try {
                    const pid = v2.photo?.id || v2.feed?.photo?.id || v2.photoId;
                    if (pid && /^[a-zA-Z0-9_-]{8,24}$/.test(String(pid))) {
                        return { url: `https://www.kuaishou.com/short-video/${pid}`, stream };
                    }
                } catch (e) {}
            }
            node = node.parentElement;
        }
        if (window.__APOLLO_STATE__ && stream) {
            try {
                const fname = stream.split('?')[0].split('/').pop() || '';
                if (fname.length > 6) {
                    for (const val of Object.values(window.__APOLLO_STATE__)) {
                        if (val && typeof val === 'object' && val.id && JSON.stringify(val).includes(fname)) {
                            return { url: `https://www.kuaishou.com/short-video/${val.id}`, stream };
                        }
                    }
                }
            } catch (e) {}
        }
        if (stream) {
            const mCdn = stream.match(/\/([a-zA-Z0-9_-]{10,32})\.mp4/);
            if (mCdn) return { url: `https://www.kuaishou.com/short-video/${mCdn[1]}`, stream };
        }
        return { url: '', stream };
    };
    window.__getActiveKuaishouUrl = () => findActiveKuaishou().url || '';
    if (window.__ksTrackerInstalled) return;
    window.__ksTrackerInstalled = true;
    let lastSent = '';
    const emit = () => {
        const res = findActiveKuaishou();
        if (res.url && res.url !== lastSent) {
            lastSent = res.url;
            try { window.chrome.webview.postMessage(JSON.stringify({ type: 'kuaishou_active_url', url: res.url, stream: res.stream })); } catch (e) {}
        }
    };
    const wrapHist = (fn) => function() {
        const ret = fn.apply(this, arguments);
        setTimeout(emit, 120);
        return ret;
    };
    history.pushState = wrapHist(history.pushState);
    history.replaceState = wrapHist(history.replaceState);
    window.addEventListener('popstate', () => setTimeout(emit, 120));
    document.addEventListener('play', () => setTimeout(emit, 100), true);
    document.addEventListener('click', () => setTimeout(emit, 200), true);
    let st = null;
    window.addEventListener('scroll', () => { clearTimeout(st); st = setTimeout(emit, 220); }, { passive: true });
    setInterval(emit, 1500);
    setTimeout(emit, 400);
})();";

        private const string WEIBO_CHANNEL_JS = @"
(async () => {
    const sleep = ms => new Promise(r => setTimeout(r, ms));
    const uid = (location.pathname.match(/\/u\/(\d+)/) || [])[1] || 'weibo_channel';
    const links = new Set();
    const collect = () => {
        document.querySelectorAll('a[href*=""/tv/show/""], a[href*=""video.weibo.com""]').forEach(a => {
            if (a.href) links.add(a.href.split('?')[0]);
        });
    };
    let stuck = 0, lastSize = 0;
    while (stuck < 4) {
        collect();
        if (links.size === lastSize) stuck++; else stuck = 0;
        lastSize = links.size;
        window.scrollBy(0, 1400);
        await sleep(1000);
    }
    window.chrome.webview.postMessage(JSON.stringify({ type: 'weibo_channel', channel: uid, items: Array.from(links) }));
})();";

        private const string TIKTOK_ACTIVE_TRACKER_JS = @"
(() => {
    const findActiveTikTokUrl = () => {
        if (/\/(?:video|photo)\/\d+/.test(location.pathname)) return location.href.split('?')[0];
        const midY = window.innerHeight / 2;
        const midX = window.innerWidth / 2;
        const videos = Array.from(document.querySelectorAll('video'));
        let bestVideo = null;
        let bestDist = Infinity;
        for (const v of videos) {
            const r = v.getBoundingClientRect();
            if (r.width < 100 || r.height < 120) continue;
            if (r.bottom < 0 || r.top > window.innerHeight) continue;
            const cy = (r.top + r.bottom) / 2;
            const cx = (r.left + r.right) / 2;
            const dist = Math.abs(cy - midY) + Math.abs(cx - midX) * 0.2 - (v.paused ? 0 : 250);
            if (dist < bestDist) {
                bestDist = dist;
                bestVideo = v;
            }
        }
        if (!bestVideo) return '';

        let vidId = '';
        let user = '';
        let node = bestVideo;
        for (let i = 0; i < 14 && node; i++) {
            if (!vidId) {
                const aVid = node.querySelector?.('a[href*=""/video/""], a[href*=""/photo/""]');
                if (aVid && aVid.href) return aVid.href.split('?')[0];

                const wrap = node.querySelector?.('[id^=""xgwrapper-""]') || (node.id && node.id.startsWith('xgwrapper-') ? node : null);
                if (wrap) {
                    const mId = wrap.id.match(/(\d{15,22})/);
                    if (mId) vidId = mId[1];
                }
                if (!vidId) {
                    const rKey = Object.keys(node).find(k => k.startsWith('__reactFiber') || k.startsWith('__reactProps'));
                    if (rKey) {
                        try {
                            let f = node[rKey];
                            for (let s = 0; s < 5 && f; s++) {
                                const mp = f.memoizedProps || f;
                                const id = mp?.item?.id || mp?.itemInfo?.itemStruct?.id || mp?.awemeId || mp?.videoData?.id;
                                if (id && /^\d{15,22}$/.test(String(id))) {
                                    vidId = String(id);
                                    const au = mp?.item?.author?.uniqueId || mp?.itemInfo?.itemStruct?.author?.uniqueId || '';
                                    if (au) user = '/@' + au;
                                    break;
                                }
                                f = f.return;
                            }
                        } catch (e) {}
                    }
                }
            }
            if (!user) {
                const aUser = node.querySelector?.('a[href*=""/@""]');
                if (aUser && aUser.href) {
                    const mu = aUser.href.match(/(\/@[^/?#]+)/);
                    if (mu) user = mu[1];
                }
            }
            if (vidId && user) break;
            node = node.parentElement;
        }
        if (vidId) {
            return `https://www.tiktok.com${user || '/@tiktok'}/video/${vidId}`;
        }
        return '';
    };

    window.__getActiveTikTokUrl = findActiveTikTokUrl;
    if (window.__ttActiveTrackerInstalled) return;
    window.__ttActiveTrackerInstalled = true;
    window.__lastTtUrl = '';

    setInterval(() => {
        try {
            const u = findActiveTikTokUrl();
            if (u && u !== window.__lastTtUrl) {
                window.__lastTtUrl = u;
                window.chrome.webview.postMessage(JSON.stringify({ type: 'tiktok_active_url', url: u }));
            }
        } catch (e) {}
    }, 650);
})();";

        private const string XHS_CHANNEL_JS = @"
(async () => {
    const sleep = ms => new Promise(r => setTimeout(r, ms));
    const logCS = (msg) => window.chrome.webview.postMessage(JSON.stringify({ type: 'log', msg }));
    const createUI = (title, body) => {
        let ui = document.getElementById('xhs-progress-ui');
        if (!ui) {
            ui = document.createElement('div');
            ui.id = 'xhs-progress-ui';
            ui.style = 'position:fixed;top:20px;left:20px;z-index:10000;background:#161823;color:#fff;padding:16px;border-radius:12px;font-family:Segoe UI,sans-serif;min-width:260px;box-shadow:0 8px 24px rgba(0,0,0,0.5);border:2px solid #ff2442;line-height:1.5;';
            document.body.appendChild(ui);
        }
        ui.innerHTML = `<div style='color:#ff2442;font-weight:bold;font-size:15px;margin-bottom:6px;'>📕 ${title}</div><div style='font-size:13px;'>${body}</div>`;
    };

    const notesMap = new Map();
    const profileUid = (location.pathname.match(/\/user\/profile\/([a-f0-9]{24})/i) || [])[1] || '';
    let channelTitle = profileUid || 'xhs_channel';

    const buildNoteUrl = (id, token) => {
        const src = profileUid ? 'pc_user' : 'pc_feed';
        const t = token ? `?xsec_token=${encodeURIComponent(decodeURIComponent(token))}&xsec_source=${src}` : '';
        return `${location.origin}/explore/${id}${t}`;
    };

    const addNoteEntry = (id, token, noteType, nick, exactHref) => {
        if (!id || id === profileUid) return;
        if (nick && channelTitle === (profileUid || 'xhs_channel')) {
            channelTitle = nick.replace(/[\\/:*?""<>|]/g, '_').trim() || channelTitle;
        }
        const existing = notesMap.get(id);
        if (!existing) {
            notesMap.set(id, {
                id,
                token: token || '',
                url: exactHref || buildNoteUrl(id, token),
                type: noteType || 'unknown'
            });
        } else {
            if (exactHref) existing.url = exactHref;
            else if (token && !existing.url.includes('xsec_token=')) existing.url = buildNoteUrl(id, token);
            if (token && !existing.token) existing.token = token;
            if (noteType && existing.type === 'unknown') existing.type = noteType;
        }
    };

    const collect = () => {
        try {
            const st = window.__INITIAL_STATE__;
            const buckets = st?.user?.notes?._rawValue || st?.user?.notes?.value || st?.user?.notes;
            if (Array.isArray(buckets)) {
                buckets.forEach(arr => {
                    if (!Array.isArray(arr)) return;
                    arr.forEach(item => {
                        const nid = item?.id || item?.noteId || item?.noteCard?.noteId;
                        const tok = item?.xsecToken || item?.noteCard?.xsecToken || '';
                        const nType = item?.noteCard?.type || item?.type || '';
                        const nick = item?.noteCard?.user?.nickName || item?.noteCard?.user?.nickname || '';
                        addNoteEntry(nid, tok, nType, nick, '');
                    });
                });
            }
            const feedArr = st?.feed?.feeds?._rawValue || st?.search?.feeds?._rawValue;
            if (Array.isArray(feedArr)) {
                feedArr.forEach(item => {
                    const nid = item?.id || item?.noteId;
                    addNoteEntry(nid, item?.xsecToken || '', item?.noteCard?.type || '', '', '');
                });
            }
            const mBoard = location.pathname.match(/\/board\/([a-z0-9]+)/i);
            if (mBoard && st?.board?.boardFeedsMap?._rawValue?.[mBoard[1]]?.notes) {
                st.board.boardFeedsMap._rawValue[mBoard[1]].notes.forEach(item => {
                    addNoteEntry(item?.noteId || item?.id, item?.xsecToken || '', item?.type || '', item?.user?.nickName || '', '');
                });
            }
        } catch (e) {}

        document.querySelectorAll('section.note-item a[href], a[href*=""/explore/""], a[href*=""/discovery/item/""], a[href*=""/user/profile/""]').forEach(a => {
            const href = a.href || '';
            if (href.includes('xhscdn') || href.includes('fe-static')) return;
            const m = href.match(/\/([a-f0-9]{24})(?:\?([^""'<>\s]*))?$/i);
            if (m && m[1] !== profileUid) {
                const mTok = href.match(/[?&]xsec_token=([^&]+)/);
                const tok = mTok ? mTok[1] : '';
                addNoteEntry(m[1], tok, '', '', href);
            }
        });
    };

    let stuck = 0, lastSize = 0;
    createUI('Đang quét kênh XHS', 'Đang thu thập danh sách bài viết...');
    while (stuck < 4) {
        collect();
        createUI('Đang quét kênh XHS', `Đã tìm thấy: <b style='color:#ff2442'>${notesMap.size}</b> bài viết`);
        if (notesMap.size === lastSize) stuck++; else stuck = 0;
        lastSize = notesMap.size;
        window.scrollBy(0, 1400);
        await sleep(1000);
    }

    const extractVideoFromHtml = (html) => {
        let vUrl = '';
        const mKey = html.match(/""originVideoKey""\s*:\s*""([^""]+)""/);
        if (mKey) vUrl = 'https://sns-video-bd.xhscdn.com/' + mKey[1].replace(/\\u002F/g, '/').replace(/^\/+/, '');
        if (!vUrl) {
            const mBackup = html.match(/""backupUrls""\s*:\s*\[\s*""([^""]+)""/);
            if (mBackup) vUrl = mBackup[1].replace(/\\u002F/g, '/').replace('http://', 'https://');
        }
        if (!vUrl) {
            const mMaster = html.match(/""masterUrl""\s*:\s*""([^""]+)""/);
            if (mMaster) vUrl = mMaster[1].replace(/\\u002F/g, '/').replace('http://', 'https://');
        }
        if (!vUrl) {
            const mUrl = html.match(/https?:\/\/sns-video[^\s""'<>\\]+\.mp4[^\s""'<>\\]*/);
            if (mUrl) vUrl = mUrl[0].replace(/\\u002F/g, '/');
        }
        return vUrl;
    };

    const candidates = Array.from(notesMap.values()).filter(x => x.type !== 'normal');
    logCS(`🔍 [xiaohongshu] Quét được ${notesMap.size} bài viết (${candidates.length} bài video/chưa phân loại). Đang lấy link MP4...`);
    const items = [];
    let idx = 0;
    for (const entry of candidates) {
        idx++;
        createUI('Đang lấy link MP4', `Đang kiểm tra bài ${idx}/${candidates.length} (Tìm thấy ${items.length} video)...`);
        try {
            const tryUrls = [entry.url];
            if (profileUid && entry.token && !entry.url.includes(`/user/profile/${profileUid}/`)) {
                tryUrls.push(`${location.origin}/user/profile/${profileUid}/${entry.id}?xsec_token=${entry.token}&xsec_source=pc_user`);
            }
            let vUrl = '';
            let lastStatus = 0, lastLen = 0, lastResUrl = '';
            for (const u of tryUrls) {
                const r = await fetch(u, { credentials: 'include' });
                lastStatus = r.status;
                lastResUrl = r.url;
                const html = await r.text();
                lastLen = html.length;
                vUrl = extractVideoFromHtml(html);
                if (vUrl) break;
            }
            if (!vUrl && idx <= 2) {
                logCS(`⚠ [XHS Debug #${idx}] status=${lastStatus}, len=${lastLen}, url=${lastResUrl.slice(0, 120)}`);
            }
            if (vUrl) items.push({ id: entry.id, url: vUrl });
        } catch (e) {
            if (idx <= 2) logCS(`⚠ [XHS Debug #${idx}] err=${e.message}`);
        }
        await sleep(150);
    }
    createUI('Hoàn tất quét XHS', `Đang chuyển <b>${items.length}</b> video sang C# tải về!`);
    window.chrome.webview.postMessage(JSON.stringify({ type: 'xhs_channel', channel: channelTitle, items }));
})();";

        private const string DOUYIN_BATCH_JS = @"
(async () => {
    const waitforme = (ms) => new Promise(resolve => setTimeout(resolve, ms));
    let isStopped = false;
    const createUI = () => {
        let ui = document.getElementById('dy-progress-ui');
        if (!ui) {
            ui = document.createElement('div');
            ui.id = 'dy-progress-ui';
            ui.style = 'position:fixed;top:20px;left:20px;z-index:10000;background:#161823;color:#fff;padding:16px;border-radius:12px;font-family:Segoe UI,sans-serif;min-width:260px;box-shadow:0 8px 24px rgba(0,0,0,0.5);border:2px solid #fe2c55;line-height:1.5;';
            document.body.appendChild(ui);
        }
        return ui;
    };
    const updateUI = (title, status, showStopBtn = false) => {
        const ui = createUI();
        ui.innerHTML = `<div style='color:#fe2c55;font-weight:bold;font-size:15px;margin-bottom:8px;border-bottom:1px solid #333;padding-bottom:5px;'>🚀 ${title}</div><div style='font-size:13px;margin-bottom:10px;'>${status}</div>${showStopBtn ? '<button id=""stop-btn"" style=""background:#fe2c55;color:white;border:none;padding:6px 12px;border-radius:5px;cursor:pointer;width:100%;font-weight:bold;"">DỪNG QUÉT</button>' : ''}`;
        if (showStopBtn) {
            document.getElementById('stop-btn').onclick = () => { isStopped = true; };
        }
    };
    const getid = async (sec_user_id, max_cursor, retries = 3) => {
        if (isStopped) return null;
        try {
            let res = await fetch(`https://www.douyin.com/aweme/v1/web/aweme/post/?device_platform=webapp&aid=6383&channel=channel_pc_web&sec_user_id=${sec_user_id}&max_cursor=${max_cursor}&count=18`, { headers: { 'accept': 'application/json, text/plain, */*' }, credentials: 'include' });
            return await res.json();
        } catch (e) {
            if (retries > 0) { await waitforme(1200); return await getid(sec_user_id, max_cursor, retries - 1); }
            return null;
        }
    };

    const result = [];
    const seenIds = new Set();
    let hasMore = 1, max_cursor = 0;
    const sec_user_id = location.pathname.replace(/\/+$/, '').split('/').pop() || 'douyin_user';
    updateUI('Đang quét kênh Douyin', 'Đang lấy danh sách video...', true);

    while (hasMore === 1 && !isStopped) {
        try {
            const moredata = await getid(sec_user_id, max_cursor);
            if (!moredata || !moredata['aweme_list'] || moredata['aweme_list'].length === 0) break;
            hasMore = moredata['has_more'];
            max_cursor = moredata['max_cursor'];
            for (let item of moredata['aweme_list']) {
                const aid = String(item['aweme_id']);
                const vUrl = item?.video?.play_addr?.url_list?.[0]?.replace('http://', 'https://') || '';
                if (vUrl && !seenIds.has(aid)) {
                    seenIds.add(aid);
                    result.push({ url: vUrl, id: aid });
                }
            }
            updateUI('Đang quét API kênh', `Đã gom: <b style='color:#fe2c55'>${result.length}</b> video`, true);
            await waitforme(450);
        } catch (err) { break; }
    }

    // Fallback khi chưa đăng nhập: tự cuộn DOM trên trang cá nhân để lấy video
    if (result.length === 0 && !isStopped) {
        updateUI('Quét kênh không cần đăng nhập', 'Đang cuộn trang thu thập video...', true);
        let stuck = 0, lastCount = 0;
        const domIds = new Set();
        while (stuck < 4 && !isStopped) {
            document.querySelectorAll('a[href*=""/video/""]').forEach(a => {
                const m = (a.getAttribute('href') || '').match(/\/video\/(\d+)/);
                if (m) domIds.add(m[1]);
            });
            if (domIds.size === lastCount) stuck++; else stuck = 0;
            lastCount = domIds.size;
            updateUI('Quét DOM (Không cần Login)', `Đã thấy: <b style='color:#fe2c55'>${domIds.size}</b> video`, true);
            window.scrollBy(0, 1200);
            await waitforme(1200);
        }
        for (const aid of domIds) {
            if (isStopped) break;
            try {
                const r = await fetch(`https://www.douyin.com/aweme/v1/web/aweme/detail/?aweme_id=${aid}&device_platform=webapp&aid=6383&channel=channel_pc_web`, { headers: { 'accept': 'application/json, text/plain, */*' }, credentials: 'include' });
                const d = await r.json();
                const vUrl = d?.aweme_detail?.video?.play_addr?.url_list?.[0]?.replace('http://', 'https://') || '';
                if (vUrl) result.push({ url: vUrl, id: aid });
            } catch (e) {}
            await waitforme(100);
        }
    }

    updateUI('Hoàn tất quét', `Đang chuyển <b>${result.length}</b> video sang C# tải về đúng thư mục đã chọn!`, false);
    window.chrome.webview.postMessage(JSON.stringify({ type: 'douyin_channel', channel: sec_user_id.substring(0, 24), items: result }));
})();";

        private static bool IsChannelOrProfileUrl(string url)
        {
            string u = url.ToLowerInvariant();
            if (u.Contains("youtube.com/") && (u.Contains("/@") || u.Contains("/channel/") || u.Contains("/c/") || u.Contains("/user/")))
                return true;
            if (u.Contains("tiktok.com/@") && !u.Contains("/video/") && !u.Contains("/photo/"))
                return true;
            if (u.Contains("douyin.com/user/") || u.Contains("space.bilibili.com/") || u.Contains("haokan.baidu.com/author/") || u.Contains("toutiao.com/c/user/") || u.Contains("ixigua.com/home/") || u.Contains("ixigua.com/c/user/") || u.Contains("ixigua.com/dx/user/") || u.Contains("ixigua.com/user/") || u.Contains("ixigua.com/space/") || u.Contains("kuaishou.com/profile/") || (u.Contains("weibo.com/u/") && !u.Contains("/tv/")))
                return true;
            if ((u.Contains("xiaohongshu.com") || u.Contains("rednote.com")) && (u.Contains("/user/profile/") || u.Contains("/board/")))
                return !Regex.IsMatch(url, @"/user/profile/[a-zA-Z0-9]+/[a-fA-F0-9]{24}");
            if (u.Contains("instagram.com/") && !Regex.IsMatch(u, @"/(?:reel|p|tv|stories|explore)/"))
                return true;
            return false;
        }

        private async Task NavigateAndRunBgChannelScriptAsync(string targetUrl, string script)
        {
            var wv = BgWebView.CoreWebView2 ?? TikTokWebView.CoreWebView2;
            if (wv == null) return;
            _channelBatchTcs = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            string curSource = "";
            Dispatcher.Invoke(() => curSource = wv.Source ?? "");
            if (!string.Equals(curSource.TrimEnd('/'), targetUrl.TrimEnd('/'), StringComparison.OrdinalIgnoreCase))
            {
                Dispatcher.Invoke(() => wv.Navigate(targetUrl));
                await Task.Delay(4000);
            }
            await wv.ExecuteScriptAsync(script);
            await Task.WhenAny(_channelBatchTcs.Task, Task.Delay(TimeSpan.FromMinutes(15)));
        }

        private async Task NavigateAndRunChannelScriptAsync(string targetUrl, string script)
        {
            if (TikTokWebView.CoreWebView2 == null) return;
            _channelBatchTcs = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            string curSource = TikTokWebView.CoreWebView2.Source ?? "";
            if (!string.Equals(curSource.TrimEnd('/'), targetUrl.TrimEnd('/'), StringComparison.OrdinalIgnoreCase))
            {
                TikTokWebView.CoreWebView2.Navigate(targetUrl);
                await Task.Delay(4000);
            }
            await TikTokWebView.CoreWebView2.ExecuteScriptAsync(script);
            await Task.WhenAny(_channelBatchTcs.Task, Task.Delay(TimeSpan.FromMinutes(15)));
        }

        private void BtnDownloadBatch_Click(object sender, RoutedEventArgs e)
        {
            if (!EnsureLicensed()) return;
            if (!EnsureSaveRootSelected()) return;
            string tab = _currentTab;
            _stopByTab[tab] = false;
            bool isMultiBox = TxtBatchUrls.Visibility == Visibility.Visible;
            string raw = isMultiBox ? TxtBatchUrls.Text : TxtUrl.Text;
            var lines = raw.Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries);
            if (lines.Length == 0)
            {
                AppendLog("⚠️ Chưa có đường dẫn nào để tải hàng loạt!");
                return;
            }

            string selectedMode = ((ComboBoxItem)CmbMode.SelectedItem)?.Tag?.ToString() ?? "single";
            string selectedEngine = ((ComboBoxItem)CmbEngine.SelectedItem)?.Tag?.ToString() ?? "yt-dlp";

            var jobs = new System.Collections.Generic.List<DownloadJob>();
            foreach (var line in lines)
            {
                string u = NormalizeUrl(line.Trim());
                if (u.StartsWith("http", StringComparison.OrdinalIgnoreCase))
                    jobs.Add(new DownloadJob(Guid.NewGuid(), u, tab, true, isMultiBox, selectedMode, selectedEngine));
            }
            EnqueueJobs(jobs);
        }

        private async Task ExecuteBatchSingleUrlAsync(string u, string tab, bool isMultiBox, string selectedMode, string selectedEngine)
        {
            if (_stopByTab.TryGetValue(tab, out bool stopped) && stopped) return;
            {

                // 1. Haokan
                if (TikTokWebView.CoreWebView2 != null && u.Contains("haokan.baidu.com", StringComparison.OrdinalIgnoreCase))
                {
                    if (u.Contains("/author/", StringComparison.OrdinalIgnoreCase))
                    {
                        await NavigateAndRunChannelScriptAsync(u, HAOKAN_CHANNEL_JS);
                        return;
                    }
                    var mHk = Regex.Match(u, @"[?&]vid=(\d+)");
                    if (mHk.Success)
                    {
                        await TikTokWebView.CoreWebView2.ExecuteScriptAsync(BuildHaokanSingleJs(mHk.Groups[1].Value));
                        await Task.Delay(1200);
                        return;
                    }
                }

                // 2. Instagram Profile / Channel
                if (TikTokWebView.CoreWebView2 != null && u.Contains("instagram.com/", StringComparison.OrdinalIgnoreCase))
                {
                    if (!Regex.IsMatch(u, @"/(?:reel|p|tv|stories|explore)/", RegexOptions.IgnoreCase))
                    {
                        await NavigateAndRunChannelScriptAsync(u, IG_CHANNEL_JS);
                        return;
                    }
                }

                // 3. Bilibili
                if (TikTokWebView.CoreWebView2 != null && u.Contains("bilibili.com", StringComparison.OrdinalIgnoreCase))
                {
                    if (u.Contains("space.bilibili.com/", StringComparison.OrdinalIgnoreCase))
                    {
                        await NavigateAndRunChannelScriptAsync(u, BILI_CHANNEL_JS);
                        return;
                    }
                    var mBili = Regex.Match(u, @"/(?:en/)?video/(BV[a-zA-Z0-9]+)");
                    if (mBili.Success)
                    {
                        await TikTokWebView.CoreWebView2.ExecuteScriptAsync(BuildBiliSingleJs(mBili.Groups[1].Value));
                        await Task.Delay(1500);
                        return;
                    }
                }

                // 4. Xiaohongshu / RedNote
                if (TikTokWebView.CoreWebView2 != null && (u.Contains("xiaohongshu.com", StringComparison.OrdinalIgnoreCase) || u.Contains("rednote.com", StringComparison.OrdinalIgnoreCase)))
                {
                    var mXhsNote = Regex.Match(u, @"/(?:explore|discovery/item|item|user/profile/[a-zA-Z0-9]+)/([a-fA-Z0-9]{24})");
                    if (!mXhsNote.Success && (u.Contains("/user/profile/") || u.Contains("/board/")))
                    {
                        await NavigateAndRunChannelScriptAsync(u, XHS_CHANNEL_JS);
                        return;
                    }
                    if (mXhsNote.Success)
                    {
                        string noteId = mXhsNote.Groups[1].Value;
                        string escapedUrl = u.Replace("\\", "\\\\").Replace("'", "\\'");
                        string js = $@"(async () => {{
                            let found = '';
                            try {{
                                const r = await fetch('{escapedUrl}', {{ credentials: 'include' }});
                                const h = await r.text();
                                const mKey = h.match(/""originVideoKey""\s*:\s*""([^""]+)""/);
                                if (mKey) found = 'https://sns-video-bd.xhscdn.com/' + mKey[1].replace(/\\u002F/g, '/').replace(/^\/+/, '');
                                if (!found) {{
                                    const mBackup = h.match(/""backupUrls""\s*:\s*\[\s*""([^""]+)""/);
                                    if (mBackup) found = mBackup[1].replace(/\\u002F/g, '/').replace('http://', 'https://');
                                }}
                                if (!found) {{
                                    const mMaster = h.match(/""masterUrl""\s*:\s*""([^""]+)""/);
                                    if (mMaster) found = mMaster[1].replace(/\\u002F/g, '/').replace('http://', 'https://');
                                }}
                            }} catch (e) {{}}
                            window.chrome.webview.postMessage(JSON.stringify({{ type: 'xhs_single', id: '{noteId}', url: found }}));
                        }})();";
                        await TikTokWebView.CoreWebView2.ExecuteScriptAsync(js);
                        await Task.Delay(1200);
                        return;
                    }
                }

                // 5. Douyin
                if (TikTokWebView.CoreWebView2 != null && u.Contains("douyin.com", StringComparison.OrdinalIgnoreCase))
                {
                    if (u.Contains("douyin.com/user/", StringComparison.OrdinalIgnoreCase))
                    {
                        await NavigateAndRunChannelScriptAsync(u, DOUYIN_BATCH_JS);
                        return;
                    }
                    var mId = Regex.Match(u, @"/video/(\d+)");
                    if (mId.Success)
                    {
                        string awemeId = mId.Groups[1].Value;
                        string js = $@"(async () => {{
                            let found = '';
                            try {{
                                const r = await fetch('https://www.douyin.com/aweme/v1/web/aweme/detail/?aweme_id={awemeId}&device_platform=webapp&aid=6383&channel=channel_pc_web', {{ headers: {{ 'accept': 'application/json, text/plain, */*' }}, credentials: 'include' }});
                                const d = await r.json();
                                const v = d?.aweme_detail?.video?.play_addr?.url_list?.[0];
                                if (v) found = v.replace('http://', 'https://');
                            }} catch (e) {{}}
                            window.chrome.webview.postMessage(JSON.stringify({{ type: 'douyin_single', id: '{awemeId}', url: found }}));
                        }})();";
                        await TikTokWebView.CoreWebView2.ExecuteScriptAsync(js);
                        await Task.Delay(1200);
                        return;
                    }
                }

                // 5b. Kuaishou
                if (TikTokWebView.CoreWebView2 != null && u.Contains("kuaishou.com", StringComparison.OrdinalIgnoreCase))
                {
                    if (u.Contains("/profile/", StringComparison.OrdinalIgnoreCase))
                    {
                        await NavigateAndRunChannelScriptAsync(u, KUAISHOU_CHANNEL_JS);
                        return;
                    }
                    TikTokWebView.CoreWebView2.Navigate(u);
                    await Task.Delay(3000);
                    await TikTokWebView.CoreWebView2.ExecuteScriptAsync(BuildKuaishouSingleJs(u));
                    await Task.Delay(1200);
                    return;
                }

                // 5c. Xigua / Toutiao / Weibo channels
                if (TikTokWebView.CoreWebView2 != null && (u.Contains("toutiao.com/c/user/", StringComparison.OrdinalIgnoreCase) || u.Contains("ixigua.com/home/", StringComparison.OrdinalIgnoreCase) || u.Contains("ixigua.com/c/user/", StringComparison.OrdinalIgnoreCase) || u.Contains("ixigua.com/dx/user/", StringComparison.OrdinalIgnoreCase) || u.Contains("ixigua.com/user/", StringComparison.OrdinalIgnoreCase) || u.Contains("ixigua.com/space/", StringComparison.OrdinalIgnoreCase)))
                {
                    string chUrl = u;
                    if (chUrl.Contains("toutiao.com/c/user/", StringComparison.OrdinalIgnoreCase) && !chUrl.Contains("tab=video", StringComparison.OrdinalIgnoreCase))
                        chUrl = chUrl.Split('?')[0].TrimEnd('/') + "/?tab=video";
                    await NavigateAndRunBgChannelScriptAsync(chUrl, XIGUA_CHANNEL_JS);
                    return;
                }
                if (TikTokWebView.CoreWebView2 != null && u.Contains("weibo.com/u/", StringComparison.OrdinalIgnoreCase) && !u.Contains("/tv/"))
                {
                    await NavigateAndRunChannelScriptAsync(u, WEIBO_CHANNEL_JS);
                    return;
                }

                // 6. YouTube, TikTok & các nền tảng khác qua social_engine
                string targetTab = tab;
                string forceEngine = "";
                if (u.Contains("youtube.com", StringComparison.OrdinalIgnoreCase) || u.Contains("youtu.be", StringComparison.OrdinalIgnoreCase))
                {
                    targetTab = "youtube";
                    forceEngine = "yt-dlp";
                }
                else if (u.Contains("tiktok.com", StringComparison.OrdinalIgnoreCase))
                {
                    targetTab = "tiktok";
                    forceEngine = "tikwm-tiktok";
                }
                else if (u.Contains("instagram.com", StringComparison.OrdinalIgnoreCase))
                {
                    targetTab = "gallery";
                    forceEngine = "yt-dlp";
                }
                else if (u.Contains("ixigua.com", StringComparison.OrdinalIgnoreCase) || u.Contains("toutiao.com", StringComparison.OrdinalIgnoreCase))
                {
                    targetTab = "xigua";
                    forceEngine = "yt-dlp";
                }
                else if (u.Contains("weibo.com", StringComparison.OrdinalIgnoreCase))
                {
                    targetTab = "weibo";
                    forceEngine = "yt-dlp";
                }

                string forceMode;
                if (u.Contains("playlist?list=", StringComparison.OrdinalIgnoreCase))
                    forceMode = "playlist";
                else if (!isMultiBox)
                    forceMode = (u.Contains("list=", StringComparison.OrdinalIgnoreCase) && selectedMode == "playlist") ? "playlist" : "channel";
                else if (IsChannelOrProfileUrl(u))
                    forceMode = "channel";
                else
                    forceMode = selectedMode;

                await RunDownloadAsync(u, targetTab, "", forceMode, forceEngine);
                return;
            }
        }

        private async Task<string> GetEffectiveCookiesAsync(string url)
        {
            if (!string.IsNullOrEmpty(_cookiesFile) && File.Exists(_cookiesFile))
                return _cookiesFile;

            if (TikTokWebView.CoreWebView2 != null && (url.Contains("douyin.com") || url.Contains("xiaohongshu.com") || url.Contains("rednote.com") || url.Contains("xhslink.com") || url.Contains("instagram.com") || url.Contains("ixigua.com") || url.Contains("kuaishou.com") || url.Contains("weibo.com")))
            {
                try
                {
                    string[] targets = url.Contains("douyin.com")
                        ? new[] { "https://www.douyin.com" }
                        : url.Contains("instagram.com")
                            ? new[] { "https://www.instagram.com" }
                            : url.Contains("ixigua.com")
                                ? new[] { "https://www.ixigua.com", "https://m.ixigua.com" }
                                : url.Contains("kuaishou.com")
                                    ? new[] { "https://www.kuaishou.com" }
                                    : url.Contains("weibo.com")
                                        ? new[] { "https://weibo.com", "https://video.weibo.com" }
                                        : new[] { "https://www.xiaohongshu.com", "https://www.rednote.com" };
                    string tmpPath = Path.Combine(Path.GetTempPath(), "wv2_cookies.txt");
                    var lines = await Dispatcher.InvokeAsync(async () =>
                    {
                        var list = new System.Collections.Generic.List<string> { "# Netscape HTTP Cookie File" };
                        foreach (var target in targets)
                        {
                            var cookies = await TikTokWebView.CoreWebView2.CookieManager.GetCookiesAsync(target);
                            if (cookies == null) continue;
                            foreach (var c in cookies)
                            {
                                string domain = c.Domain.StartsWith(".") ? c.Domain : "." + c.Domain;
                                string secure = c.IsSecure ? "TRUE" : "FALSE";
                                long exp = c.Expires > DateTime.UtcNow ? new DateTimeOffset(c.Expires).ToUnixTimeSeconds() : 1893456000;
                                list.Add($"{domain}\tTRUE\t{c.Path}\t{secure}\t{exp}\t{c.Name}\t{c.Value}");
                            }
                        }
                        return list;
                    }).Task.Unwrap();
                    if (lines.Count > 1)
                    {
                        File.WriteAllLines(tmpPath, lines, new UTF8Encoding(false));
                        return tmpPath;
                    }
                }
                catch { }
            }
            return "";
        }

        private async Task RunDownloadAsync(string url, string tabName = "", string customDir = "", string forceMode = "", string forceEngine = "")
        {
            string tab = string.IsNullOrEmpty(tabName) ? _currentTab : tabName;
            string engine = !string.IsNullOrEmpty(forceEngine)
                ? forceEngine
                : (((ComboBoxItem)CmbEngine.SelectedItem)?.Tag?.ToString() ?? "yt-dlp");
            if (url.Contains("instagram.com/") && Regex.IsMatch(url, @"/(?:reel|tv)/", RegexOptions.IgnoreCase))
                engine = "yt-dlp";
            string mode = !string.IsNullOrEmpty(forceMode)
                ? forceMode
                : (((ComboBoxItem)CmbMode.SelectedItem)?.Tag?.ToString() ?? "single");
            if (mode == "single" && IsChannelOrProfileUrl(url))
                mode = "channel";
            bool audioOnly = ChkAudioOnly.IsChecked == true;
            string folderTab = (tab == "gallery" && url.Contains("instagram.com")) ? "instagram" : tab;
            string targetDir = string.IsNullOrEmpty(customDir) ? Path.Combine(_saveRoot, folderTab) : customDir;
            string cookies = await GetEffectiveCookiesAsync(url);

            await Task.Run(() =>
            {
                if (_stopByTab.TryGetValue(tab, out bool stopped) && stopped) return;
                Dispatcher.Invoke(() => { PbDownload.Value = 0; TxtProgressStatus.Text = $"⏳ [{tab}] Đang kết nối và chuẩn bị tải..."; });
                AppendLog($"🚀 [{tab}] Đang bắt đầu tải: {url}");
                string pyAudio = audioOnly ? "True" : "False";
                int threads = GetThreadCount();
                var psi = new ProcessStartInfo
                {
                    FileName = _pythonExe,
                    Arguments = $"-u -c \"import sys; sys.stdout.reconfigure(encoding='utf-8'); sys.stderr.reconfigure(encoding='utf-8'); sys.path.insert(0, r'{_engineDir}'); from social_engine import SocialBatchDownloader; e=SocialBatchDownloader(); u,ok,m=e.download_single_url(r'{url}', r'{targetDir}', engine='{engine}', mode='{mode}', cookies_file=r'{cookies}', audio_only={pyAudio}, max_workers={threads}, status_cb=lambda s: print('PROG:' + s, flush=True), log_cb=lambda s: print(s, flush=True)); print(('DONE_OK:' if ok else 'DONE_ERR:') + m, flush=True)\"",
                    RedirectStandardOutput = true,
                    RedirectStandardError = true,
                    StandardOutputEncoding = Encoding.UTF8,
                    StandardErrorEncoding = Encoding.UTF8,
                    UseShellExecute = false,
                    CreateNoWindow = true,
                };
                using var proc = new Process { StartInfo = psi };
                var tabList = _activeProcsByTab.GetOrAdd(tab, _ => new System.Collections.Generic.List<Process>());
                lock (tabList) { tabList.Add(proc); }

                proc.OutputDataReceived += (s, ev) =>
                {
                    if (string.IsNullOrEmpty(ev.Data)) return;
                    int progIdx = ev.Data.IndexOf("PROG:", StringComparison.Ordinal);
                    if (progIdx >= 0)
                    {
                        string prog = ev.Data.Substring(progIdx + 5).Trim();
                        Dispatcher.Invoke(() =>
                        {
                            TxtProgressStatus.Text = $"[{tab}] {prog}";
                            var m = Regex.Match(prog, @"(\d+(?:\.\d+)?)%");
                            if (m.Success && double.TryParse(m.Groups[1].Value, System.Globalization.CultureInfo.InvariantCulture, out double pct))
                                PbDownload.Value = pct;
                        });
                    }
                    else if (ev.Data.Contains("[download]") && ev.Data.Contains("%"))
                    {
                        return;
                    }
                    else if (ev.Data.StartsWith("DONE_OK:"))
                    {
                        string msg = ev.Data.Substring(8);
                        ClearTabFailed(tab);
                        Dispatcher.Invoke(() => { PbDownload.Value = 100; TxtProgressStatus.Text = $"✅ [{tab}] Hoàn thành! Lưu tại: {targetDir}"; });
                        AppendLog($"✅ [{tab}] {msg} | Thư mục: {targetDir}");
                    }
                    else if (ev.Data.StartsWith("DONE_ERR:"))
                    {
                        string msg = ev.Data.Substring(9);
                        MarkTabFailed(tab);
                        Dispatcher.Invoke(() => { TxtProgressStatus.Text = $"❌ [{tab}] Lỗi: {msg}"; });
                        AppendLog($"❌ [{tab}] Lỗi: {msg}");
                    }
                    else
                    {
                        AppendLog($"[{tab}] {ev.Data}");
                    }
                };
                proc.ErrorDataReceived += (s, ev) => { if (!string.IsNullOrEmpty(ev.Data)) AppendLog($"⚠️ [{tab}] {ev.Data}"); };
                proc.Start();
                proc.BeginOutputReadLine();
                proc.BeginErrorReadLine();
                proc.WaitForExit();
                lock (tabList) { tabList.Remove(proc); }
            });
        }

        // ==================== LIFETIME LICENSE SYSTEM ====================
        private static string GetLicenseFilePath()
        {
            string dir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "SocialDownloaderPro");
            Directory.CreateDirectory(dir);
            return Path.Combine(dir, "license.dat");
        }

        private static string GetMachineId()
        {
            string raw = $"{Environment.MachineName}|{Environment.UserName}|{Environment.ProcessorCount}";
            byte[] hash = SHA256.HashData(Encoding.UTF8.GetBytes(raw));
            return Convert.ToHexString(hash).Substring(0, 8);
        }

        private static string ComputeHmacHex8(string payload)
        {
            using var hmac = new HMACSHA256(Encoding.UTF8.GetBytes(LicenseHmacSecret));
            byte[] sig = hmac.ComputeHash(Encoding.UTF8.GetBytes(payload));
            return Convert.ToHexString(sig).Substring(0, 8);
        }

        private static bool VerifyLicenseKey(string rawKey)
        {
            if (string.IsNullOrWhiteSpace(rawKey)) return false;
            string key = rawKey.Trim().ToUpperInvariant();
            // Format: SDPRO-(VIP8|LOCK)-XXXX-XXXX-SSSSSSSS
            var m = Regex.Match(key, @"^SDPRO-(VIP8|LOCK)-([A-F0-9]{4})-([A-F0-9]{4})-([A-F0-9]{8})$");
            if (!m.Success) return false;

            string mode = m.Groups[1].Value;
            string nonce = m.Groups[2].Value + m.Groups[3].Value;
            string givenSig = m.Groups[4].Value;

            string payload = mode == "VIP8"
                ? $"VIP8|{nonce}|LIFETIME"
                : $"LOCK|{GetMachineId()}|{nonce}|LIFETIME";

            string expectedSig = ComputeHmacHex8(payload);
            return CryptographicOperations.FixedTimeEquals(
                Encoding.ASCII.GetBytes(givenSig),
                Encoding.ASCII.GetBytes(expectedSig));
        }

        private void CheckSavedLicense()
        {
            _isLicensed = false;
            try
            {
                string path = GetLicenseFilePath();
                if (File.Exists(path))
                {
                    string raw = File.ReadAllText(path, Encoding.UTF8).Trim();
                    string[] parts = raw.Split('|');
                    if (parts.Length == 3)
                    {
                        string key = parts[0].Trim();
                        string boundMch = parts[1].Trim();
                        string sig = parts[2].Trim();
                        string curMch = GetMachineId();
                        string expected = ComputeHmacHex8($"BOUND|{key}|{curMch}");
                        if (string.Equals(boundMch, curMch, StringComparison.OrdinalIgnoreCase) &&
                            CryptographicOperations.FixedTimeEquals(Encoding.ASCII.GetBytes(sig), Encoding.ASCII.GetBytes(expected)) &&
                            VerifyLicenseKey(key))
                        {
                            _isLicensed = true;
                        }
                    }
                    else if (VerifyLicenseKey(raw))
                    {
                        _isLicensed = true;
                    }
                }
            }
            catch { }
            UpdateLicenseUI();
        }

        private void UpdateLicenseUI()
        {
            if (_isLicensed)
            {
                TxtLicenseBadge.Text = "💎 Bản quyền: Vĩnh Viễn";
                TxtLicenseBadge.Foreground = new SolidColorBrush((Color)ColorConverter.ConvertFromString("#34D399"));
                BtnLicense.Content = "✅ Đã kích hoạt VIP";
                BtnLicense.Background = new SolidColorBrush((Color)ColorConverter.ConvertFromString("#059669"));
            }
            else
            {
                TxtLicenseBadge.Text = "🔒 Chưa kích hoạt Key";
                TxtLicenseBadge.Foreground = new SolidColorBrush((Color)ColorConverter.ConvertFromString("#FB7185"));
                BtnLicense.Content = "🔑 Kích hoạt Bản quyền";
                BtnLicense.Background = new SolidColorBrush((Color)ColorConverter.ConvertFromString("#2563EB"));
            }
        }

        private void BtnLicense_Click(object sender, RoutedEventArgs e) => ShowActivationDialog();

        private bool EnsureLicensed()
        {
            if (_isLicensed) return true;
            AppendLog("🔒 Phần mềm chưa kích hoạt bản quyền! Vui lòng nhập Key kích hoạt vĩnh viễn để tải video.");
            TxtProgressStatus.Text = "🔒 Yêu cầu nhập Key kích hoạt bản quyền để sử dụng tính năng tải.";
            ShowActivationDialog();
            return _isLicensed;
        }

        private void ShowActivationDialog()
        {
            string machineId = $"MCH-{GetMachineId()}";
            string existingKey = "";
            try
            {
                string p = GetLicenseFilePath();
                if (File.Exists(p))
                {
                    string raw = File.ReadAllText(p, Encoding.UTF8).Trim();
                    existingKey = raw.Contains('|') ? raw.Split('|')[0].Trim() : raw;
                }
            }
            catch { }

            var dlg = new Window
            {
                Title = "Kích Hoạt Bản Quyền Vĩnh Viễn — TikTok Network",
                Width = 500,
                Height = 330,
                WindowStartupLocation = WindowStartupLocation.CenterOwner,
                Owner = this,
                ResizeMode = ResizeMode.NoResize,
                Background = new SolidColorBrush((Color)ColorConverter.ConvertFromString("#0F172A"))
            };

            var root = new StackPanel { Margin = new Thickness(22, 18, 22, 18) };

            root.Children.Add(new TextBlock
            {
                Text = "🔑 Kích Hoạt Bản Quyền Phần Mềm",
                FontSize = 17,
                FontWeight = FontWeights.Bold,
                Foreground = new SolidColorBrush((Color)ColorConverter.ConvertFromString("#38BDF8")),
                Margin = new Thickness(0, 0, 0, 4)
            });

            root.Children.Add(new TextBlock
            {
                Text = "Nhập mã Key bản quyền để mở khóa toàn bộ chức năng tải lẻ & tải hàng loạt kênh. Key có giá trị sử dụng vĩnh viễn (không giới hạn thời gian).",
                FontSize = 12,
                Foreground = new SolidColorBrush((Color)ColorConverter.ConvertFromString("#94A3B8")),
                TextWrapping = TextWrapping.Wrap,
                Margin = new Thickness(0, 0, 0, 14)
            });

            var mchPanel = new DockPanel { Margin = new Thickness(0, 0, 0, 12) };
            var btnCopyMch = new Button
            {
                Content = "📋 Copy Mã Máy",
                Background = new SolidColorBrush((Color)ColorConverter.ConvertFromString("#1E293B")),
                Foreground = Brushes.White,
                Padding = new Thickness(10, 5, 10, 5),
                BorderThickness = new Thickness(0),
                Cursor = System.Windows.Input.Cursors.Hand
            };
            DockPanel.SetDock(btnCopyMch, Dock.Right);
            mchPanel.Children.Add(btnCopyMch);
            mchPanel.Children.Add(new TextBlock
            {
                Text = $"Mã thiết bị của máy này: {machineId}",
                FontSize = 12.5,
                FontWeight = FontWeights.SemiBold,
                Foreground = new SolidColorBrush((Color)ColorConverter.ConvertFromString("#FBBF24")),
                VerticalAlignment = VerticalAlignment.Center
            });
            root.Children.Add(mchPanel);

            string maskedKey = "";
            if (_isLicensed && !string.IsNullOrEmpty(existingKey))
            {
                var kp = existingKey.Split('-');
                maskedKey = kp.Length == 5
                    ? $"{kp[0]}-{kp[1]}-****-****-{kp[4]}"
                    : "SDPRO-****-****-****-****";
            }

            var txtKey = new TextBox
            {
                Text = _isLicensed ? maskedKey : "",
                IsReadOnly = _isLicensed,
                FontSize = 14,
                FontFamily = new FontFamily("Consolas"),
                Padding = new Thickness(10, 8, 10, 8),
                Background = new SolidColorBrush((Color)ColorConverter.ConvertFromString("#020617")),
                Foreground = Brushes.White,
                BorderBrush = new SolidColorBrush((Color)ColorConverter.ConvertFromString("#334155")),
                BorderThickness = new Thickness(1),
                Margin = new Thickness(0, 0, 0, 10)
            };
            root.Children.Add(txtKey);

            var lblFeedback = new TextBlock
            {
                Text = _isLicensed ? "✅ Phần mềm đã được kích hoạt bản quyền vĩnh viễn!" : "Vui lòng dán mã Key dạng SDPRO-xxxx-xxxx-xxxx-xxxxxxxx vào ô trên.",
                FontSize = 12,
                Foreground = new SolidColorBrush((Color)ColorConverter.ConvertFromString(_isLicensed ? "#34D399" : "#CBD5E1")),
                Margin = new Thickness(0, 0, 0, 14)
            };
            root.Children.Add(lblFeedback);

            btnCopyMch.Click += (_, _) =>
            {
                Clipboard.SetText(machineId);
                lblFeedback.Text = $"📋 Đã sao chép mã thiết bị: {machineId}";
                lblFeedback.Foreground = new SolidColorBrush((Color)ColorConverter.ConvertFromString("#38BDF8"));
            };

            var btnRow = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right };
            var btnActivate = new Button
            {
                Content = "✅ Kích Hoạt Vĩnh Viễn",
                Background = new SolidColorBrush((Color)ColorConverter.ConvertFromString("#E11D48")),
                Foreground = Brushes.White,
                FontWeight = FontWeights.Bold,
                Padding = new Thickness(16, 8, 16, 8),
                Margin = new Thickness(0, 0, 8, 0),
                BorderThickness = new Thickness(0),
                Cursor = System.Windows.Input.Cursors.Hand
            };
            var btnClose = new Button
            {
                Content = "Đóng",
                Background = new SolidColorBrush((Color)ColorConverter.ConvertFromString("#334155")),
                Foreground = Brushes.White,
                Padding = new Thickness(14, 8, 14, 8),
                BorderThickness = new Thickness(0),
                Cursor = System.Windows.Input.Cursors.Hand
            };
            btnClose.Click += (_, _) => dlg.Close();
            btnActivate.Click += (_, _) =>
            {
                string input = txtKey.Text.Trim().ToUpperInvariant();
                if (VerifyLicenseKey(input))
                {
                    string curMch = GetMachineId();
                    string boundSig = ComputeHmacHex8($"BOUND|{input}|{curMch}");
                    File.WriteAllText(GetLicenseFilePath(), $"{input}|{curMch}|{boundSig}", new UTF8Encoding(false));
                    _isLicensed = true;
                    UpdateLicenseUI();
                    AppendLog("💎 Đã kích hoạt bản quyền Vĩnh Viễn thành công! Toàn bộ tính năng tải đã được mở khóa.");
                    TxtProgressStatus.Text = "💎 Bản quyền Vĩnh Viễn đã kích hoạt!";
                    lblFeedback.Text = "🎉 Kích hoạt thành công! Bản quyền có hiệu lực vĩnh viễn.";
                    lblFeedback.Foreground = new SolidColorBrush((Color)ColorConverter.ConvertFromString("#34D399"));
                    MessageBox.Show(dlg, "Kích hoạt bản quyền Vĩnh Viễn thành công!\nBạn có thể sử dụng toàn bộ tính năng tải lẻ và tải hàng loạt không giới hạn.", "Thành công", MessageBoxButton.OK, MessageBoxImage.Information);
                    dlg.Close();
                }
                else
                {
                    lblFeedback.Text = "❌ Mã Key không hợp lệ hoặc không đúng cho thiết bị này!";
                    lblFeedback.Foreground = new SolidColorBrush((Color)ColorConverter.ConvertFromString("#FB7185"));
                }
            };

            btnRow.Children.Add(btnActivate);
            btnRow.Children.Add(btnClose);
            root.Children.Add(btnRow);

            dlg.Content = root;
            dlg.ShowDialog();
        }
    }
}
