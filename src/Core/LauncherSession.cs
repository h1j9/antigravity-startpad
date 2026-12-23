using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Threading;
using System.Threading.Tasks;

namespace AntigravityStartpad.Core
{
    public sealed class LogEntry
    {
        public string Level { get; set; }
        public string Message { get; set; }
        public DateTime Timestamp { get; set; }
    }

    public sealed class SessionSnapshot
    {
        public string Phase { get; set; }
        public bool Busy { get; set; }
        public int? Pid { get; set; }
        public string TargetPath { get; set; }
        public string Endpoint { get; set; }
        public string LastError { get; set; }
        public bool Running { get; set; }
    }

    public sealed class SessionStartResult
    {
        public bool Ok { get; set; }
        public bool Already { get; set; }
        public bool NeedsQuit { get; set; }
        public string Message { get; set; }
        public string Error { get; set; }
        public int? Pid { get; set; }
        public string Endpoint { get; set; }
        public bool InjectedProxy { get; set; }
        public bool Patched { get; set; }
        public List<string> Args { get; set; }
        public List<RunningProcessInfo> Running { get; set; }
    }

    public sealed class SessionActionResult
    {
        public bool Ok { get; set; }
        public bool Already { get; set; }
        public string Detail { get; set; }
        public string Error { get; set; }
        public List<RunningProcessInfo> Running { get; set; }
    }

    public sealed class LaunchedProcessHandle
    {
        public int Pid { get; set; }
        public Func<bool> HasExitedFunc { get; set; }
        public Func<int> ExitCodeFunc { get; set; }
        public Action<Action<int>> SubscribeExit { get; set; }
    }

    public sealed class LauncherSession : IDisposable
    {
        private readonly AppConfig _config;
        private readonly Patcher _patcher;
        private Timer _monitorTimer;
        private int _monitorBusy;
        private int _emptyChecks;
        private LaunchedProcessHandle _child;
        private TargetInfo _target;
        private string _endpoint;
        private string _phase = "idle";
        private bool _busy;
        private string _lastError;

        // Testable hooks (default to real native implementations)
        public Func<TargetInfo, List<RunningProcessInfo>> RunningForOverride { get; set; }
        public Func<string, Task<ProxyProbeResponse>> ProxyProbeOverride { get; set; }
        public Func<string, List<string>, Dictionary<string, string>, string, LaunchedProcessHandle> ProcessLauncherOverride { get; set; }
        public Action<IEnumerable<int>> KillInstancesOverride { get; set; }
        public int LaunchVerifyDelayMs { get; set; }

        public event Action<LogEntry> LogEmitted;
        public event Action<SessionSnapshot> StateChanged;
        public event Action<bool> ClientExited;

        public string Phase { get { return _phase; } }
        public bool Busy { get { return _busy; } }

        public LauncherSession(AppConfig config, Patcher patcher)
        {
            _config = config;
            _patcher = patcher;
            LaunchVerifyDelayMs = 1400;
        }

        private void EmitLog(string level, string message)
        {
            Action<LogEntry> handler = LogEmitted;
            if (handler != null)
            {
                handler(new LogEntry { Level = level, Message = message, Timestamp = DateTime.Now });
            }
        }

        public SessionSnapshot Snapshot()
        {
            bool childAlive = _child != null && (_child.HasExitedFunc == null || !_child.HasExitedFunc());
            bool running = _target != null && RunningFor(_target).Count > 0;
            return new SessionSnapshot
            {
                Phase = _phase,
                Busy = _busy,
                Pid = childAlive ? (int?)_child.Pid : null,
                TargetPath = _target != null ? _target.ExePath : null,
                Endpoint = _endpoint,
                LastError = _lastError,
                Running = running
            };
        }

        private void NotifyChanged()
        {
            Action<SessionSnapshot> handler = StateChanged;
            if (handler != null)
            {
                handler(Snapshot());
            }
        }

        private void SetPhase(string phase)
        {
            _phase = phase;
            NotifyChanged();
        }

        public TargetInfo ResolveTarget()
        {
            return Detector.ResolveSaved(_config.Data.targetPath);
        }

        public List<RunningProcessInfo> RunningFor(TargetInfo target)
        {
            if (RunningForOverride != null)
            {
                return RunningForOverride(target);
            }
            if (target == null || string.IsNullOrEmpty(target.ExePath))
            {
                return new List<RunningProcessInfo>();
            }
            return ProcessManager.ListRunning(target.ExePath, target.LanguageServerPath);
        }

        public async Task<SessionStartResult> StartAsync()
        {
            if (_busy)
            {
                return new SessionStartResult { Ok = false, Error = "另一个启动或恢复流程正在执行，请稍候" };
            }
            if (_target != null && RunningFor(_target).Count > 0)
            {
                return new SessionStartResult { Ok = true, Already = true, Message = "反重力已经在运行" };
            }

            _busy = true;
            _lastError = null;
            bool patchApplied = false;
            bool wantProxy = _config.Data.injectProxy;
            bool wantPatch = _config.Data.skipRegion;

            try
            {
                SetPhase("checking");
                TargetInfo target = ResolveTarget();
                if (!target.Found)
                {
                    throw new InvalidOperationException(target.Error ?? "没有找到 Antigravity，请手动选择 Antigravity.exe");
                }
                _target = target;
                EmitLog("info", "已找到客户端：" + target.ExePath);

                List<RunningProcessInfo> running = RunningFor(target);
                if (running.Count > 0)
                {
                    _busy = false;
                    SetPhase("idle");
                    return new SessionStartResult
                    {
                        Ok = false,
                        NeedsQuit = true,
                        Running = running,
                        Error = "检测到未由本启动台处理的残留实例"
                    };
                }

                ProxyCheckResult endpoint = null;
                if (wantProxy)
                {
                    string proxyUrl = (_config.Data.proxyUrl ?? string.Empty).Trim();
                    if (string.IsNullOrEmpty(proxyUrl))
                    {
                        throw new InvalidOperationException("请先在“设置”中填写本地代理地址和端口，或在启动页关闭“注入代理”");
                    }
                    EmitLog("info", string.Format("正在验证本地代理 {0}（不开 TUN）", proxyUrl));
                    Func<string, Task<ProxyProbeResponse>> prober = ProxyProbeOverride ?? ProxyManager.ProbeAsync;
                    ProxyProbeResponse checkedProxy = await prober(proxyUrl).ConfigureAwait(false);
                    if (!checkedProxy.Ok)
                    {
                        throw new InvalidOperationException(checkedProxy.Error);
                    }
                    endpoint = checkedProxy.Result;
                    _endpoint = ProxyManager.Redact(endpoint);
                    if (endpoint.ModelOk)
                    {
                        EmitLog("success", string.Format("代理握手通过：{0}（{1}，{2}ms）", _endpoint, endpoint.Kind, endpoint.Rtt));
                    }
                    else
                    {
                        EmitLog("warning", string.Format("登录服务可通过，但模型服务握手失败：{0}；仍将尝试启动", endpoint.ModelDetail));
                    }
                }
                else
                {
                    _endpoint = null;
                    EmitLog("info", "“注入代理”已关闭：本次不注入代理");
                }

                if (wantPatch)
                {
                    SetPhase("patching");
                    PatchOperationResult patched = await Task.Run(() => _patcher.Apply(target.LanguageServerPath)).ConfigureAwait(false);
                    patchApplied = true;
                    EmitLog("success", patched.Detail);
                }
                else
                {
                    EmitLog("info", "“跳过位置限制”已关闭：本次不修改客户端文件");
                }

                SetPhase("launching");
                Dictionary<string, string> envOverrides = wantProxy ? ProxyManager.BuildEnv(endpoint) : null;
                BuiltLaunchArgs launch = LaunchArgs.BuildLaunchArgs(wantProxy, endpoint, _config.Data.extraArgs);
                if (launch.Dropped.Count > 0)
                {
                    EmitLog("warning", string.Format("已忽略附加参数中的 {0}：代理参数由启动台自动生成，客户端路径也不需要手填", string.Join("、", launch.Dropped)));
                }
                if (launch.Extra.Count > 0)
                {
                    EmitLog("info", "附加启动参数：" + string.Join(" ", launch.Extra));
                }

                int? earlyExitCode = null;
                LaunchedProcessHandle handle = LaunchProcess(target.ExePath, launch.Args, envOverrides, Path.GetDirectoryName(target.ExePath));
                _child = handle;

                if (handle.SubscribeExit != null)
                {
                    handle.SubscribeExit(code =>
                    {
                        earlyExitCode = code;
                        if (_phase == "running")
                        {
                            Task.Delay(500).ContinueWith(_ => CheckExitedAsync());
                        }
                    });
                }

                if (LaunchVerifyDelayMs > 0)
                {
                    await Task.Delay(LaunchVerifyDelayMs).ConfigureAwait(false);
                }

                if (earlyExitCode.HasValue)
                {
                    throw new InvalidOperationException(string.Format("反重力启动后立即退出（代码 {0}），可能有残留实例或单实例锁", earlyExitCode.Value));
                }

                _emptyChecks = 0;
                SetPhase("running");
                string startedMsg = (wantProxy && wantPatch)
                    ? "反重力已启动，已跳过位置限制并注入代理；代理仅注入这棵进程树，localhost 保持直连"
                    : wantProxy
                        ? "反重力已启动，已注入代理；本次未修改客户端文件"
                        : wantPatch
                            ? "反重力已启动，已跳过位置限制；本次未注入代理"
                            : "反重力已按原样启动：未注入代理，也未修改客户端文件";
                EmitLog("success", startedMsg);
                StartMonitor();

                return new SessionStartResult
                {
                    Ok = true,
                    Pid = handle.Pid,
                    Endpoint = _endpoint,
                    InjectedProxy = wantProxy,
                    Patched = wantPatch,
                    Args = launch.Args
                };
            }
            catch (Exception ex)
            {
                StopMonitor();
                if (patchApplied && _target != null && !string.IsNullOrEmpty(_target.LanguageServerPath))
                {
                    try
                    {
                        _patcher.Restore(_target.LanguageServerPath);
                        EmitLog("info", "启动未完成，补丁已自动回滚");
                    }
                    catch (Exception restoreEx)
                    {
                        EmitLog("error", "启动失败后的自动回滚未完成：" + restoreEx.Message);
                    }
                }
                _lastError = ex.Message;
                EmitLog("error", ex.Message);
                SetPhase("error");
                return new SessionStartResult { Ok = false, Error = ex.Message };
            }
            finally
            {
                _busy = false;
                NotifyChanged();
            }
        }

        private LaunchedProcessHandle LaunchProcess(string exePath, List<string> args, Dictionary<string, string> envOverrides, string cwd)
        {
            if (ProcessLauncherOverride != null)
            {
                return ProcessLauncherOverride(exePath, args, envOverrides, cwd);
            }

            var psi = new ProcessStartInfo
            {
                FileName = exePath,
                Arguments = LaunchArgs.FormatWindowsArguments(args),
                WorkingDirectory = cwd,
                UseShellExecute = false,
                CreateNoWindow = false
            };

            if (envOverrides != null)
            {
                // ProcessStartInfo.Environment preserves exact key casing on .NET 4.6+
                // while Windows matches variable lookups case-insensitively.
                psi.Environment["HTTP_PROXY"] = envOverrides["HTTP_PROXY"];
                psi.Environment["HTTPS_PROXY"] = envOverrides["HTTPS_PROXY"];
                psi.Environment["ALL_PROXY"] = envOverrides["ALL_PROXY"];
                psi.Environment["NO_PROXY"] = envOverrides["NO_PROXY"];
            }

            var proc = new Process();
            proc.StartInfo = psi;
            proc.EnableRaisingEvents = true;
            if (!proc.Start())
            {
                throw new InvalidOperationException("启动失败：无法创建客户端进程");
            }

            return new LaunchedProcessHandle
            {
                Pid = proc.Id,
                HasExitedFunc = () =>
                {
                    try { return proc.HasExited; } catch { return true; }
                },
                ExitCodeFunc = () =>
                {
                    try { return proc.ExitCode; } catch { return -1; }
                },
                SubscribeExit = cb =>
                {
                    proc.Exited += (s, e) =>
                    {
                        int code = 0;
                        try { code = proc.ExitCode; } catch { }
                        cb(code);
                        try { proc.Dispose(); } catch { }
                    };
                }
            };
        }

        public void StartMonitor()
        {
            StopMonitor();
            _monitorTimer = new Timer(_ => { var ignored = CheckExitedAsync(); }, null, 2000, 2000);
        }

        public void StopMonitor()
        {
            Timer t = Interlocked.Exchange(ref _monitorTimer, null);
            if (t != null)
            {
                t.Dispose();
            }
        }

        public async Task CheckExitedAsync()
        {
            if (_target == null || _phase != "running" || _busy)
            {
                return;
            }
            if (Interlocked.CompareExchange(ref _monitorBusy, 1, 0) != 0)
            {
                return;
            }
            try
            {
                List<RunningProcessInfo> running;
                try
                {
                    running = RunningFor(_target);
                }
                catch
                {
                    return;
                }

                if (running.Count > 0)
                {
                    _emptyChecks = 0;
                    return;
                }

                _emptyChecks++;
                if (_emptyChecks < 3)
                {
                    return;
                }

                await FinishClientExitAsync().ConfigureAwait(false);
            }
            finally
            {
                Interlocked.Exchange(ref _monitorBusy, 0);
            }
        }

        public async Task FinishClientExitAsync()
        {
            if (_busy)
            {
                return;
            }
            _busy = true;
            StopMonitor();
            EmitLog("info", !string.IsNullOrEmpty(_endpoint) ? "检测到反重力已退出，进程级代理环境随之消失" : "检测到反重力已退出");

            try
            {
                if (_config.Data.autoRestore && _target != null)
                {
                    PatchInspection inspection = await Task.Run(() => _patcher.Inspect(_target.LanguageServerPath)).ConfigureAwait(false);
                    if (inspection.Status == "patched" || inspection.Status == "partial" || inspection.Restorable)
                    {
                        SetPhase("restoring");
                        PatchOperationResult restored = await Task.Run(() => _patcher.Restore(_target.LanguageServerPath)).ConfigureAwait(false);
                        EmitLog("success", restored.Detail);
                    }
                    else
                    {
                        EmitLog("info", "客户端文件是原版，无需恢复");
                    }
                }
                else
                {
                    EmitLog("warning", "按设置保留文件补丁；代理环境仍已随进程退出");
                }

                SetPhase("idle");
                Action<bool> exited = ClientExited;
                if (exited != null)
                {
                    exited(_config.Data.autoRestore);
                }
            }
            catch (Exception ex)
            {
                _lastError = ex.Message;
                EmitLog("error", "自动恢复失败：" + ex.Message);
                SetPhase("error");
            }
            finally
            {
                _busy = false;
                NotifyChanged();
            }
        }

        public async Task<SessionActionResult> RestoreNowAsync()
        {
            if (_busy)
            {
                return new SessionActionResult { Ok = false, Error = "当前有任务正在执行" };
            }
            TargetInfo target = ResolveTarget();
            if (!target.Found)
            {
                return new SessionActionResult { Ok = false, Error = target.Error ?? "找不到客户端" };
            }
            List<RunningProcessInfo> running = RunningFor(target);
            if (running.Count > 0)
            {
                return new SessionActionResult { Ok = false, Error = "反重力仍在运行，请先正常关闭后再恢复", Running = running };
            }

            _busy = true;
            _target = target;
            try
            {
                SetPhase("restoring");
                PatchOperationResult result = await Task.Run(() => _patcher.Restore(target.LanguageServerPath)).ConfigureAwait(false);
                EmitLog("success", result.Detail);
                _lastError = null;
                SetPhase("idle");
                return new SessionActionResult { Ok = true, Already = result.Already, Detail = result.Detail };
            }
            catch (Exception ex)
            {
                _lastError = ex.Message;
                EmitLog("error", ex.Message);
                SetPhase("error");
                return new SessionActionResult { Ok = false, Error = ex.Message };
            }
            finally
            {
                _busy = false;
                NotifyChanged();
            }
        }

        public async Task<SessionActionResult> ShutdownAsync(bool forceClose = false)
        {
            TargetInfo target = ResolveTarget();
            List<RunningProcessInfo> running = target.Found ? RunningFor(target) : new List<RunningProcessInfo>();
            if (running.Count > 0)
            {
                if (!forceClose)
                {
                    return new SessionActionResult { Ok = false, Running = running, Error = "反重力仍在运行" };
                }
                EmitLog("warning", "正在结束反重力进程，以便恢复补丁并退出启动台");
                var pids = new List<int>(running.Count);
                for (int i = 0; i < running.Count; i++)
                {
                    pids.Add(running[i].Pid);
                }
                Action<IEnumerable<int>> killer = KillInstancesOverride ?? ProcessManager.KillInstances;
                await Task.Run(() => killer(pids)).ConfigureAwait(false);

                DateTime deadline = DateTime.UtcNow.AddSeconds(15);
                while (DateTime.UtcNow < deadline && RunningFor(target).Count > 0)
                {
                    await Task.Delay(500).ConfigureAwait(false);
                }
                if (RunningFor(target).Count > 0)
                {
                    return new SessionActionResult { Ok = false, Error = "反重力进程未能结束，已取消退出" };
                }
            }

            StopMonitor();
            if (target.Found && _config.Data.autoRestore)
            {
                PatchInspection inspection = await Task.Run(() => _patcher.Inspect(target.LanguageServerPath)).ConfigureAwait(false);
                if (inspection.Status == "patched" || inspection.Status == "partial" || inspection.Restorable)
                {
                    PatchOperationResult restored = await Task.Run(() => _patcher.Restore(target.LanguageServerPath)).ConfigureAwait(false);
                    EmitLog("success", restored.Detail);
                }
            }
            return new SessionActionResult { Ok = true };
        }

        public void Dispose()
        {
            StopMonitor();
        }
    }
}
