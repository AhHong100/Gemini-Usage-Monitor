using System;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Windows.Forms;
using Microsoft.Win32;

namespace GeminiUsageMonitorEN
{
    static class Program
    {
        private static Mutex _mutex;

        [STAThread]
        static void Main()
        {
            bool createdNew;
            _mutex = new Mutex(true, "Local\\GeminiUsageMonitorEN_SingleInstance", out createdNew);
            if (!createdNew)
            {
                MessageBox.Show(
                    "Gemini Usage Monitor is already running in the system tray.",
                    "Gemini Usage Monitor",
                    MessageBoxButtons.OK,
                    MessageBoxIcon.Information
                );
                return;
            }

            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);
            Application.Run(new MonitorContext());
        }
    }

    static class NativeMethods
    {
        [StructLayout(LayoutKind.Sequential)]
        public struct RECT
        {
            public int Left;
            public int Top;
            public int Right;
            public int Bottom;
        }

        [DllImport("user32.dll")]
        public static extern IntPtr GetForegroundWindow();

        [DllImport("user32.dll", SetLastError = true, CharSet = CharSet.Auto)]
        public static extern int GetWindowText(IntPtr hWnd, StringBuilder lpString, int nMaxCount);

        [DllImport("user32.dll")]
        public static extern int GetWindowTextLength(IntPtr hWnd);

        [DllImport("user32.dll")]
        public static extern bool GetWindowRect(IntPtr hWnd, out RECT lpRect);

        [DllImport("user32.dll")]
        public static extern bool IsWindowVisible(IntPtr hWnd);

        [DllImport("user32.dll")]
        public static extern bool IsIconic(IntPtr hWnd);

        [DllImport("user32.dll")]
        public static extern uint GetWindowThreadProcessId(IntPtr hWnd, out uint lpdwProcessId);

        [DllImport("user32.dll")]
        public static extern bool SetWindowPos(IntPtr hWnd, IntPtr hWndInsertAfter, int X, int Y, int cx, int cy, uint uFlags);

        public static readonly IntPtr HWND_TOPMOST = new IntPtr(-1);
        public static readonly IntPtr HWND_NOTOPMOST = new IntPtr(-2);
        public const uint SWP_NOSIZE = 0x0001;
        public const uint SWP_NOMOVE = 0x0002;
        public const uint SWP_NOACTIVATE = 0x0010;
        public const uint SWP_SHOWWINDOW = 0x0040;
    }

    public class UsageData
    {
        public string Status = "waiting"; // ok, login_required, stale, error, waiting, refreshing
        public double? FiveHourRemaining = null;
        public double? FiveHourUsed = null;
        public string FiveHourReset = "";
        public double? WeeklyRemaining = null;
        public double? WeeklyUsed = null;
        public string WeeklyReset = "";
        public string UpdatedAt = "";
        public string Message = "Right-click tray icon -> Sign In to begin";
    }

    public class MonitorSettings
    {
        public int BarX = -1;
        public int BarY = -1;
        public int RelOffsetRight = 18;   // Distance from Gemini window's right edge
        public int RelOffsetTop = 52;     // Distance from Gemini window's top edge
        public bool BarVisible = true;
        public bool AttachToGemini = true; // Follow & hide with Gemini window (default ON)
        public bool AlwaysOnTop = false;   // Only used when AttachToGemini is OFF
        public int PollMinutes = 5;
        public bool NotifyBeforeReset = true;
    }

    public class MonitorContext : ApplicationContext
    {
        private const string AppName = "Gemini Usage Monitor";
        private const string RunKeyPath = @"Software\Microsoft\Windows\CurrentVersion\Run";
        private const string RunValueName = "GeminiUsageMonitorEN";

        private readonly string _appDir;
        private readonly string _dataDir;
        private readonly string _usageFile;
        private readonly string _settingsFile;
        private readonly string _collectorScript;

        private readonly NotifyIcon _trayIcon;
        private readonly PieWidget _widget;
        private readonly ContextMenuStrip _menu;
        private readonly System.Windows.Forms.Timer _uiTimer;
        private readonly System.Windows.Forms.Timer _pollTimer;
        private readonly System.Windows.Forms.Timer _attachTimer;
        private readonly ToolStripMenuItem _toggleBarItem;
        private readonly ToolStripMenuItem _attachItem;
        private readonly ToolStripMenuItem _alwaysOnTopItem;
        private readonly ToolStripMenuItem _autostartItem;

        private MonitorSettings _settings = new MonitorSettings();
        private UsageData _usage = new UsageData();
        private bool _isPolling = false;
        private bool _isLoggingIn = false;
        private bool _userDragging = false;
        private bool _menuOpen = false;
        private IntPtr _lastGeminiHwnd = IntPtr.Zero;
        private string _lastNotifiedResetKey = "";

        public MonitorContext()
        {
            _appDir = AppDomain.CurrentDomain.BaseDirectory;
            _dataDir = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "GeminiUsageMonitorEN"
            );
            Directory.CreateDirectory(_dataDir);

            _usageFile = Path.Combine(_dataDir, "usage.json");
            _settingsFile = Path.Combine(_dataDir, "settings.json");
            _collectorScript = Path.Combine(_appDir, "collector.js");

            LoadSettings();
            LoadUsage();

            _menu = new ContextMenuStrip();
            ToolStripMenuItem refreshItem = new ToolStripMenuItem("Refresh Now", null, delegate { TriggerRefresh(); });
            _toggleBarItem = new ToolStripMenuItem("Show Pie Widget", null, ToggleWidget) { Checked = _settings.BarVisible };
            _attachItem = new ToolStripMenuItem("Attach to Gemini Window", null, ToggleAttach) { Checked = _settings.AttachToGemini };
            _alwaysOnTopItem = new ToolStripMenuItem("Always on Top (when unattached)", null, ToggleAlwaysOnTop) { Checked = _settings.AlwaysOnTop };
            ToolStripMenuItem loginItem = new ToolStripMenuItem("Sign In / Switch Google Account", null, delegate { ShowLoginWindow(); });
            ToolStripMenuItem openPageItem = new ToolStripMenuItem("Open Gemini Usage Page", null, delegate { OpenUsagePage(); });
            ToolStripMenuItem resetPosItem = new ToolStripMenuItem("Reset Widget Position", null, delegate { ResetWidgetPosition(); });
            _autostartItem = new ToolStripMenuItem("Start with Windows", null, ToggleAutostart) { Checked = IsAutostartEnabled() };
            ToolStripMenuItem openDataItem = new ToolStripMenuItem("Open Data Folder", null, delegate { OpenDataFolder(); });
            ToolStripMenuItem exitItem = new ToolStripMenuItem("Exit", null, ExitApp);

            _menu.Opening += delegate { _menuOpen = true; };
            _menu.Closed += delegate { _menuOpen = false; };

            _menu.Items.Add(refreshItem);
            _menu.Items.Add(_toggleBarItem);
            _menu.Items.Add(new ToolStripSeparator());
            _menu.Items.Add(_attachItem);
            _menu.Items.Add(_alwaysOnTopItem);
            _menu.Items.Add(resetPosItem);
            _menu.Items.Add(new ToolStripSeparator());
            _menu.Items.Add(loginItem);
            _menu.Items.Add(openPageItem);
            _menu.Items.Add(new ToolStripSeparator());
            _menu.Items.Add(_autostartItem);
            _menu.Items.Add(openDataItem);
            _menu.Items.Add(new ToolStripSeparator());
            _menu.Items.Add(exitItem);

            _widget = new PieWidget(_settings, _menu, OnWidgetMoved, TriggerRefresh, ShowLoginWindow, delegate(bool d) { _userDragging = d; }, delegate { ExitApp(null, EventArgs.Empty); });
            _widget.TopMost = !_settings.AttachToGemini && _settings.AlwaysOnTop;

            _trayIcon = new NotifyIcon
            {
                Icon = CreateTrayIcon(null),
                Text = "Gemini Usage Monitor",
                ContextMenuStrip = _menu,
                Visible = true
            };
            _trayIcon.DoubleClick += delegate { ToggleWidget(null, EventArgs.Empty); };

            UpdateUI();

            if (_settings.BarVisible && !_settings.AttachToGemini)
            {
                _widget.Show();
            }

            _uiTimer = new System.Windows.Forms.Timer { Interval = 5000 };
            _uiTimer.Tick += delegate
            {
                LoadUsage();
                UpdateUI();
            };
            _uiTimer.Start();

            int intervalMs = Math.Max(1, _settings.PollMinutes) * 60 * 1000;
            _pollTimer = new System.Windows.Forms.Timer { Interval = intervalMs };
            _pollTimer.Tick += delegate { TriggerRefresh(); };
            _pollTimer.Start();

            _attachTimer = new System.Windows.Forms.Timer { Interval = 250 };
            _attachTimer.Tick += delegate { SyncWithGeminiWindow(); };
            _attachTimer.Start();

            System.Windows.Forms.Timer bootTimer = new System.Windows.Forms.Timer { Interval = 1500 };
            bootTimer.Tick += delegate
            {
                bootTimer.Stop();
                bootTimer.Dispose();
                TriggerRefresh();
            };
            bootTimer.Start();
        }

        private void SyncWithGeminiWindow()
        {
            if (!_settings.BarVisible)
            {
                if (_widget.Visible) _widget.Hide();
                return;
            }

            if (!_settings.AttachToGemini)
            {
                if (_widget.TopMost != _settings.AlwaysOnTop)
                    _widget.TopMost = _settings.AlwaysOnTop;
                if (!_widget.Visible) _widget.Show();
                return;
            }

            if (_userDragging || _menuOpen) return;

            IntPtr fg = NativeMethods.GetForegroundWindow();
            if (fg == IntPtr.Zero) return;

            // Keep visible while interacting with our own widget
            if (fg == _widget.Handle)
            {
                return;
            }

            if (IsGeminiWindow(fg))
            {
                _lastGeminiHwnd = fg;
                NativeMethods.RECT rect;
                if (NativeMethods.GetWindowRect(fg, out rect) && !NativeMethods.IsIconic(fg))
                {
                    int targetX = rect.Right - _widget.Width - _settings.RelOffsetRight;
                    int targetY = rect.Top + _settings.RelOffsetTop;

                    // Keep inside screen working area
                    Screen scr = Screen.FromHandle(fg);
                    if (scr != null)
                    {
                        Rectangle wa = scr.WorkingArea;
                        if (targetX < wa.Left) targetX = wa.Left + 8;
                        if (targetY < wa.Top) targetY = wa.Top + 8;
                        if (targetX + _widget.Width > wa.Right) targetX = wa.Right - _widget.Width - 8;
                        if (targetY + _widget.Height > wa.Bottom) targetY = wa.Bottom - _widget.Height - 8;
                    }

                    if (!_widget.Visible)
                    {
                        _widget.Location = new Point(targetX, targetY);
                        _widget.Show();
                    }
                    else if (_widget.Left != targetX || _widget.Top != targetY)
                    {
                        _widget.Location = new Point(targetX, targetY);
                    }

                    // Sit right above Gemini without stealing focus
                    NativeMethods.SetWindowPos(
                        _widget.Handle,
                        NativeMethods.HWND_TOPMOST,
                        targetX,
                        targetY,
                        0,
                        0,
                        NativeMethods.SWP_NOSIZE | NativeMethods.SWP_NOACTIVATE | NativeMethods.SWP_SHOWWINDOW
                    );
                }
            }
            else
            {
                // User clicked another window -> hide with Gemini immediately
                if (_widget.Visible)
                {
                    _widget.TopMost = false;
                    _widget.Hide();
                }
            }
        }

        private bool IsGeminiWindow(IntPtr hWnd)
        {
            if (hWnd == IntPtr.Zero || !NativeMethods.IsWindowVisible(hWnd)) return false;

            int len = NativeMethods.GetWindowTextLength(hWnd);
            string title = "";
            if (len > 0)
            {
                StringBuilder sb = new StringBuilder(len + 1);
                NativeMethods.GetWindowText(hWnd, sb, sb.Capacity);
                title = sb.ToString();
            }

            if (title.IndexOf("Gemini Usage Monitor", StringComparison.OrdinalIgnoreCase) >= 0)
                return false;

            if (title.IndexOf("Gemini", StringComparison.OrdinalIgnoreCase) >= 0)
                return true;

            try
            {
                uint pid;
                NativeMethods.GetWindowThreadProcessId(hWnd, out pid);
                if (pid > 0)
                {
                    using (Process p = Process.GetProcessById((int)pid))
                    {
                        if (p.ProcessName.IndexOf("gemini", StringComparison.OrdinalIgnoreCase) >= 0)
                            return true;
                    }
                }
            }
            catch { }

            return false;
        }

        private void OnWidgetMoved()
        {
            if (_settings.AttachToGemini && _lastGeminiHwnd != IntPtr.Zero)
            {
                NativeMethods.RECT rect;
                if (NativeMethods.GetWindowRect(_lastGeminiHwnd, out rect))
                {
                    _settings.RelOffsetRight = rect.Right - (_widget.Left + _widget.Width);
                    _settings.RelOffsetTop = _widget.Top - rect.Top;
                }
            }
            else
            {
                _settings.BarX = _widget.Left;
                _settings.BarY = _widget.Top;
            }
            SaveSettings();
        }

        private void ResetWidgetPosition()
        {
            _settings.RelOffsetRight = 18;
            _settings.RelOffsetTop = 52;
            _widget.ResetPosition();
            SaveSettings();
        }

        private void ToggleWidget(object sender, EventArgs e)
        {
            _settings.BarVisible = !_settings.BarVisible;
            _toggleBarItem.Checked = _settings.BarVisible;
            if (!_settings.BarVisible)
            {
                _widget.Hide();
            }
            else if (!_settings.AttachToGemini)
            {
                _widget.Show();
            }
            SaveSettings();
        }

        private void ToggleAttach(object sender, EventArgs e)
        {
            _settings.AttachToGemini = !_settings.AttachToGemini;
            _attachItem.Checked = _settings.AttachToGemini;
            if (!_settings.AttachToGemini)
            {
                _widget.TopMost = _settings.AlwaysOnTop;
                if (_settings.BarVisible && !_widget.Visible) _widget.Show();
            }
            else
            {
                SyncWithGeminiWindow();
            }
            SaveSettings();
        }

        private void ToggleAlwaysOnTop(object sender, EventArgs e)
        {
            _settings.AlwaysOnTop = !_settings.AlwaysOnTop;
            _alwaysOnTopItem.Checked = _settings.AlwaysOnTop;
            if (!_settings.AttachToGemini)
            {
                _widget.TopMost = _settings.AlwaysOnTop;
            }
            SaveSettings();
        }

        private void OpenUsagePage()
        {
            try
            {
                Process.Start(new ProcessStartInfo
                {
                    FileName = "https://gemini.google.com/usage",
                    UseShellExecute = true
                });
            }
            catch { }
        }

        private void OpenDataFolder()
        {
            try
            {
                Process.Start(new ProcessStartInfo
                {
                    FileName = _dataDir,
                    UseShellExecute = true
                });
            }
            catch { }
        }

        private bool IsAutostartEnabled()
        {
            try
            {
                using (RegistryKey key = Registry.CurrentUser.OpenSubKey(RunKeyPath, false))
                {
                    if (key == null) return false;
                    object val = key.GetValue(RunValueName);
                    return val != null && !string.IsNullOrEmpty(val.ToString());
                }
            }
            catch { return false; }
        }

        private void ToggleAutostart(object sender, EventArgs e)
        {
            try
            {
                using (RegistryKey key = Registry.CurrentUser.OpenSubKey(RunKeyPath, true))
                {
                    if (key == null) return;
                    if (IsAutostartEnabled())
                    {
                        key.DeleteValue(RunValueName, false);
                        _autostartItem.Checked = false;
                    }
                    else
                    {
                        string exePath = Application.ExecutablePath;
                        key.SetValue(RunValueName, "\"" + exePath + "\"");
                        _autostartItem.Checked = true;
                    }
                }
            }
            catch (Exception ex)
            {
                MessageBox.Show("Could not update startup setting:\n" + ex.Message, AppName, MessageBoxButtons.OK, MessageBoxIcon.Warning);
            }
        }

        public void ShowLoginWindow()
        {
            if (_isLoggingIn) return;
            if (!File.Exists(_collectorScript))
            {
                MessageBox.Show("collector.js was not found next to GeminiUsageMonitor.exe.", AppName, MessageBoxButtons.OK, MessageBoxIcon.Error);
                return;
            }

            _isLoggingIn = true;
            _widget.SetBusyText("SIGN IN");
            ThreadPool.QueueUserWorkItem(delegate
            {
                try
                {
                    ProcessStartInfo psi = new ProcessStartInfo
                    {
                        FileName = FindNodeExe(),
                        Arguments = "\"" + _collectorScript + "\" --login",
                        UseShellExecute = false,
                        CreateNoWindow = true,
                        WorkingDirectory = _appDir
                    };
                    using (Process p = Process.Start(psi))
                    {
                        if (p != null) p.WaitForExit();
                    }
                }
                catch { }
                finally
                {
                    _isLoggingIn = false;
                    try
                    {
                        _widget.BeginInvoke((MethodInvoker)delegate
                        {
                            TriggerRefresh();
                        });
                    }
                    catch { }
                }
            });
        }

        public void TriggerRefresh()
        {
            if (_isPolling || _isLoggingIn) return;
            if (!File.Exists(_collectorScript)) return;

            _isPolling = true;
            _widget.SetBusyText("SYNC...");

            ThreadPool.QueueUserWorkItem(delegate
            {
                try
                {
                    ProcessStartInfo psi = new ProcessStartInfo
                    {
                        FileName = FindNodeExe(),
                        Arguments = "\"" + _collectorScript + "\"",
                        UseShellExecute = false,
                        CreateNoWindow = true,
                        WorkingDirectory = _appDir
                    };
                    using (Process p = Process.Start(psi))
                    {
                        if (p != null) p.WaitForExit(60000);
                    }
                }
                catch { }
                finally
                {
                    _isPolling = false;
                    try
                    {
                        _widget.BeginInvoke((MethodInvoker)delegate
                        {
                            LoadUsage();
                            UpdateUI();
                        });
                    }
                    catch { }
                }
            });
        }

        private string FindNodeExe()
        {
            string pfNode = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "nodejs", "node.exe");
            if (File.Exists(pfNode)) return pfNode;
            return "node";
        }

        private void UpdateUI()
        {
            _widget.UpdateUsage(_usage);

            double? primaryPct = _usage.FiveHourRemaining;
            Icon oldIcon = _trayIcon.Icon;
            _trayIcon.Icon = CreateTrayIcon(primaryPct);
            if (oldIcon != null) oldIcon.Dispose();

            string tip;
            if (_usage.Status == "login_required")
            {
                tip = "Gemini Usage Monitor\nSign in required (right-click menu)";
            }
            else if (_usage.FiveHourRemaining.HasValue)
            {
                tip = string.Format("Gemini NOW\n{0}% remaining", Math.Round(_usage.FiveHourRemaining.Value));
            }
            else
            {
                tip = "Gemini Usage Monitor\n" + (_usage.Message ?? "Waiting for data");
            }
            if (tip.Length > 63) tip = tip.Substring(0, 63);
            _trayIcon.Text = tip;

            CheckResetNotification();
        }

        private void CheckResetNotification()
        {
            if (!_settings.NotifyBeforeReset || _usage.Status != "ok") return;
            if (!_usage.FiveHourRemaining.HasValue || _usage.FiveHourRemaining.Value <= 0) return;
            if (string.IsNullOrEmpty(_usage.FiveHourReset)) return;

            Match m = Regex.Match(_usage.FiveHourReset, @"(\d+)\s*m", RegexOptions.IgnoreCase);
            bool hasHours = Regex.IsMatch(_usage.FiveHourReset, @"(\d+)\s*h", RegexOptions.IgnoreCase);
            if (m.Success && !hasHours)
            {
                int mins;
                if (int.TryParse(m.Groups[1].Value, out mins) && mins > 0 && mins <= 30)
                {
                    string key = DateTime.Now.ToString("yyyy-MM-dd-HH") + "-" + mins / 15;
                    if (key != _lastNotifiedResetKey)
                    {
                        _lastNotifiedResetKey = key;
                        _trayIcon.ShowBalloonTip(
                            5000,
                            "Gemini Quota Reset Soon",
                            string.Format("5h quota resets in ~{0} min ({1:0}% left).", mins, _usage.FiveHourRemaining.Value),
                            ToolTipIcon.Info
                        );
                    }
                }
            }
        }

        private Icon CreateTrayIcon(double? remainingPct)
        {
            using (Bitmap bmp = new Bitmap(32, 32))
            using (Graphics g = Graphics.FromImage(bmp))
            {
                g.SmoothingMode = SmoothingMode.AntiAlias;
                g.Clear(Color.Transparent);

                Color accent = Color.FromArgb(110, 125, 145);
                if (remainingPct.HasValue)
                {
                    double p = remainingPct.Value;
                    if (p <= 15) accent = Color.FromArgb(239, 68, 68);
                    else if (p <= 40) accent = Color.FromArgb(245, 158, 11);
                    else accent = Color.FromArgb(16, 185, 129);
                }

                using (SolidBrush bg = new SolidBrush(Color.FromArgb(24, 28, 36)))
                {
                    g.FillEllipse(bg, 1, 1, 30, 30);
                }
                using (Pen ring = new Pen(Color.FromArgb(60, 255, 255, 255), 3))
                {
                    g.DrawEllipse(ring, 3, 3, 26, 26);
                }
                if (remainingPct.HasValue)
                {
                    float sweep = (float)Math.Max(0, Math.Min(100, remainingPct.Value)) * 3.6f;
                    using (Pen arc = new Pen(accent, 3.2f))
                    {
                        g.DrawArc(arc, 3, 3, 26, 26, -90, sweep);
                    }
                }

                string txt = remainingPct.HasValue ? Math.Round(remainingPct.Value).ToString() : "G";
                float fontSize = txt.Length >= 3 ? 8.5f : (txt.Length == 2 ? 10f : 12f);
                using (Font f = new Font("Segoe UI", fontSize, FontStyle.Bold))
                using (SolidBrush tb = new SolidBrush(Color.White))
                {
                    StringFormat sf = new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center };
                    g.DrawString(txt, f, tb, new RectangleF(0, 1, 32, 31), sf);
                }

                IntPtr hIcon = bmp.GetHicon();
                return (Icon)Icon.FromHandle(hIcon).Clone();
            }
        }

        private void LoadUsage()
        {
            if (!File.Exists(_usageFile)) return;
            try
            {
                string json = File.ReadAllText(_usageFile);
                UsageData d = new UsageData();
                d.Status = ReadJsonString(json, "status") ?? "waiting";
                d.FiveHourRemaining = ReadJsonDouble(json, "fiveHourRemaining");
                d.FiveHourUsed = ReadJsonDouble(json, "fiveHourUsed");
                d.FiveHourReset = ReadJsonString(json, "fiveHourReset") ?? "";
                d.WeeklyRemaining = ReadJsonDouble(json, "weeklyRemaining");
                d.WeeklyUsed = ReadJsonDouble(json, "weeklyUsed");
                d.WeeklyReset = ReadJsonString(json, "weeklyReset") ?? "";
                d.UpdatedAt = ReadJsonString(json, "updatedAt") ?? "";
                d.Message = ReadJsonString(json, "message") ?? "";
                _usage = d;
            }
            catch { }
        }

        private void LoadSettings()
        {
            if (!File.Exists(_settingsFile)) return;
            try
            {
                string json = File.ReadAllText(_settingsFile);
                double? x = ReadJsonDouble(json, "barX");
                double? y = ReadJsonDouble(json, "barY");
                double? rr = ReadJsonDouble(json, "relOffsetRight");
                double? rt = ReadJsonDouble(json, "relOffsetTop");
                double? poll = ReadJsonDouble(json, "pollMinutes");
                string vis = ReadJsonBool(json, "barVisible");
                string attach = ReadJsonBool(json, "attachToGemini");
                string aot = ReadJsonBool(json, "alwaysOnTop");
                string notify = ReadJsonBool(json, "notifyBeforeReset");

                if (x.HasValue) _settings.BarX = (int)x.Value;
                if (y.HasValue) _settings.BarY = (int)y.Value;
                if (rr.HasValue) _settings.RelOffsetRight = (int)rr.Value;
                if (rt.HasValue) _settings.RelOffsetTop = (int)rt.Value;
                if (poll.HasValue && poll.Value >= 1) _settings.PollMinutes = (int)poll.Value;
                if (vis != null) _settings.BarVisible = (vis == "true");
                if (attach != null) _settings.AttachToGemini = (attach == "true");
                if (aot != null) _settings.AlwaysOnTop = (aot == "true");
                if (notify != null) _settings.NotifyBeforeReset = (notify == "true");
            }
            catch { }
        }

        private void SaveSettings()
        {
            try
            {
                string json = string.Format(
                    "{{\n  \"barX\": {0},\n  \"barY\": {1},\n  \"relOffsetRight\": {2},\n  \"relOffsetTop\": {3},\n  \"barVisible\": {4},\n  \"attachToGemini\": {5},\n  \"alwaysOnTop\": {6},\n  \"pollMinutes\": {7},\n  \"notifyBeforeReset\": {8}\n}}\n",
                    _settings.BarX,
                    _settings.BarY,
                    _settings.RelOffsetRight,
                    _settings.RelOffsetTop,
                    _settings.BarVisible ? "true" : "false",
                    _settings.AttachToGemini ? "true" : "false",
                    _settings.AlwaysOnTop ? "true" : "false",
                    _settings.PollMinutes,
                    _settings.NotifyBeforeReset ? "true" : "false"
                );
                File.WriteAllText(_settingsFile, json);
            }
            catch { }
        }

        private static string ReadJsonString(string json, string key)
        {
            Match m = Regex.Match(json, "\"" + Regex.Escape(key) + "\"\\s*:\\s*\"((?:\\\\.|[^\"\\\\])*)\"");
            if (!m.Success) return null;
            return Regex.Unescape(m.Groups[1].Value);
        }

        private static double? ReadJsonDouble(string json, string key)
        {
            Match m = Regex.Match(json, "\"" + Regex.Escape(key) + "\"\\s*:\\s*(-?\\d+(?:\\.\\d+)?)");
            if (!m.Success) return null;
            double v;
            if (double.TryParse(m.Groups[1].Value, System.Globalization.NumberStyles.Any, System.Globalization.CultureInfo.InvariantCulture, out v))
                return v;
            return null;
        }

        private static string ReadJsonBool(string json, string key)
        {
            Match m = Regex.Match(json, "\"" + Regex.Escape(key) + "\"\\s*:\\s*(true|false)");
            return m.Success ? m.Groups[1].Value : null;
        }

        private void ExitApp(object sender, EventArgs e)
        {
            _uiTimer.Stop();
            _pollTimer.Stop();
            _attachTimer.Stop();
            _trayIcon.Visible = false;
            _widget.Close();
            Application.Exit();
        }
    }

    public class PieWidget : Form
    {
        private readonly MonitorSettings _settings;
        private readonly Action _onPositionChanged;
        private readonly Action _onRefreshClick;
        private readonly Action _onLoginClick;
        private readonly Action<bool> _onDragStateChanged;
        private readonly Action _onCloseClick;
        private bool _hoverClose = false;

        private UsageData _usage = new UsageData();
        private string _busyText = null;
        private bool _dragging = false;
        private Point _dragStart;

        public PieWidget(
            MonitorSettings settings,
            ContextMenuStrip menu,
            Action onPositionChanged,
            Action onRefreshClick,
            Action onLoginClick,
            Action<bool> onDragStateChanged, Action onCloseClick)
        {
            _settings = settings;
            _onPositionChanged = onPositionChanged;
            _onRefreshClick = onRefreshClick;
            _onLoginClick = onLoginClick;
            _onDragStateChanged = onDragStateChanged;
            _onCloseClick = onCloseClick;

            FormBorderStyle = FormBorderStyle.None;
            ShowInTaskbar = false;
            TopMost = false;
            DoubleBuffered = true;
            Width = 104;
            Height = 104;
            BackColor = Color.FromArgb(20, 24, 33);
            Opacity = 1.0; // Solid opaque card so background text never bleeds through
            Cursor = Cursors.SizeAll;
            ContextMenuStrip = menu;

            ApplyRoundedRegion(18);

            ToolTip tip = new ToolTip();
            tip.SetToolTip(this, "Drag to reposition | Double-click to refresh | Right-click for menu");

            if (_settings.BarX >= 0 && _settings.BarY >= 0)
            {
                Location = new Point(_settings.BarX, _settings.BarY);
            }
            else
            {
                ResetPosition();
            }

            MouseDown += WidgetMouseDown;
            MouseMove += WidgetMouseMove;
            MouseUp += WidgetMouseUp;
            DoubleClick += delegate
            {
                if (_usage.Status == "login_required") _onLoginClick();
                else _onRefreshClick();
            };
        }

        private void ApplyRoundedRegion(int radius)
        {
            using (GraphicsPath path = new GraphicsPath())
            {
                int d = radius * 2;
                path.AddArc(0, 0, d, d, 180, 90);
                path.AddArc(Width - d, 0, d, d, 270, 90);
                path.AddArc(Width - d, Height - d, d, d, 0, 90);
                path.AddArc(0, Height - d, d, d, 90, 90);
                path.CloseFigure();
                Region = new Region(path);
            }
        }

        protected override bool ShowWithoutActivation
        {
            get { return true; }
        }

        public void ResetPosition()
        {
            Rectangle wa = Screen.PrimaryScreen.WorkingArea;
            Location = new Point(wa.Right - Width - 18, wa.Bottom - Height - 18);
            _settings.BarX = Left;
            _settings.BarY = Top;
        }

        public void SetBusyText(string text)
        {
            _busyText = text;
            Invalidate();
        }

        public void UpdateUsage(UsageData data)
        {
            _usage = data ?? new UsageData();
            _busyText = null;

            int targetW = 104;
            int targetH = 104;
            if (Width != targetW || Height != targetH)
            {
                Width = targetW;
                Height = targetH;
                ApplyRoundedRegion(18);
            }
            Invalidate();
        }

        private Rectangle CloseButtonRect
        {
            get { return new Rectangle(Width - 22, 5, 16, 16); }
        }

        private void WidgetMouseDown(object sender, MouseEventArgs e)
        {
            if (e.Button == MouseButtons.Left)
            {
                if (CloseButtonRect.Contains(e.Location))
                {
                    if (_onCloseClick != null) _onCloseClick();
                    return;
                }
                _dragging = true;
                _dragStart = e.Location;
                if (_onDragStateChanged != null) _onDragStateChanged(true);
            }
        }

        private void WidgetMouseMove(object sender, MouseEventArgs e)
        {
            bool h = CloseButtonRect.Contains(e.Location);
            if (h != _hoverClose)
            {
                _hoverClose = h;
                Cursor = h ? Cursors.Hand : Cursors.SizeAll;
                Invalidate();
            }
            if (_dragging)
            {
                Location = new Point(Left + e.X - _dragStart.X, Top + e.Y - _dragStart.Y);
            }
        }

        private void WidgetMouseUp(object sender, MouseEventArgs e)
        {
            if (_dragging)
            {
                _dragging = false;
                if (_onDragStateChanged != null) _onDragStateChanged(false);
                if (_onPositionChanged != null) _onPositionChanged();
            }
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            Graphics g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.TextRenderingHint = System.Drawing.Text.TextRenderingHint.ClearTypeGridFit;

            // Subtle crisp rounded border
            using (GraphicsPath borderPath = new GraphicsPath())
            {
                int r = 17;
                int d = r * 2;
                borderPath.AddArc(1, 1, d, d, 180, 90);
                borderPath.AddArc(Width - d - 2, 1, d, d, 270, 90);
                borderPath.AddArc(Width - d - 2, Height - d - 2, d, d, 0, 90);
                borderPath.AddArc(1, Height - d - 2, d, d, 90, 90);
                borderPath.CloseFigure();
                using (Pen borderPen = new Pen(Color.FromArgb(80, 148, 163, 184), 1.5f))
                {
                    g.DrawPath(borderPen, borderPath);
                }
            }

            // Tiny status dot in top-left corner
            Color dotColor = _busyText != null ? Color.FromArgb(96, 165, 250) :
                (_usage.Status == "ok" ? Color.FromArgb(16, 185, 129) :
                (_usage.Status == "login_required" ? Color.FromArgb(245, 158, 11) : Color.FromArgb(100, 116, 139)));
            using (SolidBrush dotBrush = new SolidBrush(dotColor))
            {
                g.FillEllipse(dotBrush, 10, 10, 6, 6);
            }

            // Close button (X) in top-right corner
            Rectangle cr = CloseButtonRect;
            if (_hoverClose)
            {
                using (SolidBrush hb = new SolidBrush(Color.FromArgb(220, 239, 68, 68)))
                {
                    g.FillEllipse(hb, cr);
                }
            }
            using (Pen xp = new Pen(_hoverClose ? Color.White : Color.FromArgb(160, 148, 163, 184), 1.6f))
            {
                xp.StartCap = LineCap.Round;
                xp.EndCap = LineCap.Round;
                g.DrawLine(xp, cr.Left + 4, cr.Top + 4, cr.Right - 4, cr.Bottom - 4);
                g.DrawLine(xp, cr.Right - 4, cr.Top + 4, cr.Left + 4, cr.Bottom - 4);
            }

            if (_usage.Status == "login_required")
            {
                DrawPieGauge(g, Width / 2, 46, 58, null, "SIGN IN", "GEMINI");
                return;
            }

            if (_usage.FiveHourRemaining.HasValue)
            {
                DrawPieGauge(g, Width / 2, 46, 62, _usage.FiveHourRemaining, null, "NOW");
            }
            else
            {
                DrawPieGauge(g, Width / 2, 46, 62, null, _busyText ?? "--", "NOW");
            }
        }

        private void DrawPieGauge(Graphics g, int cx, int cy, int diameter, double? remaining, string overrideText, string label)
        {
            int x = cx - diameter / 2;
            int y = cy - diameter / 2;
            Rectangle rect = new Rectangle(x, y, diameter, diameter);

            Color accent = Color.FromArgb(100, 116, 139);
            if (remaining.HasValue)
            {
                if (remaining.Value <= 15) accent = Color.FromArgb(239, 68, 68);
                else if (remaining.Value <= 40) accent = Color.FromArgb(245, 158, 11);
                else accent = Color.FromArgb(16, 185, 129);
            }

            // Track ring
            using (Pen track = new Pen(Color.FromArgb(52, 148, 163, 184), 8f))
            {
                g.DrawEllipse(track, rect);
            }

            // Remaining pie arc
            if (remaining.HasValue && remaining.Value > 0)
            {
                float sweep = (float)Math.Max(0, Math.Min(100, remaining.Value)) * 3.6f;
                using (Pen arc = new Pen(accent, 8f))
                {
                    arc.StartCap = LineCap.Round;
                    arc.EndCap = LineCap.Round;
                    g.DrawArc(arc, rect, -90, sweep);
                }
            }

            // Center text
            string centerTxt = overrideText ?? (remaining.HasValue ? Math.Round(remaining.Value) + "%" : "--");
            float fontSize = centerTxt.Length >= 6 ? 7.5f : (centerTxt.Length >= 4 ? 10.5f : 12.5f);
            using (Font fVal = new Font("Segoe UI", fontSize, FontStyle.Bold))
            using (SolidBrush bVal = new SolidBrush(Color.White))
            {
                StringFormat sf = new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center };
                g.DrawString(centerTxt, fVal, bVal, new RectangleF(x - 6, y, diameter + 12, diameter + 2), sf);
            }

            // Bottom label
            using (Font fLbl = new Font("Segoe UI", 7.4f, FontStyle.Bold))
            using (SolidBrush bLbl = new SolidBrush(Color.FromArgb(148, 163, 184)))
            {
                StringFormat sf = new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center };
                g.DrawString(label, fLbl, bLbl, new RectangleF(cx - 46, y + diameter + 7, 92, 16), sf);
            }
        }
    }
}



