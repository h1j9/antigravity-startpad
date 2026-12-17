using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Net.Sockets;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Win32;

namespace AntigravityStartpad.Core
{
    public sealed class ProxyEndpoint
    {
        public string Host { get; set; }
        public int Port { get; set; }
        public string Scheme { get; set; }
        public string User { get; set; }
        public string Pass { get; set; }
        public string Origin { get; set; }
    }

    public sealed class HandshakeOutcome
    {
        public bool Ok { get; set; }
        public string Reason { get; set; }
        public int Rtt { get; set; }
    }

    public sealed class ProxyCheckResult
    {
        public string Host { get; set; }
        public int Port { get; set; }
        public string Scheme { get; set; }
        public string User { get; set; }
        public string Pass { get; set; }
        public string Origin { get; set; }
        public string Kind { get; set; }
        public bool LoginOk { get; set; }
        public bool ModelOk { get; set; }
        public string LoginDetail { get; set; }
        public string ModelDetail { get; set; }
        public int Rtt { get; set; }

        public static ProxyCheckResult FromEndpoint(ProxyEndpoint ep)
        {
            return new ProxyCheckResult
            {
                Host = ep.Host,
                Port = ep.Port,
                Scheme = ep.Scheme,
                User = ep.User,
                Pass = ep.Pass,
                Origin = ep.Origin
            };
        }
    }

    public sealed class ProxyProbeResponse
    {
        public bool Ok { get; set; }
        public ProxyCheckResult Result { get; set; }
        public string Error { get; set; }
    }

    public sealed class ProxyScanResponse
    {
        public List<ProxyCheckResult> Results { get; set; }
        public ProxyCheckResult Best { get; set; }
    }

    public static class ProxyManager
    {
        public const string LoginHost = "accounts.google.com";
        public const int LoginPort = 443;
        public const string ModelHost = "daily-cloudcode-pa.googleapis.com";
        public const int ModelPort = 443;

        public static readonly int[] CommonProxyPorts = new int[] { 10808, 10809, 7890, 7897, 7891, 1080, 20171, 8118 };

        private static readonly Regex PortOnlyRegex = new Regex(@"^\d{2,5}$", RegexOptions.Compiled);
        private static readonly Regex HasSchemeRegex = new Regex(@"^[a-z][a-z0-9+.-]*://", RegexOptions.Compiled | RegexOptions.IgnoreCase);
        private static readonly Regex HttpStatusRegex = new Regex(@"HTTP/\d(?:\.\d)?\s+(\d{3})", RegexOptions.Compiled | RegexOptions.IgnoreCase);

        public static ProxyEndpoint ParseProxyUrl(string input, string fallbackScheme = "http")
        {
            if (string.IsNullOrWhiteSpace(input))
            {
                return null;
            }
            string raw = input.Trim();
            if (PortOnlyRegex.IsMatch(raw))
            {
                raw = "127.0.0.1:" + raw;
            }
            string withScheme = HasSchemeRegex.IsMatch(raw) ? raw : (fallbackScheme + "://" + raw);

            Uri uri;
            if (!Uri.TryCreate(withScheme, UriKind.Absolute, out uri))
            {
                return null;
            }

            string scheme = (uri.Scheme ?? string.Empty).ToLowerInvariant();
            if (scheme != "http" && scheme != "https" && scheme != "socks5")
            {
                return null;
            }
            if (string.IsNullOrWhiteSpace(uri.Host))
            {
                return null;
            }

            int port = uri.Port;
            if (port < 0)
            {
                port = scheme == "socks5" ? 1080 : 80;
            }
            if (port < 1 || port > 65535)
            {
                return null;
            }

            string user = null;
            string pass = null;
            if (!string.IsNullOrEmpty(uri.UserInfo))
            {
                int colon = uri.UserInfo.IndexOf(':');
                if (colon >= 0)
                {
                    user = Uri.UnescapeDataString(uri.UserInfo.Substring(0, colon));
                    pass = Uri.UnescapeDataString(uri.UserInfo.Substring(colon + 1));
                }
                else
                {
                    user = Uri.UnescapeDataString(uri.UserInfo);
                }
                if (string.IsNullOrEmpty(user)) user = null;
                if (string.IsNullOrEmpty(pass)) pass = null;
            }

            return new ProxyEndpoint
            {
                Host = uri.Host,
                Port = port,
                Scheme = scheme,
                User = user,
                Pass = pass
            };
        }

        public static async Task<HandshakeOutcome> HttpConnectAsync(ProxyEndpoint ep, string targetHost, int targetPort, int timeoutMs = 3500)
        {
            var sw = Stopwatch.StartNew();
            using (var client = new TcpClient())
            using (var cts = new CancellationTokenSource(timeoutMs))
            {
                try
                {
                    Task connectTask = client.ConnectAsync(ep.Host, ep.Port);
                    Task completed = await Task.WhenAny(connectTask, Task.Delay(timeoutMs, cts.Token)).ConfigureAwait(false);
                    if (completed != connectTask)
                    {
                        client.Close();
                        return new HandshakeOutcome { Ok = false, Reason = "连接超时", Rtt = (int)sw.ElapsedMilliseconds };
                    }
                    await connectTask.ConfigureAwait(false);

                    NetworkStream stream = client.GetStream();
                    string auth = string.Empty;
                    if (!string.IsNullOrEmpty(ep.User))
                    {
                        string cred = Convert.ToBase64String(Encoding.UTF8.GetBytes(ep.User + ":" + (ep.Pass ?? string.Empty)));
                        auth = "\r\nProxy-Authorization: Basic " + cred;
                    }
                    string reqStr = string.Format("CONNECT {0}:{1} HTTP/1.1\r\nHost: {0}:{1}{2}\r\n\r\n", targetHost, targetPort, auth);
                    byte[] reqBytes = Encoding.ASCII.GetBytes(reqStr);

                    await WriteWithTimeoutAsync(stream, reqBytes, 0, reqBytes.Length, sw, timeoutMs, cts.Token).ConfigureAwait(false);

                    var buf = new byte[1024];
                    var response = new StringBuilder();
                    while (true)
                    {
                        int read = await ReadWithTimeoutAsync(stream, buf, 0, buf.Length, sw, timeoutMs, cts.Token).ConfigureAwait(false);
                        if (read <= 0)
                        {
                            return new HandshakeOutcome { Ok = false, Reason = "连接已关闭", Rtt = (int)sw.ElapsedMilliseconds };
                        }
                        response.Append(Encoding.GetEncoding(28591).GetString(buf, 0, read));
                        string text = response.ToString();
                        if (text.Contains("\r\n\r\n") || text.Contains("\n\n"))
                        {
                            Match m = HttpStatusRegex.Match(text);
                            if (m.Success)
                            {
                                string code = m.Groups[1].Value;
                                return new HandshakeOutcome
                                {
                                    Ok = code == "200",
                                    Reason = "HTTP CONNECT " + code,
                                    Rtt = (int)sw.ElapsedMilliseconds
                                };
                            }
                            return new HandshakeOutcome { Ok = false, Reason = "返回内容不是 HTTP 代理响应", Rtt = (int)sw.ElapsedMilliseconds };
                        }
                        if (response.Length > 16384)
                        {
                            return new HandshakeOutcome { Ok = false, Reason = "返回内容不是 HTTP 代理响应", Rtt = (int)sw.ElapsedMilliseconds };
                        }
                    }
                }
                catch (TimeoutException)
                {
                    return new HandshakeOutcome { Ok = false, Reason = "连接超时", Rtt = (int)sw.ElapsedMilliseconds };
                }
                catch (SocketException ex)
                {
                    return new HandshakeOutcome { Ok = false, Reason = ex.SocketErrorCode.ToString(), Rtt = (int)sw.ElapsedMilliseconds };
                }
                catch (Exception ex)
                {
                    return new HandshakeOutcome { Ok = false, Reason = ex.Message, Rtt = (int)sw.ElapsedMilliseconds };
                }
            }
        }

        public static async Task<HandshakeOutcome> Socks5ConnectAsync(ProxyEndpoint ep, string targetHost, int targetPort, int timeoutMs = 3500)
        {
            var sw = Stopwatch.StartNew();
            using (var client = new TcpClient())
            using (var cts = new CancellationTokenSource(timeoutMs))
            {
                try
                {
                    Task connectTask = client.ConnectAsync(ep.Host, ep.Port);
                    Task completed = await Task.WhenAny(connectTask, Task.Delay(timeoutMs, cts.Token)).ConfigureAwait(false);
                    if (completed != connectTask)
                    {
                        client.Close();
                        return new HandshakeOutcome { Ok = false, Reason = "连接超时", Rtt = (int)sw.ElapsedMilliseconds };
                    }
                    await connectTask.ConfigureAwait(false);

                    NetworkStream stream = client.GetStream();
                    byte[] greeting = new byte[] { 0x05, 0x01, 0x00 };
                    await WriteWithTimeoutAsync(stream, greeting, 0, greeting.Length, sw, timeoutMs, cts.Token).ConfigureAwait(false);

                    byte[] phase0 = await ReadExactAsync(stream, 2, sw, timeoutMs, cts.Token).ConfigureAwait(false);
                    if (phase0 == null)
                    {
                        return new HandshakeOutcome { Ok = false, Reason = "连接已关闭", Rtt = (int)sw.ElapsedMilliseconds };
                    }
                    if (phase0[0] != 0x05 || phase0[1] != 0x00)
                    {
                        return new HandshakeOutcome { Ok = false, Reason = "SOCKS5 握手被拒绝", Rtt = (int)sw.ElapsedMilliseconds };
                    }

                    byte[] hostBytes = Encoding.UTF8.GetBytes(targetHost);
                    byte[] req = new byte[5 + hostBytes.Length + 2];
                    req[0] = 0x05;
                    req[1] = 0x01;
                    req[2] = 0x00;
                    req[3] = 0x03;
                    req[4] = (byte)hostBytes.Length;
                    Buffer.BlockCopy(hostBytes, 0, req, 5, hostBytes.Length);
                    req[5 + hostBytes.Length] = (byte)((targetPort >> 8) & 0xFF);
                    req[6 + hostBytes.Length] = (byte)(targetPort & 0xFF);

                    await WriteWithTimeoutAsync(stream, req, 0, req.Length, sw, timeoutMs, cts.Token).ConfigureAwait(false);

                    byte[] phase1 = await ReadExactAsync(stream, 4, sw, timeoutMs, cts.Token).ConfigureAwait(false);
                    if (phase1 == null)
                    {
                        return new HandshakeOutcome { Ok = false, Reason = "连接已关闭", Rtt = (int)sw.ElapsedMilliseconds };
                    }
                    if (phase1[1] == 0x00)
                    {
                        return new HandshakeOutcome { Ok = true, Reason = "SOCKS5 CONNECT 成功", Rtt = (int)sw.ElapsedMilliseconds };
                    }
                    return new HandshakeOutcome { Ok = false, Reason = "SOCKS5 返回代码 " + phase1[1], Rtt = (int)sw.ElapsedMilliseconds };
                }
                catch (TimeoutException)
                {
                    return new HandshakeOutcome { Ok = false, Reason = "连接超时", Rtt = (int)sw.ElapsedMilliseconds };
                }
                catch (SocketException ex)
                {
                    return new HandshakeOutcome { Ok = false, Reason = ex.SocketErrorCode.ToString(), Rtt = (int)sw.ElapsedMilliseconds };
                }
                catch (Exception ex)
                {
                    return new HandshakeOutcome { Ok = false, Reason = ex.Message, Rtt = (int)sw.ElapsedMilliseconds };
                }
            }
        }

        private static async Task WriteWithTimeoutAsync(NetworkStream stream, byte[] buffer, int offset, int count, Stopwatch sw, int timeoutMs, CancellationToken token)
        {
            int remaining = timeoutMs - (int)sw.ElapsedMilliseconds;
            if (remaining <= 0) throw new TimeoutException();
            Task writeTask = stream.WriteAsync(buffer, offset, count, token);
            Task completed = await Task.WhenAny(writeTask, Task.Delay(remaining, token)).ConfigureAwait(false);
            if (completed != writeTask) throw new TimeoutException();
            await writeTask.ConfigureAwait(false);
        }

        private static async Task<int> ReadWithTimeoutAsync(NetworkStream stream, byte[] buffer, int offset, int count, Stopwatch sw, int timeoutMs, CancellationToken token)
        {
            int remaining = timeoutMs - (int)sw.ElapsedMilliseconds;
            if (remaining <= 0) throw new TimeoutException();
            Task<int> readTask = stream.ReadAsync(buffer, offset, count, token);
            Task completed = await Task.WhenAny(readTask, Task.Delay(remaining, token)).ConfigureAwait(false);
            if (completed != readTask) throw new TimeoutException();
            return await readTask.ConfigureAwait(false);
        }

        private static async Task<byte[]> ReadExactAsync(NetworkStream stream, int count, Stopwatch sw, int timeoutMs, CancellationToken token)
        {
            var data = new byte[count];
            int total = 0;
            while (total < count)
            {
                int read = await ReadWithTimeoutAsync(stream, data, total, count - total, sw, timeoutMs, token).ConfigureAwait(false);
                if (read <= 0)
                {
                    return null;
                }
                total += read;
            }
            return data;
        }

        public static async Task<ProxyCheckResult> ClassifyAsync(ProxyEndpoint ep, int timeoutMs = 3000)
        {
            Task<HandshakeOutcome> httpTask = HttpConnectAsync(ep, LoginHost, LoginPort, timeoutMs);
            Task<HandshakeOutcome> socksTask = Socks5ConnectAsync(ep, LoginHost, LoginPort, timeoutMs);
            await Task.WhenAll(httpTask, socksTask).ConfigureAwait(false);

            HandshakeOutcome httpLogin = httpTask.Result;
            HandshakeOutcome socksLogin = socksTask.Result;

            string kind = (httpLogin.Ok && socksLogin.Ok) ? "mixed"
                : httpLogin.Ok ? "http"
                : socksLogin.Ok ? "socks5"
                : "dead";

            HandshakeOutcome model;
            if (kind == "dead")
            {
                model = new HandshakeOutcome { Ok = false, Reason = "代理不可达" };
            }
            else if (kind == "socks5")
            {
                model = await Socks5ConnectAsync(ep, ModelHost, ModelPort, timeoutMs).ConfigureAwait(false);
            }
            else
            {
                model = await HttpConnectAsync(ep, ModelHost, ModelPort, timeoutMs).ConfigureAwait(false);
            }

            ProxyCheckResult res = ProxyCheckResult.FromEndpoint(ep);
            res.Kind = kind;
            res.LoginOk = kind != "dead";
            res.ModelOk = model.Ok;
            res.LoginDetail = kind == "dead" ? (!string.IsNullOrEmpty(httpLogin.Reason) ? httpLogin.Reason : socksLogin.Reason) : (kind + " 握手成功");
            res.ModelDetail = model.Reason;
            res.Rtt = (kind == "socks5" ? socksLogin : httpLogin).Rtt;
            return res;
        }

        public static async Task<ProxyProbeResponse> ProbeAsync(string url)
        {
            ProxyEndpoint ep = ParseProxyUrl(url);
            if (ep == null)
            {
                return new ProxyProbeResponse { Ok = false, Error = "代理地址格式不正确", Result = null };
            }
            ProxyCheckResult result = await ClassifyAsync(ep).ConfigureAwait(false);
            return new ProxyProbeResponse
            {
                Ok = result.LoginOk,
                Result = result,
                Error = result.LoginOk ? null : string.Format("无法通过 {0} 连接 Google 登录服务：{1}", Redact(result), result.LoginDetail)
            };
        }

        // Reads Windows HKCU Internet Settings directly via Registry API (zero reg.exe subprocess).
        public static List<ProxyEndpoint> ReadSystemProxies()
        {
            var output = new List<ProxyEndpoint>();
            try
            {
                using (RegistryKey key = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Internet Settings", false))
                {
                    if (key == null)
                    {
                        return output;
                    }
                    object enableObj = key.GetValue("ProxyEnable");
                    int enabled = enableObj != null ? Convert.ToInt32(enableObj) : 0;
                    if (enabled != 1)
                    {
                        return output;
                    }
                    string server = key.GetValue("ProxyServer") as string;
                    if (string.IsNullOrWhiteSpace(server))
                    {
                        return output;
                    }

                    string[] parts = server.Trim().Split(';');
                    for (int i = 0; i < parts.Length; i++)
                    {
                        string part = parts[i];
                        int sep = part.IndexOf('=');
                        string proto = sep >= 0 ? part.Substring(0, sep).Trim().ToLowerInvariant() : "http";
                        string val = sep >= 0 ? part.Substring(sep + 1).Trim() : part.Trim();
                        if (string.IsNullOrEmpty(val))
                        {
                            continue;
                        }
                        ProxyEndpoint ep = ParseProxyUrl(val, proto == "socks" ? "socks5" : "http");
                        if (ep != null)
                        {
                            ep.Origin = "系统代理";
                            output.Add(ep);
                        }
                    }
                }
            }
            catch
            {
                // Ignore registry read failure and continue scanning common ports.
            }
            return output;
        }

        public static List<ProxyEndpoint> BuildCandidates(string manual, Func<List<ProxyEndpoint>> systemReader = null)
        {
            var raw = new List<ProxyEndpoint>();
            ProxyEndpoint manualEp = ParseProxyUrl(manual);
            if (manualEp != null)
            {
                manualEp.Origin = "手动填写";
                raw.Add(manualEp);
            }

            try
            {
                Func<List<ProxyEndpoint>> reader = systemReader ?? ReadSystemProxies;
                List<ProxyEndpoint> sys = reader();
                if (sys != null)
                {
                    raw.AddRange(sys);
                }
            }
            catch
            {
                // Continue scanning common local ports.
            }

            for (int i = 0; i < CommonProxyPorts.Length; i++)
            {
                raw.Add(new ProxyEndpoint
                {
                    Host = "127.0.0.1",
                    Port = CommonProxyPorts[i],
                    Scheme = "http",
                    Origin = "常见本地端口"
                });
            }

            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var deduped = new List<ProxyEndpoint>();
            for (int i = 0; i < raw.Count; i++)
            {
                ProxyEndpoint ep = raw[i];
                string key = ep.Host + ":" + ep.Port;
                if (seen.Add(key))
                {
                    deduped.Add(ep);
                }
            }
            return deduped;
        }

        public static async Task<ProxyScanResponse> ScanAsync(
            string manual,
            Func<List<ProxyEndpoint>> systemReader = null,
            Func<ProxyEndpoint, Task<ProxyCheckResult>> classifyOverride = null)
        {
            Func<ProxyEndpoint, Task<ProxyCheckResult>> classifier = classifyOverride ?? (ep => ClassifyAsync(ep));
            List<ProxyEndpoint> candidates = BuildCandidates(manual, systemReader);

            var tasks = new List<Task<ProxyCheckResult>>(candidates.Count);
            for (int i = 0; i < candidates.Count; i++)
            {
                ProxyEndpoint candidate = candidates[i];
                tasks.Add(Task.Run(async () =>
                {
                    try
                    {
                        return await classifier(candidate).ConfigureAwait(false);
                    }
                    catch (Exception ex)
                    {
                        ProxyCheckResult failed = ProxyCheckResult.FromEndpoint(candidate);
                        failed.Kind = "dead";
                        failed.LoginOk = false;
                        failed.ModelOk = false;
                        failed.LoginDetail = ex.Message;
                        failed.ModelDetail = ex.Message;
                        failed.Rtt = 0;
                        return failed;
                    }
                }));
            }

            ProxyCheckResult[] results = await Task.WhenAll(tasks).ConfigureAwait(false);
            var list = new List<ProxyCheckResult>(results);

            ProxyCheckResult manualBest = null;
            ProxyCheckResult modelBest = null;
            ProxyCheckResult firstUsable = null;

            for (int i = 0; i < list.Count; i++)
            {
                ProxyCheckResult r = list[i];
                if (!r.LoginOk) continue;
                if (firstUsable == null) firstUsable = r;
                if (modelBest == null && r.ModelOk) modelBest = r;
                if (manualBest == null && r.Origin == "手动填写") manualBest = r;
            }

            return new ProxyScanResponse
            {
                Results = list,
                Best = manualBest ?? modelBest ?? firstUsable
            };
        }

        public static string FormatEndpoint(string host, int port, string scheme, string user, string pass, bool includeAuth)
        {
            string auth = string.Empty;
            if (includeAuth && !string.IsNullOrEmpty(user))
            {
                auth = Uri.EscapeDataString(user) + ":" + Uri.EscapeDataString(pass ?? string.Empty) + "@";
            }
            return string.Format("{0}://{1}{2}:{3}", scheme, auth, host, port);
        }

        public static string Redact(ProxyCheckResult ep)
        {
            string scheme = !string.IsNullOrEmpty(ep.Kind)
                ? (ep.Kind == "socks5" ? "socks5" : "http")
                : (!string.IsNullOrEmpty(ep.Scheme) ? ep.Scheme : "http");
            return FormatEndpoint(ep.Host, ep.Port, scheme, ep.User, ep.Pass, false);
        }

        public static string ToProxyUrl(ProxyCheckResult ep)
        {
            string scheme = ep.Kind == "socks5" ? "socks5" : "http";
            return FormatEndpoint(ep.Host, ep.Port, scheme, ep.User, ep.Pass, true);
        }

        public static Dictionary<string, string> BuildEnv(ProxyCheckResult ep)
        {
            string httpScheme = ep.Kind == "socks5" ? "socks5" : "http";
            string httpUrl = FormatEndpoint(ep.Host, ep.Port, httpScheme, ep.User, ep.Pass, true);
            string allUrl = ep.Kind == "http" ? httpUrl : FormatEndpoint(ep.Host, ep.Port, "socks5", ep.User, ep.Pass, true);

            return new Dictionary<string, string>(StringComparer.Ordinal)
            {
                { "HTTP_PROXY", httpUrl },
                { "HTTPS_PROXY", httpUrl },
                { "http_proxy", httpUrl },
                { "https_proxy", httpUrl },
                { "ALL_PROXY", allUrl },
                { "all_proxy", allUrl },
                { "NO_PROXY", "localhost,127.0.0.1,::1" },
                { "no_proxy", "localhost,127.0.0.1,::1" }
            };
        }

        public static string ProxyArgument(ProxyCheckResult ep)
        {
            string scheme = ep.Kind == "socks5" ? "socks5" : "http";
            return string.Format("--proxy-server={0}://{1}:{2}", scheme, ep.Host, ep.Port);
        }
    }
}
