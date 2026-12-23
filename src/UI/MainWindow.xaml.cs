using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Reflection;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using AntigravityStartpad.Core;
using WinForms = System.Windows.Forms;
using Drawing = System.Drawing;

namespace AntigravityStartpad.UI
{
    public partial class MainWindow : Window
    {
        private const string AppVersion = "2.1.1";
        private const double CollapsedWindowHeight = 432;
        private const double LogDrawerExpandDelta = 148;

        private readonly string _userDataDir;
        private readonly AppConfig _config;
        private readonly Patcher _patcher;
        private readonly LauncherSession _session;

        private WinForms.NotifyIcon _trayIcon;
        private Drawing.Icon _embeddedIcon;
        private DispatcherTimer _refreshTimer;
        private DispatcherTimer _savedFeedbackTimer;

        // Prism animations (auto-paused when hidden/minimized for 0% tray CPU)
        private RotateTransform _rimRotate;
        private RotateTransform _bloomRotate;
        private bool _prismRunning;

        private SessionSnapshot _sessionState;
        private ProbeSnapshot _latestProbe;
        private Task<DiscoverResult> _proxyDiscoveryTask;
        private Func<Task> _noticeHandler;

        private bool _allowQuit;
        private bool _quitInProgress;
        private bool _autoStarted;
        private bool _proxyInputDirty;
        private bool _extraArgsDirty;
        private bool _suppressInputDirty;
        private bool _logsExpanded;
        private int _logCount;

        private sealed class ProbeSnapshot
        {
            public TargetInfo Target;
            public PatchInspection Inspection;
            public string ProxyUrl;
            public bool InjectProxy;
            public bool SkipRegion;
            public List<RunningProcessInfo> Running;
            public LaunchArgsPreview LaunchArgs;
            public bool ProxyOk;
            public bool ProxyConfigured;
            public bool ProxyAutoDetected;
            public string ProxyError;
            public string ProxyEndpoint;
            public string ProxyKind;
            public bool ModelOk;
            public string ModelDetail;
            public int? ProxyRtt;
        }

        private sealed class DiscoverResult
        {
            public bool Ok;
            public string ProxyUrl;
            public ProxyCheckResult Best;
            public bool AutoDetected;
            public string Error;
        }

        public MainWindow()
        {
            InitializeComponent();

            string customDataDir = Environment.GetEnvironmentVariable("AG_STARTPAD_DATA_DIR");
            _userDataDir = !string.IsNullOrWhiteSpace(customDataDir)
                ? customDataDir
                : Path.Combine(
                    Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
                    "antigravity-startpad");
            Directory.CreateDirectory(_userDataDir);

            _config = new AppConfig(_userDataDir);
            _patcher = new Patcher(_userDataDir);
            _session = new LauncherSession(_config, _patcher);
            _sessionState = _session.Snapshot();

            _session.LogEmitted += OnSessionLog;
            _session.StateChanged += OnSessionStateChanged;
            _session.ClientExited += OnSessionClientExited;

            _refreshTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(500) };
            _refreshTimer.Tick += delegate
            {
                _refreshTimer.Stop();
                var _ = RefreshProbeAsync();
            };

            _savedFeedbackTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(1800) };
            _savedFeedbackTimer.Tick += delegate
            {
                _savedFeedbackTimer.Stop();
                SettingsSavedText.Text = string.Empty;
            };

            LoadEmbeddedIcon();
            InitializePrismVisuals();
            InitializeTrayIcon();
            InitializeFormFromConfig();

            SourceInitialized += MainWindow_SourceInitialized;
            Loaded += MainWindow_Loaded;
            Closing += MainWindow_Closing;
            IsVisibleChanged += delegate { SyncPrismAnimationState(); };
            StateChanged += delegate { SyncPrismAnimationState(); };
        }

        private void MainWindow_SourceInitialized(object sender, EventArgs e)
        {
            IntPtr hwnd = new WindowInteropHelper(this).Handle;
            NativeMethods.ApplyDarkWindowChrome(hwnd);
        }

        private void InitializePrismVisuals()
        {
            // 1. Pre-rendered Gemini 4-color conic gradient rotated smoothly on GPU
            HeroRimBorder.BorderBrush = PrismEffects.CreateRotatingGeminiBrush(0, out _rimRotate);
            HeroRimBloom.BorderBrush = PrismEffects.CreateRotatingGeminiBrush(0, out _bloomRotate);

            // 2. Subtle dotted atmospheric overlay in the lower aura
            AmbientDotsRect.Fill = PrismEffects.CreateSubtleDotMatrixBrush();

            StartPrismAnimations();
        }

        private void StartPrismAnimations()
        {
            if (_prismRunning || _rimRotate == null || _bloomRotate == null) return;
            var anim1 = PrismEffects.CreateOrbitAnimation(7.5);
            var anim2 = PrismEffects.CreateOrbitAnimation(7.5);
            _rimRotate.BeginAnimation(RotateTransform.AngleProperty, anim1);
            _bloomRotate.BeginAnimation(RotateTransform.AngleProperty, anim2);
            _prismRunning = true;
        }

        private void StopPrismAnimations()
        {
            if (!_prismRunning || _rimRotate == null || _bloomRotate == null) return;
            _rimRotate.BeginAnimation(RotateTransform.AngleProperty, null);
            _bloomRotate.BeginAnimation(RotateTransform.AngleProperty, null);
            _prismRunning = false;
        }

        private void SyncPrismAnimationState()
        {
            bool shouldAnimate = IsVisible && WindowState != WindowState.Minimized;
            if (shouldAnimate) StartPrismAnimations();
            else StopPrismAnimations();
        }

        private void Card_MouseMove(object sender, MouseEventArgs e)
        {
            var container = sender as FrameworkElement;
            if (container == null || container.ActualWidth <= 0 || container.ActualHeight <= 0) return;

            Border targetRim = (container == HeroPrismContainer) ? HeroMouseRim : OptionsMouseRim;
            Point pos = e.GetPosition(container);
            double rx = Math.Max(0, Math.Min(1, pos.X / container.ActualWidth));
            double ry = Math.Max(0, Math.Min(1, pos.Y / container.ActualHeight));

            var brush = targetRim.BorderBrush as RadialGradientBrush;
            if (brush == null)
            {
                brush = new RadialGradientBrush
                {
                    RadiusX = 0.42,
                    RadiusY = 0.72
                };
                brush.GradientStops.Add(new GradientStop(Color.FromArgb(180, 0xFF, 0xFF, 0xFF), 0.0));
                brush.GradientStops.Add(new GradientStop(Color.FromArgb(145, 0x42, 0x85, 0xF4), 0.28));
                brush.GradientStops.Add(new GradientStop(Color.FromArgb(95, 0x9B, 0x72, 0xCB), 0.58));
                brush.GradientStops.Add(new GradientStop(Color.FromArgb(0, 0x42, 0x85, 0xF4), 1.0));
                targetRim.BorderBrush = brush;
            }
            brush.Center = new Point(rx, ry);
            brush.GradientOrigin = new Point(rx, ry);
            targetRim.Opacity = (container == HeroPrismContainer) ? 0.55 : 0.85;
        }

        private void Card_MouseLeave(object sender, MouseEventArgs e)
        {
            var container = sender as FrameworkElement;
            Border targetRim = (container == HeroPrismContainer) ? HeroMouseRim : OptionsMouseRim;
            targetRim.Opacity = 0;
        }

        private void LoadEmbeddedIcon()
        {
            try
            {
                Assembly asm = Assembly.GetExecutingAssembly();
                using (Stream s = asm.GetManifestResourceStream("AntigravityStartpad.Assets.icon.ico"))
                {
                    if (s != null)
                    {
                        var ms = new MemoryStream();
                        s.CopyTo(ms);
                        ms.Position = 0;
                        _embeddedIcon = new Drawing.Icon(ms);

                        ms.Position = 0;
                        var decoder = BitmapDecoder.Create(ms, BitmapCreateOptions.PreservePixelFormat, BitmapCacheOption.OnLoad);
                        BitmapFrame bestFrame = decoder.Frames[0];
                        for (int i = 1; i < decoder.Frames.Count; i++)
                        {
                            if (decoder.Frames[i].PixelWidth > bestFrame.PixelWidth)
                            {
                                bestFrame = decoder.Frames[i];
                            }
                        }
                        this.Icon = bestFrame;
                        BrandGeminiIcon.Source = bestFrame;
                        AboutGeminiIcon.Source = bestFrame;
                        ms.Dispose();
                    }
                }
            }
            catch
            {
                // Fallback to default icon if resource missing.
            }
        }

        private void InitializeTrayIcon()
        {
            _trayIcon = new WinForms.NotifyIcon();
            _trayIcon.Text = "反重力启动台";
            _trayIcon.Icon = _embeddedIcon ?? Drawing.SystemIcons.Application;
            _trayIcon.Visible = true;

            var menu = new WinForms.ContextMenuStrip();
            menu.Items.Add("显示启动台", null, delegate { Dispatcher.BeginInvoke(new Action(RestoreFromTrayOrFocus)); });
            menu.Items.Add("立即恢复原版", null, delegate { Dispatcher.BeginInvoke(new Action(delegate { var _ = RestoreAsync(); })); });
            menu.Items.Add(new WinForms.ToolStripSeparator());
            menu.Items.Add("退出", null, delegate { Dispatcher.BeginInvoke(new Action(delegate { var _ = RequestQuitAsync(true); })); });

            _trayIcon.ContextMenuStrip = menu;
            _trayIcon.MouseClick += delegate(object sender, WinForms.MouseEventArgs e)
            {
                if (e.Button == WinForms.MouseButtons.Left)
                {
                    Dispatcher.BeginInvoke(new Action(RestoreFromTrayOrFocus));
                }
            };
        }

        private void InitializeFormFromConfig()
        {
            VersionLabelText.Text = string.Format("反重力启动台 v{0} · Obsidian Prism UI", AppVersion);
            _suppressInputDirty = true;
            ProxyInputBox.Text = _config.Data.proxyUrl ?? string.Empty;
            ExtraArgsInputBox.Text = _config.Data.extraArgs ?? string.Empty;
            AutoLaunchCheckBox.IsChecked = _config.Data.autoLaunch;
            AutoRestoreCheckBox.IsChecked = _config.Data.autoRestore;
            InjectProxyToggle.IsChecked = _config.Data.injectProxy;
            SkipRegionToggle.IsChecked = _config.Data.skipRegion;
            _suppressInputDirty = false;

            RenderOptionsVisual();
            RenderLaunchArgs(LaunchArgs.BuildPreview(_config.Data.injectProxy, _config.Data.proxyUrl, _config.Data.extraArgs));
            UpdateSessionUi(_sessionState);
        }

        private async void MainWindow_Loaded(object sender, RoutedEventArgs e)
        {
            AppendLog(new LogEntry { Level = "info", Message = "启动台已就绪，正在检查本地环境…", Timestamp = DateTime.Now });
            await RefreshProbeAsync();

            if (!_autoStarted && !_allowQuit && !_quitInProgress &&
                _config.Data.autoLaunch &&
                !string.Equals(Environment.GetEnvironmentVariable("AG_STARTPAD_NO_AUTO"), "1", StringComparison.Ordinal))
            {
                await Task.Delay(1200);
                if (_autoStarted || _allowQuit || _quitInProgress || !_config.Data.autoLaunch)
                {
                    return;
                }
                _autoStarted = true;
                if (_config.Data.injectProxy)
                {
                    DiscoverResult ready = await EnsureProxyConfiguredAsync();
                    if (!ready.Ok)
                    {
                        AppendLog(new LogEntry { Level = "warning", Message = ready.Error, Timestamp = DateTime.Now });
                        ScheduleRefresh();
                        return;
                    }
                }
                SessionStartResult res = await _session.StartAsync();
                if (res.NeedsQuit)
                {
                    AppendLog(new LogEntry { Level = "warning", Message = "自动启动已暂停：请先处理正在运行的反重力残留实例", Timestamp = DateTime.Now });
                    ShowResidualNotice(res.Running);
                }
                ScheduleRefresh();
            }
        }

        public void RestoreFromTrayOrFocus()
        {
            if (!IsVisible)
            {
                Show();
            }
            if (WindowState == WindowState.Minimized)
            {
                WindowState = WindowState.Normal;
            }
            Activate();
            SyncPrismAnimationState();
            try
            {
                IntPtr hwnd = new WindowInteropHelper(this).Handle;
                if (hwnd != IntPtr.Zero)
                {
                    NativeMethods.ShowWindow(hwnd, NativeMethods.SW_RESTORE);
                    NativeMethods.SetForegroundWindow(hwnd);
                }
            }
            catch
            {
                // Best effort foreground activation.
            }
        }

        private void HideToTray()
        {
            StopPrismAnimations();
            Hide();
            NativeMethods.TrimWorkingSet();
        }

        private void MainWindow_Closing(object sender, CancelEventArgs e)
        {
            if (_allowQuit)
            {
                return;
            }
            e.Cancel = true;

            TargetInfo target = _session.ResolveTarget();
            List<RunningProcessInfo> running = target.Found ? _session.RunningFor(target) : new List<RunningProcessInfo>();
            if (running.Count > 0)
            {
                AppendLog(new LogEntry { Level = "info", Message = "启动台已缩到托盘，会继续监测反重力并在退出后处理还原", Timestamp = DateTime.Now });
                HideToTray();
            }
            else
            {
                var _ = RequestQuitAsync(false);
            }
        }

        private async Task RequestQuitAsync(bool fromTray)
        {
            if (_quitInProgress || _allowQuit)
            {
                return;
            }
            _quitInProgress = true;
            try
            {
                TargetInfo target = _session.ResolveTarget();
                List<RunningProcessInfo> running = target.Found ? _session.RunningFor(target) : new List<RunningProcessInfo>();
                bool forceClose = false;
                if (running.Count > 0)
                {
                    if (!fromTray)
                    {
                        HideToTray();
                        return;
                    }

                    MessageBoxResult answer = MessageBox.Show(
                        "要结束反重力、恢复原版并退出启动台吗？\n\n未保存的客户端内容可能丢失。也可以点“否”，先在反重力中正常退出。",
                        "反重力仍在运行",
                        MessageBoxButton.YesNo,
                        MessageBoxImage.Warning,
                        MessageBoxResult.No);

                    if (answer != MessageBoxResult.Yes)
                    {
                        return;
                    }
                    forceClose = true;
                }

                SessionActionResult result = await _session.ShutdownAsync(forceClose);
                if (!result.Ok)
                {
                    throw new InvalidOperationException(result.Error ?? "无法安全退出");
                }

                _allowQuit = true;
                StopPrismAnimations();
                CleanupTray();
                _session.Dispose();
                Application.Current.Shutdown(0);
            }
            catch (Exception ex)
            {
                AppendLog(new LogEntry { Level = "error", Message = "退出前恢复失败：" + ex.Message, Timestamp = DateTime.Now });
                RestoreFromTrayOrFocus();
                MessageBox.Show(
                    ex.Message + "\n\n启动台保持运行，原版备份也已保留。",
                    "暂未退出",
                    MessageBoxButton.OK,
                    MessageBoxImage.Error);
            }
            finally
            {
                _quitInProgress = false;
            }
        }

        private void CleanupTray()
        {
            if (_trayIcon != null)
            {
                try
                {
                    _trayIcon.Visible = false;
                    _trayIcon.Dispose();
                }
                catch { }
                _trayIcon = null;
            }
            if (_embeddedIcon != null)
            {
                try { _embeddedIcon.Dispose(); } catch { }
                _embeddedIcon = null;
            }
        }

        private void OnSessionLog(LogEntry entry)
        {
            Dispatcher.BeginInvoke(new Action(delegate { AppendLog(entry); }));
        }

        private void OnSessionStateChanged(SessionSnapshot snap)
        {
            Dispatcher.BeginInvoke(new Action(delegate { UpdateSessionUi(snap); }));
        }

        private void OnSessionClientExited(bool restored)
        {
            Dispatcher.BeginInvoke(new Action(ScheduleRefresh));
        }

        private void ScheduleRefresh()
        {
            _refreshTimer.Stop();
            _refreshTimer.Start();
        }

        private async Task<DiscoverResult> DiscoverProxyAsync(string manualUrl, bool protectExisting)
        {
            string initialUrl = (_config.Data.proxyUrl ?? string.Empty).Trim();
            try
            {
                ProxyScanResponse scan = await ProxyManager.ScanAsync(manualUrl);
                string currentUrl = (_config.Data.proxyUrl ?? string.Empty).Trim();
                if ((protectExisting && !string.IsNullOrEmpty(currentUrl)) || currentUrl != initialUrl)
                {
                    return new DiscoverResult { Ok = true, ProxyUrl = currentUrl, AutoDetected = false };
                }
                if (scan.Best == null)
                {
                    return new DiscoverResult
                    {
                        Ok = false,
                        Error = "没有探测到通过真实握手的本地代理，请确认代理已启用，或手动填写地址和端口"
                    };
                }
                string foundUrl = ProxyManager.ToProxyUrl(scan.Best);
                _config.Update(c => { c.proxyUrl = foundUrl; });
                string redacted = ProxyManager.Redact(scan.Best);
                var ignored = Dispatcher.BeginInvoke(new Action(delegate
                {
                    AppendLog(new LogEntry
                    {
                        Level = "success",
                        Message = string.Format("已自动探测并填入本地代理：{0}（{1}，{2}）", redacted, scan.Best.Origin, scan.Best.Kind),
                        Timestamp = DateTime.Now
                    });
                }));
                return new DiscoverResult { Ok = true, ProxyUrl = foundUrl, Best = scan.Best, AutoDetected = true };
            }
            catch (Exception ex)
            {
                return new DiscoverResult { Ok = false, Error = "自动探测代理失败：" + ex.Message };
            }
        }

        private Task<DiscoverResult> EnsureProxyConfiguredAsync()
        {
            string current = (_config.Data.proxyUrl ?? string.Empty).Trim();
            if (!string.IsNullOrEmpty(current))
            {
                return Task.FromResult(new DiscoverResult { Ok = true, ProxyUrl = current, AutoDetected = false });
            }
            if (_proxyDiscoveryTask == null)
            {
                Task<DiscoverResult> task = DiscoverProxyAsync(string.Empty, true);
                _proxyDiscoveryTask = task;
                task.ContinueWith(delegate { _proxyDiscoveryTask = null; });
            }
            return _proxyDiscoveryTask;
        }

        private async Task RefreshProbeAsync()
        {
            RefreshButton.IsEnabled = false;
            SetBadge(ProxyStatusPill, ProxyStatusText, "检测中…", "neutral");
            try
            {
                ProbeSnapshot data = await BuildProbeAsync();
                RenderProbe(data);
            }
            catch (Exception ex)
            {
                AppendLog(new LogEntry { Level = "error", Message = "环境检查失败：" + ex.Message, Timestamp = DateTime.Now });
            }
            finally
            {
                RefreshButton.IsEnabled = true;
            }
        }

        private async Task<ProbeSnapshot> BuildProbeAsync()
        {
            TargetInfo target = await Task.Run(() => _session.ResolveTarget());
            PatchInspection inspection = target.Found
                ? await Task.Run(() => _patcher.Inspect(target.LanguageServerPath))
                : new PatchInspection { Status = "missing", Restorable = false };
            List<RunningProcessInfo> running = target.Found
                ? await Task.Run(() => _session.RunningFor(target))
                : new List<RunningProcessInfo>();

            string proxyUrl = (_config.Data.proxyUrl ?? string.Empty).Trim();
            bool wantProxy = _config.Data.injectProxy;
            bool autoDetected = false;
            string discoveryError = null;
            ProxyProbeResponse checkedProxy = null;

            if (wantProxy && string.IsNullOrEmpty(proxyUrl))
            {
                DiscoverResult discovered = await EnsureProxyConfiguredAsync();
                autoDetected = discovered.AutoDetected;
                if (discovered.Ok && discovered.Best != null)
                {
                    proxyUrl = discovered.ProxyUrl;
                    checkedProxy = new ProxyProbeResponse { Ok = true, Result = discovered.Best };
                }
                else
                {
                    proxyUrl = (_config.Data.proxyUrl ?? string.Empty).Trim();
                    discoveryError = discovered.Error;
                }
            }
            if (wantProxy && !string.IsNullOrEmpty(proxyUrl) && checkedProxy == null)
            {
                checkedProxy = await ProxyManager.ProbeAsync(proxyUrl);
            }

            var snap = new ProbeSnapshot
            {
                Target = target,
                Inspection = inspection,
                ProxyUrl = proxyUrl,
                InjectProxy = _config.Data.injectProxy,
                SkipRegion = _config.Data.skipRegion,
                Running = running,
                LaunchArgs = LaunchArgs.BuildPreview(_config.Data.injectProxy, _config.Data.proxyUrl, _config.Data.extraArgs),
                ProxyAutoDetected = autoDetected
            };

            if (checkedProxy != null)
            {
                snap.ProxyConfigured = true;
                snap.ProxyOk = checkedProxy.Ok;
                snap.ProxyError = checkedProxy.Error;
                snap.ProxyEndpoint = checkedProxy.Result != null ? ProxyManager.Redact(checkedProxy.Result) : proxyUrl;
                snap.ProxyKind = checkedProxy.Result != null ? checkedProxy.Result.Kind : null;
                snap.ModelOk = checkedProxy.Result != null && checkedProxy.Result.ModelOk;
                snap.ModelDetail = checkedProxy.Result != null ? checkedProxy.Result.ModelDetail : null;
                snap.ProxyRtt = checkedProxy.Result != null ? (int?)checkedProxy.Result.Rtt : null;
            }
            else
            {
                snap.ProxyConfigured = false;
                snap.ProxyOk = false;
                snap.ProxyError = discoveryError;
                snap.ProxyEndpoint = "未配置";
            }

            return snap;
        }

        private void SetBadge(Border pill, TextBlock label, string text, string tone)
        {
            label.Text = text;
            switch (tone)
            {
                case "success":
                    pill.Background = (Brush)FindResource("SuccessSoftBrush");
                    label.Foreground = (Brush)FindResource("SuccessBrush");
                    break;
                case "busy":
                    pill.Background = (Brush)FindResource("AccentSoftBrush");
                    label.Foreground = (Brush)FindResource("AccentBrush");
                    break;
                case "iris":
                    pill.Background = (Brush)FindResource("IrisSoftBrush");
                    label.Foreground = new SolidColorBrush(Color.FromRgb(0xC9, 0xAE, 0xFA));
                    break;
                case "warning":
                    pill.Background = (Brush)FindResource("WarningSoftBrush");
                    label.Foreground = (Brush)FindResource("WarningBrush");
                    break;
                case "error":
                    pill.Background = (Brush)FindResource("DangerSoftBrush");
                    label.Foreground = (Brush)FindResource("DangerBrush");
                    break;
                default:
                    pill.Background = (Brush)FindResource("NeutralPillBg");
                    label.Foreground = (Brush)FindResource("NeutralPillFg");
                    break;
            }
        }

        private void RenderProbe(ProbeSnapshot data)
        {
            _latestProbe = data;
            RenderLaunchArgs(data.LaunchArgs);
            RenderOptionsVisual();

            if (data.ProxyAutoDetected && !string.IsNullOrEmpty(data.ProxyUrl))
            {
                if (!_proxyInputDirty)
                {
                    _suppressInputDirty = true;
                    ProxyInputBox.Text = data.ProxyUrl;
                    _suppressInputDirty = false;
                    SettingsSavedText.Text = "已自动填入，可手动修改";
                }
                else
                {
                    SettingsSavedText.Text = "探测完成，未覆盖正在编辑的内容";
                }
            }

            // Client row
            TargetFoundDot.Fill = data.Target.Found
                ? (Brush)FindResource("SuccessBrush")
                : (Brush)FindResource("DangerBrush");
            TargetDetailText.Text = data.Target.Found ? data.Target.ExePath : (data.Target.Error ?? "未找到客户端，请点右侧更改");
            TargetDetailText.ToolTip = data.Target.ExePath ?? TargetDetailText.Text;
            SettingsTargetPathBox.Text = data.Target.ExePath ?? "未设置，使用自动查找";

            // Patch row
            string status = data.Inspection.Status;
            if (!data.SkipRegion)
            {
                if (status == "patched" || status == "partial")
                {
                    SetBadge(PatchStatusPill, PatchStatusText, status == "partial" ? "部分补丁" : "已打补丁", "warning");
                    PatchDetailText.Text = "当前文件处于补丁状态，可点上方「恢复原版」还原";
                }
                else
                {
                    SetBadge(PatchStatusPill, PatchStatusText, "已关闭", "neutral");
                    PatchDetailText.Text = "本次不修改客户端文件";
                }
            }
            else
            {
                switch (status)
                {
                    case "patched":
                        SetBadge(PatchStatusPill, PatchStatusText, "已打补丁", "iris");
                        PatchDetailText.Text = data.Inspection.Restorable ? "原版备份可用，退出后自动恢复" : "启动时会核验 .agybak 备份";
                        break;
                    case "partial":
                        SetBadge(PatchStatusPill, PatchStatusText, "部分补丁", "warning");
                        PatchDetailText.Text = data.Inspection.Restorable ? "缺少第二道客户端门控，启动时自动补全" : "缺少第二道门控，启动时会核验 .agybak 备份";
                        break;
                    case "unpatched":
                        SetBadge(PatchStatusPill, PatchStatusText, "原版状态", "success");
                        PatchDetailText.Text = "启动前流式备份并打补丁，退出还原";
                        break;
                    case "unknown":
                        SetBadge(PatchStatusPill, PatchStatusText, "版本未知", "warning");
                        PatchDetailText.Text = "特征不匹配，不会修改文件";
                        break;
                    default:
                        SetBadge(PatchStatusPill, PatchStatusText, "等待客户端", "neutral");
                        PatchDetailText.Text = "请先定位 Antigravity.exe";
                        break;
                }
            }
            PatchDetailText.ToolTip = PatchDetailText.Text;

            // Proxy row
            if (!data.InjectProxy)
            {
                SetBadge(ProxyStatusPill, ProxyStatusText, "已关闭", "neutral");
                ProxyDetailText.Text = "不注入代理，按当前网络直连";
                ProxyDetailText.ToolTip = null;
            }
            else if (!data.ProxyConfigured)
            {
                SetBadge(ProxyStatusPill, ProxyStatusText, !string.IsNullOrEmpty(data.ProxyError) ? "未探测到" : "未配置", "warning");
                ProxyDetailText.Text = !string.IsNullOrEmpty(data.ProxyError) ? data.ProxyError : "留空自动探测，或在设置页手动填写";
                ProxyDetailText.ToolTip = ProxyDetailText.Text;
            }
            else if (data.ProxyOk)
            {
                string rttLabel = (data.ProxyRtt.HasValue && data.ProxyRtt.Value > 0) ? (data.ProxyRtt.Value + "ms") : "<1ms";
                SetBadge(ProxyStatusPill, ProxyStatusText, string.Format("可用 · {0} · {1}", data.ProxyKind, rttLabel), data.ModelOk ? "success" : "warning");
                ProxyDetailText.Text = data.ModelOk ? data.ProxyEndpoint : (data.ProxyEndpoint + "（模型握手失败）");
                ProxyDetailText.ToolTip = !string.IsNullOrEmpty(data.ModelDetail) ? data.ModelDetail : data.ProxyEndpoint;
            }
            else
            {
                SetBadge(ProxyStatusPill, ProxyStatusText, "不可用", "error");
                ProxyDetailText.Text = !string.IsNullOrEmpty(data.ProxyError) ? data.ProxyError : data.ProxyEndpoint;
                ProxyDetailText.ToolTip = ProxyDetailText.Text;
            }

            UpdateSessionUi(_sessionState);
        }

        private void RenderOptionsVisual()
        {
            _suppressInputDirty = true;
            InjectProxyToggle.IsChecked = _config.Data.injectProxy;
            SkipRegionToggle.IsChecked = _config.Data.skipRegion;
            _suppressInputDirty = false;
        }

        private void RenderLaunchArgs(LaunchArgsPreview preview)
        {
            if (preview == null) return;
            DefaultArgsTagText.Text = preview.ProxyOff ? "默认" : "默认 · 只读";
            DefaultArgsTextBox.Text = preview.ProxyOff
                ? "“注入代理”已关闭：本次不传代理参数，只使用下方附加参数"
                : string.Join(" ", preview.Defaults);

            if (_extraArgsDirty) return;

            string text = string.Empty;
            bool isWarning = false;
            if (preview.Dropped != null && preview.Dropped.Count > 0)
            {
                text = string.Format("已忽略 {0}：代理参数由启动台自动生成，客户端路径也不需要手填", string.Join("、", preview.Dropped));
                isWarning = true;
            }
            else if (preview.Extra != null && preview.Extra.Count > 0)
            {
                text = string.Format("已保存 {0} 项附加参数，启动时追加在默认参数之后", preview.Extra.Count);
            }

            ExtraArgsHintText.Text = text;
            ExtraArgsHintText.Foreground = isWarning ? (Brush)FindResource("WarningBrush") : (Brush)FindResource("TextMuted");
            ExtraArgsHintText.Visibility = string.IsNullOrEmpty(text) ? Visibility.Collapsed : Visibility.Visible;
        }

        private void UpdateSessionUi(SessionSnapshot state)
        {
            if (state != null)
            {
                _sessionState = state;
            }
            string phase = _sessionState.Phase ?? "idle";
            bool wantProxy = _config.Data.injectProxy;
            bool wantPatch = _config.Data.skipRegion;

            string headline;
            string subline;
            string pillText;
            string tone;

            switch (phase)
            {
                case "checking":
                    headline = "正在检查环境…";
                    subline = wantProxy ? "正在确认客户端、残留进程与本地代理握手。" : "正在确认客户端与残留进程。";
                    pillText = "检查中";
                    tone = "busy";
                    break;
                case "patching":
                    headline = "正在应用地区补丁…";
                    subline = "先流式备份原版与 SHA-256，再写入补丁。";
                    pillText = "补丁中";
                    tone = "iris";
                    break;
                case "launching":
                    headline = "正在启动反重力…";
                    subline = "正在按已开启的项目拉起客户端进程。";
                    pillText = "启动中";
                    tone = "busy";
                    break;
                case "running":
                    headline = "反重力正在运行";
                    subline = (wantProxy && wantPatch)
                        ? "已注入进程级代理并应用补丁；退出客户端后自动恢复原版。"
                        : wantProxy
                            ? "已注入进程级代理（本次未修改客户端文件）。"
                            : wantPatch
                                ? "已应用地区补丁（未注入代理）；退出客户端后自动恢复原版。"
                                : "已按原样运行，未注入代理也未修改任何文件。";
                    pillText = "运行中";
                    tone = "success";
                    break;
                case "restoring":
                    headline = "正在恢复原版…";
                    subline = "反重力已退出，正在从校验通过的备份还原文件。";
                    pillText = "恢复中";
                    tone = "iris";
                    break;
                case "error":
                    headline = "需要处理一个问题";
                    subline = "请查看下方提示或运行记录；备份不匹配时绝不强行覆盖。";
                    pillText = "注意";
                    tone = "error";
                    break;
                default:
                    headline = "准备就绪";
                    subline = (wantProxy && wantPatch)
                        ? "点击启动：注入本地代理 + 临时跳过位置限制（退出自动还原）。"
                        : wantProxy
                            ? "点击启动：仅为反重力注入本地代理，不修改任何文件。"
                            : wantPatch
                                ? "点击启动：仅应用临时位置补丁（不注入代理），退出自动还原。"
                                : "两个开关都已关闭，将以原样直接启动 Antigravity。";
                    pillText = "待机";
                    tone = "neutral";
                    break;
            }

            HeadlineText.Text = headline;
            SublineText.Text = subline;
            ApplyPhaseVisuals(pillText, tone);

            bool busy = phase == "checking" || phase == "patching" || phase == "launching" || phase == "restoring";
            bool running = phase == "running" || _sessionState.Running;
            bool locked = busy || running;

            InjectProxyToggle.IsEnabled = !locked;
            SkipRegionToggle.IsEnabled = !locked;

            // Main action button morphs cleanly between Launch / Busy / Hide-to-Tray (when running)
            if (running)
            {
                LaunchButton.IsEnabled = true;
                LaunchIcon.Text = "▾";
                LaunchLabel.Text = "缩到托盘继续监测";
                LaunchButton.Background = new LinearGradientBrush(
                    Color.FromRgb(0x1E, 0x7A, 0x52),
                    Color.FromRgb(0x16, 0x5C, 0x42),
                    new Point(0, 0), new Point(1, 1));
                LaunchButton.BorderBrush = new SolidColorBrush(Color.FromArgb(0x66, 0x4A, 0xDE, 0x80));
            }
            else
            {
                LaunchButton.IsEnabled = !busy;
                bool bothOff = !wantProxy && !wantPatch;
                LaunchIcon.Text = busy ? "◌" : "▶";
                LaunchLabel.Text = busy ? "正在处理…" : bothOff ? "按原样启动" : "启动反重力";
                var grad = new LinearGradientBrush { StartPoint = new Point(0, 0), EndPoint = new Point(1, 1) };
                grad.GradientStops.Add(new GradientStop(Color.FromRgb(0x2D, 0x6B, 0xE4), 0.0));
                grad.GradientStops.Add(new GradientStop(Color.FromRgb(0x4C, 0x63, 0xE6), 0.55));
                grad.GradientStops.Add(new GradientStop(Color.FromRgb(0x6D, 0x5B, 0xE0), 1.0));
                LaunchButton.Background = grad;
                LaunchButton.BorderBrush = new SolidColorBrush(Color.FromArgb(0x52, 0xFF, 0xFF, 0xFF));
            }

            // Only show secondary Restore button when file is actually patched/partial/unknown and client isn't running
            bool showRestore = !locked && _latestProbe != null &&
                               (_latestProbe.Inspection.Status == "patched" ||
                                _latestProbe.Inspection.Status == "partial" ||
                                _latestProbe.Inspection.Status == "unknown");
            RestoreButton.Visibility = showRestore ? Visibility.Visible : Visibility.Collapsed;
            RestoreButton.IsEnabled = showRestore;
        }

        private void ApplyPhaseVisuals(string text, string tone)
        {
            SetBadge(HeroPhaseBadge, HeroPhaseText, text, tone);
            HeroPhaseDot.Fill = HeroPhaseText.Foreground;
        }

        private void AppendLog(LogEntry entry)
        {
            if (entry == null) return;
            FlowDocument doc = LogBox.Document;
            if (_logCount >= 120 && doc.Blocks.FirstBlock != null)
            {
                doc.Blocks.Remove(doc.Blocks.FirstBlock);
                _logCount--;
            }

            string levelLabel;
            Brush levelBrush;
            switch (entry.Level)
            {
                case "success":
                    levelLabel = "完成";
                    levelBrush = (Brush)FindResource("SuccessBrush");
                    break;
                case "warning":
                    levelLabel = "注意";
                    levelBrush = (Brush)FindResource("WarningBrush");
                    break;
                case "error":
                    levelLabel = "错误";
                    levelBrush = (Brush)FindResource("DangerBrush");
                    break;
                default:
                    levelLabel = "信息";
                    levelBrush = (Brush)FindResource("AccentBrush");
                    break;
            }

            string ts = entry.Timestamp.ToString("HH:mm:ss");
            var p = new Paragraph { Margin = new Thickness(0, 2, 0, 2), LineHeight = 17 };
            p.Inlines.Add(new Run(ts + "  ")
            {
                Foreground = (Brush)FindResource("TextFaint"),
                FontFamily = new FontFamily("Consolas, Segoe UI")
            });
            p.Inlines.Add(new Run(levelLabel + "  ")
            {
                Foreground = levelBrush,
                FontWeight = FontWeights.SemiBold
            });
            p.Inlines.Add(new Run(entry.Message ?? string.Empty)
            {
                Foreground = (Brush)FindResource("TextSecondary")
            });

            doc.Blocks.Add(p);
            _logCount++;
            LogBox.ScrollToEnd();

            // Update collapsed summary bar
            LatestLogDot.Fill = levelBrush;
            LatestLogSummary.Text = string.Format("{0}  {1}", ts, entry.Message ?? string.Empty);
            LatestLogSummary.ToolTip = entry.Message;
            UpdateLogToggleLabel();

            // Auto-expand drawer on error so user never misses failure details
            if (entry.Level == "error" && !_logsExpanded)
            {
                SetLogsExpanded(true);
            }
        }

        private void UpdateLogToggleLabel()
        {
            string arrow = _logsExpanded ? "▴" : "▾";
            LogToggleLabel.Text = _logCount > 0
                ? string.Format("运行记录 ({0}) {1}", _logCount, arrow)
                : ("运行记录 " + arrow);
        }

        private void SetLogsExpanded(bool expanded)
        {
            if (_logsExpanded == expanded) return;
            _logsExpanded = expanded;
            LogDrawerBody.Visibility = expanded ? Visibility.Visible : Visibility.Collapsed;
            UpdateLogToggleLabel();

            if (WindowState == WindowState.Normal)
            {
                double targetHeight = expanded
                    ? Math.Max(ActualHeight, CollapsedWindowHeight + LogDrawerExpandDelta)
                    : CollapsedWindowHeight;
                double maxAllowed = SystemParameters.WorkArea.Height - 40;
                Height = Math.Min(targetHeight, maxAllowed);
            }
            if (expanded)
            {
                LogBox.ScrollToEnd();
            }
        }

        private void ShowNotice(string message, string actionLabel, Func<Task> handler, bool isError)
        {
            NoticeText.Text = message;
            if (isError)
            {
                NoticeBanner.Background = (Brush)FindResource("DangerSoftBrush");
                NoticeBanner.BorderBrush = new SolidColorBrush(Color.FromArgb(0x55, 0xEA, 0x43, 0x35));
                NoticeText.Foreground = new SolidColorBrush(Color.FromRgb(0xFC, 0xA5, 0xA5));
            }
            else
            {
                NoticeBanner.Background = (Brush)FindResource("WarningSoftBrush");
                NoticeBanner.BorderBrush = new SolidColorBrush(Color.FromArgb(0x55, 0xFB, 0xBC, 0x04));
                NoticeText.Foreground = new SolidColorBrush(Color.FromRgb(0xFD, 0xE6, 0x8A));
            }
            _noticeHandler = handler;
            if (!string.IsNullOrEmpty(actionLabel) && handler != null)
            {
                NoticeActionButton.Content = actionLabel;
                NoticeActionButton.Visibility = Visibility.Visible;
            }
            else
            {
                NoticeActionButton.Visibility = Visibility.Collapsed;
            }
            NoticeBanner.Visibility = Visibility.Visible;
        }

        private void HideNotice()
        {
            NoticeBanner.Visibility = Visibility.Collapsed;
            _noticeHandler = null;
        }

        private void ShowResidualNotice(List<RunningProcessInfo> running)
        {
            ShowNotice(
                "有未由本启动台处理的反重力实例正在运行。请先正常退出，或确认结束这些残留实例。",
                "结束残留实例",
                async delegate
                {
                    TargetInfo target = _session.ResolveTarget();
                    if (target.Found && running != null)
                    {
                        var actual = _session.RunningFor(target);
                        var allowed = new HashSet<int>();
                        for (int i = 0; i < actual.Count; i++) allowed.Add(actual[i].Pid);
                        var selected = new List<int>();
                        for (int i = 0; i < running.Count; i++)
                        {
                            if (allowed.Contains(running[i].Pid)) selected.Add(running[i].Pid);
                        }
                        await Task.Run(() => ProcessManager.KillInstances(selected));
                        AppendLog(new LogEntry { Level = "warning", Message = "已按你的确认结束残留反重力实例", Timestamp = DateTime.Now });
                    }
                    HideNotice();
                    await RefreshProbeAsync();
                },
                false);
        }

        // --- UI Event Handlers ---

        private void MinimizeButton_Click(object sender, RoutedEventArgs e)
        {
            WindowState = WindowState.Minimized;
        }

        private void CloseButton_Click(object sender, RoutedEventArgs e)
        {
            Close();
        }

        private void NavTab_Checked(object sender, RoutedEventArgs e)
        {
            if (HomeView == null || SettingsView == null || AboutView == null) return;
            HomeView.Visibility = TabHome.IsChecked == true ? Visibility.Visible : Visibility.Collapsed;
            SettingsView.Visibility = TabSettings.IsChecked == true ? Visibility.Visible : Visibility.Collapsed;
            AboutView.Visibility = TabAbout.IsChecked == true ? Visibility.Visible : Visibility.Collapsed;
        }

        private void ToggleLogsButton_Click(object sender, RoutedEventArgs e)
        {
            SetLogsExpanded(!_logsExpanded);
        }

        private async void LaunchButton_Click(object sender, RoutedEventArgs e)
        {
            bool running = _sessionState != null && (_sessionState.Phase == "running" || _sessionState.Running);
            if (running)
            {
                AppendLog(new LogEntry { Level = "info", Message = "启动台已缩到托盘，会继续监测反重力退出", Timestamp = DateTime.Now });
                HideToTray();
                return;
            }

            HideNotice();
            LaunchButton.IsEnabled = false;
            try
            {
                if (_config.Data.injectProxy)
                {
                    DiscoverResult ready = await EnsureProxyConfiguredAsync();
                    if (!ready.Ok)
                    {
                        ShowNotice(ready.Error, null, null, true);
                        await RefreshProbeAsync();
                        return;
                    }
                }
                SessionStartResult result = await _session.StartAsync();
                if (result.NeedsQuit)
                {
                    ShowResidualNotice(result.Running);
                }
                else if (!result.Ok)
                {
                    ShowNotice(result.Error ?? "启动失败，请查看运行记录。", null, null, true);
                }
            }
            catch (Exception ex)
            {
                ShowNotice(ex.Message, null, null, true);
            }
            await RefreshProbeAsync();
        }

        private async void RestoreButton_Click(object sender, RoutedEventArgs e)
        {
            await RestoreAsync();
        }

        private async Task RestoreAsync()
        {
            HideNotice();
            SessionActionResult result = await _session.RestoreNowAsync();
            if (!result.Ok)
            {
                ShowNotice(result.Error ?? "恢复失败", null, null, true);
            }
            await RefreshProbeAsync();
        }

        private void InjectProxyToggle_Click(object sender, RoutedEventArgs e)
        {
            if (_suppressInputDirty) return;
            ApplyModeChange(true, InjectProxyToggle.IsChecked == true);
        }

        private void SkipRegionToggle_Click(object sender, RoutedEventArgs e)
        {
            if (_suppressInputDirty) return;
            ApplyModeChange(false, SkipRegionToggle.IsChecked == true);
        }

        private void ApplyModeChange(bool isProxy, bool newValue)
        {
            try
            {
                _config.Update(c =>
                {
                    if (isProxy) c.injectProxy = newValue;
                    else c.skipRegion = newValue;
                });
                RenderOptionsVisual();
                RenderLaunchArgs(LaunchArgs.BuildPreview(_config.Data.injectProxy, _config.Data.proxyUrl, _config.Data.extraArgs));
                UpdateSessionUi(_sessionState);
                ScheduleRefresh();
            }
            catch (Exception ex)
            {
                RenderOptionsVisual();
                ShowNotice("开关状态未能保存：" + ex.Message, null, null, true);
            }
        }

        private async void RefreshButton_Click(object sender, RoutedEventArgs e)
        {
            await RefreshProbeAsync();
        }

        private async void ChooseTargetButton_Click(object sender, RoutedEventArgs e)
        {
            var dlg = new Microsoft.Win32.OpenFileDialog
            {
                Title = "选择 Antigravity.exe",
                Filter = "Antigravity (*.exe)|*.exe",
                InitialDirectory = Path.Combine(Environment.GetEnvironmentVariable("LOCALAPPDATA") ?? string.Empty, "Programs", "Antigravity")
            };
            if (!Directory.Exists(dlg.InitialDirectory))
            {
                dlg.InitialDirectory = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
            }
            if (dlg.ShowDialog(this) != true || string.IsNullOrEmpty(dlg.FileName))
            {
                return;
            }
            TargetInfo target = Detector.Pack(dlg.FileName, "manual");
            if (!target.Found)
            {
                ShowNotice(target.Error ?? "所选客户端不可用", null, null, true);
                return;
            }
            _config.Update(c => { c.targetPath = target.ExePath; });
            AppendLog(new LogEntry { Level = "success", Message = "已保存客户端位置：" + target.ExePath, Timestamp = DateTime.Now });
            await RefreshProbeAsync();
        }

        private async void ResetTargetButton_Click(object sender, RoutedEventArgs e)
        {
            _config.Update(c => { c.targetPath = null; });
            await RefreshProbeAsync();
        }

        private void OpenBackupsButton_Click(object sender, RoutedEventArgs e)
        {
            try
            {
                Directory.CreateDirectory(_patcher.BackupDirectory);
                Process.Start(new ProcessStartInfo { FileName = _patcher.BackupDirectory, UseShellExecute = true });
            }
            catch (Exception ex)
            {
                ShowNotice("无法打开备份目录：" + ex.Message, null, null, true);
            }
        }

        private void OpenDataDirButton_Click(object sender, RoutedEventArgs e)
        {
            try
            {
                Directory.CreateDirectory(_userDataDir);
                Process.Start(new ProcessStartInfo { FileName = _userDataDir, UseShellExecute = true });
            }
            catch (Exception ex)
            {
                ShowNotice("无法打开数据目录：" + ex.Message, null, null, true);
            }
        }

        private void ClearLogsButton_Click(object sender, RoutedEventArgs e)
        {
            LogBox.Document.Blocks.Clear();
            _logCount = 0;
            LatestLogSummary.Text = "暂无运行记录";
            LatestLogDot.Fill = (Brush)FindResource("NeutralPillFg");
            UpdateLogToggleLabel();
        }

        private void NoticeCloseButton_Click(object sender, RoutedEventArgs e)
        {
            HideNotice();
        }

        private async void NoticeActionButton_Click(object sender, RoutedEventArgs e)
        {
            Func<Task> handler = _noticeHandler;
            if (handler != null)
            {
                await handler();
            }
        }

        private void ProxyInputBox_TextChanged(object sender, TextChangedEventArgs e)
        {
            if (_suppressInputDirty) return;
            _proxyInputDirty = true;
            SettingsSavedText.Text = string.Empty;
        }

        private void ExtraArgsInputBox_TextChanged(object sender, TextChangedEventArgs e)
        {
            if (_suppressInputDirty) return;
            _extraArgsDirty = true;
            SettingsSavedText.Text = string.Empty;
        }

        private async void AutoDetectProxyButton_Click(object sender, RoutedEventArgs e)
        {
            string manualUrl = ProxyInputBox.Text;
            _proxyInputDirty = false;
            AutoDetectProxyButton.IsEnabled = false;
            AutoDetectProxyButton.Content = "正在探测…";
            SettingsSavedText.Foreground = (Brush)FindResource("TextMuted");
            SettingsSavedText.Text = "正在验证系统代理和常见本地端口…";

            try
            {
                DiscoverResult result = await DiscoverProxyAsync(manualUrl, false);
                if (!result.Ok)
                {
                    SettingsSavedText.Text = string.Empty;
                    ShowNotice(result.Error ?? "没有探测到可用代理，请手动填写。", null, null, true);
                    TabHome.IsChecked = true;
                    return;
                }
                if (!_proxyInputDirty)
                {
                    _suppressInputDirty = true;
                    ProxyInputBox.Text = result.ProxyUrl;
                    _suppressInputDirty = false;
                    SettingsSavedText.Foreground = (Brush)FindResource("SuccessBrush");
                    SettingsSavedText.Text = "已自动填入，可继续手动修改";
                }
                else
                {
                    SettingsSavedText.Text = "探测完成，未覆盖正在编辑的内容";
                }
                await RefreshProbeAsync();
            }
            catch (Exception ex)
            {
                SettingsSavedText.Text = string.Empty;
                ShowNotice("自动探测失败：" + ex.Message, null, null, true);
            }
            finally
            {
                AutoDetectProxyButton.IsEnabled = true;
                AutoDetectProxyButton.Content = "自动探测并填入";
            }
        }

        private async void SaveSettingsButton_Click(object sender, RoutedEventArgs e)
        {
            string proxyVal = (ProxyInputBox.Text ?? string.Empty).Trim();
            if (!string.IsNullOrEmpty(proxyVal) && ProxyManager.ParseProxyUrl(proxyVal) == null)
            {
                SettingsSavedText.Foreground = (Brush)FindResource("DangerBrush");
                SettingsSavedText.Text = "代理地址格式不正确，请用 http://主机:端口 或 socks5://主机:端口";
                return;
            }

            string cleanedExtra = Regex.Replace(ExtraArgsInputBox.Text ?? string.Empty, @"[\r\n\0]+", " ").Trim();
            if (cleanedExtra.Length > 2000)
            {
                SettingsSavedText.Foreground = (Brush)FindResource("DangerBrush");
                SettingsSavedText.Text = "附加启动参数过长，最多 2000 个字符";
                return;
            }

            bool autoLaunch = AutoLaunchCheckBox.IsChecked == true;
            bool autoRestore = AutoRestoreCheckBox.IsChecked == true;

            try
            {
                _config.Update(c =>
                {
                    c.proxyUrl = proxyVal;
                    c.extraArgs = cleanedExtra;
                    c.autoLaunch = autoLaunch;
                    c.autoRestore = autoRestore;
                });
                _proxyInputDirty = false;
                _extraArgsDirty = false;

                _suppressInputDirty = true;
                ProxyInputBox.Text = _config.Data.proxyUrl;
                ExtraArgsInputBox.Text = _config.Data.extraArgs;
                _suppressInputDirty = false;

                RenderLaunchArgs(LaunchArgs.BuildPreview(_config.Data.injectProxy, _config.Data.proxyUrl, _config.Data.extraArgs));
                AppendLog(new LogEntry { Level = "success", Message = "设置已保存", Timestamp = DateTime.Now });

                SettingsSavedText.Foreground = (Brush)FindResource("SuccessBrush");
                SettingsSavedText.Text = "已保存";
                _savedFeedbackTimer.Stop();
                _savedFeedbackTimer.Start();

                await RefreshProbeAsync();
            }
            catch (Exception ex)
            {
                SettingsSavedText.Foreground = (Brush)FindResource("DangerBrush");
                SettingsSavedText.Text = "保存失败：" + ex.Message;
            }
        }

        private void OpenExternalLink_Click(object sender, RoutedEventArgs e)
        {
            var btn = sender as Button;
            string url = btn != null ? btn.Tag as string : null;
            if (!string.IsNullOrEmpty(url) && url.StartsWith("https://github.com/", StringComparison.Ordinal))
            {
                try
                {
                    Process.Start(new ProcessStartInfo { FileName = url, UseShellExecute = true });
                }
                catch { }
            }
        }
    }
}
