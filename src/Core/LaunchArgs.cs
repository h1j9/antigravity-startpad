using System;
using System.Collections.Generic;
using System.Text;

namespace AntigravityStartpad.Core
{
    public sealed class ParsedExtraArgs
    {
        public List<string> Args { get; set; }
        public List<string> Dropped { get; set; }

        public ParsedExtraArgs()
        {
            Args = new List<string>();
            Dropped = new List<string>();
        }
    }

    public sealed class BuiltLaunchArgs
    {
        public List<string> Args { get; set; }
        public List<string> Defaults { get; set; }
        public List<string> Extra { get; set; }
        public List<string> Dropped { get; set; }
    }

    public sealed class LaunchArgsPreview
    {
        public List<string> Defaults { get; set; }
        public bool ProxyOff { get; set; }
        public string ExtraArgsText { get; set; }
        public List<string> Extra { get; set; }
        public List<string> Dropped { get; set; }
    }

    public static class LaunchArgs
    {
        public const string BypassArgument = "--proxy-bypass-list=localhost;127.0.0.1;[::1]";
        public static readonly string[] ReservedFlags = new string[] { "--proxy-server", "--proxy-bypass-list" };

        public static List<string> TokenizeArgs(string text)
        {
            var tokens = new List<string>();
            if (string.IsNullOrEmpty(text))
            {
                return tokens;
            }

            var current = new StringBuilder();
            char quote = '\0';
            bool started = false;

            for (int i = 0; i < text.Length; i++)
            {
                char ch = text[i];
                if (quote != '\0')
                {
                    if (ch == quote)
                    {
                        quote = '\0';
                    }
                    else
                    {
                        current.Append(ch);
                    }
                    continue;
                }

                if (ch == '"' || ch == '\'')
                {
                    quote = ch;
                    started = true;
                    continue;
                }

                if (char.IsWhiteSpace(ch))
                {
                    if (started && current.Length > 0)
                    {
                        tokens.Add(current.ToString());
                    }
                    current.Length = 0;
                    started = false;
                    continue;
                }

                current.Append(ch);
                started = true;
            }

            if (started && current.Length > 0)
            {
                tokens.Add(current.ToString());
            }

            return tokens;
        }

        public static ParsedExtraArgs ParseExtraArgs(string text)
        {
            var result = new ParsedExtraArgs();
            var tokens = TokenizeArgs(text);
            for (int i = 0; i < tokens.Count; i++)
            {
                string token = tokens[i];
                int eqIndex = token.IndexOf('=');
                string flag = (eqIndex >= 0 ? token.Substring(0, eqIndex) : token).ToLowerInvariant();
                if (IsReservedFlag(flag))
                {
                    result.Dropped.Add(flag);
                }
                else if (i == 0 && token.EndsWith("antigravity.exe", StringComparison.OrdinalIgnoreCase))
                {
                    result.Dropped.Add(token);
                }
                else
                {
                    result.Args.Add(token);
                }
            }
            return result;
        }

        public static List<string> DefaultArgsFor(string proxyUrl)
        {
            ProxyEndpoint ep = ProxyManager.ParseProxyUrl(proxyUrl);
            if (ep == null)
            {
                string hint = !string.IsNullOrWhiteSpace(proxyUrl) ? "代理地址格式不正确" : "自动探测后填入";
                return new List<string>
                {
                    "--proxy-server=" + hint,
                    BypassArgument
                };
            }
            string scheme = (ep.Scheme == "socks5" || ep.Scheme == "https") ? ep.Scheme : "http";
            return new List<string>
            {
                string.Format("--proxy-server={0}://{1}:{2}", scheme, ep.Host, ep.Port),
                BypassArgument
            };
        }

        public static LaunchArgsPreview BuildPreview(bool wantProxy, string proxyUrl, string extraArgs)
        {
            string extraText = extraArgs ?? string.Empty;
            ParsedExtraArgs parsed = ParseExtraArgs(extraText);
            return new LaunchArgsPreview
            {
                Defaults = wantProxy ? DefaultArgsFor(proxyUrl) : new List<string>(),
                ProxyOff = !wantProxy,
                ExtraArgsText = extraText,
                Extra = parsed.Args,
                Dropped = parsed.Dropped
            };
        }

        public static BuiltLaunchArgs BuildLaunchArgs(bool wantProxy, ProxyCheckResult endpoint, string extraArgs)
        {
            var defaults = new List<string>();
            if (wantProxy && endpoint != null)
            {
                defaults.Add(ProxyManager.ProxyArgument(endpoint));
                defaults.Add(BypassArgument);
            }
            ParsedExtraArgs extra = ParseExtraArgs(extraArgs);
            var combined = new List<string>(defaults.Count + extra.Args.Count);
            combined.AddRange(defaults);
            combined.AddRange(extra.Args);

            return new BuiltLaunchArgs
            {
                Args = combined,
                Defaults = defaults,
                Extra = extra.Args,
                Dropped = extra.Dropped
            };
        }

        public static string FormatWindowsArguments(IList<string> args)
        {
            if (args == null || args.Count == 0)
            {
                return string.Empty;
            }
            var sb = new StringBuilder();
            for (int i = 0; i < args.Count; i++)
            {
                if (i > 0)
                {
                    sb.Append(' ');
                }
                sb.Append(QuoteWindowsArg(args[i] ?? string.Empty));
            }
            return sb.ToString();
        }

        private static string QuoteWindowsArg(string arg)
        {
            if (arg.Length == 0)
            {
                return "\"\"";
            }
            bool needsQuotes = false;
            for (int i = 0; i < arg.Length; i++)
            {
                char c = arg[i];
                if (char.IsWhiteSpace(c) || c == '"')
                {
                    needsQuotes = true;
                    break;
                }
            }
            if (!needsQuotes)
            {
                return arg;
            }

            var sb = new StringBuilder();
            sb.Append('"');
            int backslashes = 0;
            for (int i = 0; i < arg.Length; i++)
            {
                char c = arg[i];
                if (c == '\\')
                {
                    backslashes++;
                }
                else if (c == '"')
                {
                    sb.Append('\\', backslashes * 2 + 1);
                    sb.Append('"');
                    backslashes = 0;
                }
                else
                {
                    if (backslashes > 0)
                    {
                        sb.Append('\\', backslashes);
                        backslashes = 0;
                    }
                    sb.Append(c);
                }
            }
            if (backslashes > 0)
            {
                sb.Append('\\', backslashes * 2);
            }
            sb.Append('"');
            return sb.ToString();
        }

        private static bool IsReservedFlag(string flag)
        {
            for (int i = 0; i < ReservedFlags.Length; i++)
            {
                if (string.Equals(flag, ReservedFlags[i], StringComparison.OrdinalIgnoreCase))
                {
                    return true;
                }
            }
            return false;
        }
    }
}
