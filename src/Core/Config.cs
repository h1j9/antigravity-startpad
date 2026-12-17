using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using System.Web.Script.Serialization;

namespace AntigravityStartpad.Core
{
    public sealed class ConfigData
    {
        public string targetPath { get; set; }
        public string proxyUrl { get; set; }
        public bool autoRestore { get; set; }
        public bool autoLaunch { get; set; }
        public bool injectProxy { get; set; }
        public bool skipRegion { get; set; }
        public string extraArgs { get; set; }
        public int settingsVersion { get; set; }

        public ConfigData()
        {
            targetPath = null;
            proxyUrl = string.Empty;
            autoRestore = true;
            autoLaunch = false;
            injectProxy = true;
            skipRegion = true;
            extraArgs = string.Empty;
            settingsVersion = 2;
        }

        public ConfigData Clone()
        {
            return new ConfigData
            {
                targetPath = targetPath,
                proxyUrl = proxyUrl ?? string.Empty,
                autoRestore = autoRestore,
                autoLaunch = autoLaunch,
                injectProxy = injectProxy,
                skipRegion = skipRegion,
                extraArgs = extraArgs ?? string.Empty,
                settingsVersion = settingsVersion
            };
        }
    }

    public static class JsonHelper
    {
        public static string SerializePretty(object value)
        {
            var serializer = new JavaScriptSerializer();
            serializer.MaxJsonLength = int.MaxValue;
            string compact = serializer.Serialize(value);
            return FormatJson(compact);
        }

        public static Dictionary<string, object> DeserializeObject(string json)
        {
            var serializer = new JavaScriptSerializer();
            serializer.MaxJsonLength = int.MaxValue;
            return serializer.Deserialize<Dictionary<string, object>>(json);
        }

        public static string FormatJson(string json)
        {
            if (string.IsNullOrEmpty(json))
            {
                return "{}";
            }
            var sb = new StringBuilder(json.Length * 2);
            bool inQuotes = false;
            bool escaped = false;
            int indent = 0;

            for (int i = 0; i < json.Length; i++)
            {
                char ch = json[i];
                if (inQuotes)
                {
                    sb.Append(ch);
                    if (escaped)
                    {
                        escaped = false;
                    }
                    else if (ch == '\\')
                    {
                        escaped = true;
                    }
                    else if (ch == '"')
                    {
                        inQuotes = false;
                    }
                    continue;
                }

                switch (ch)
                {
                    case '"':
                        inQuotes = true;
                        sb.Append(ch);
                        break;
                    case '{':
                    case '[':
                        sb.Append(ch);
                        if (i + 1 < json.Length && (json[i + 1] == '}' || json[i + 1] == ']'))
                        {
                            sb.Append(json[++i]);
                        }
                        else
                        {
                            indent++;
                            sb.AppendLine();
                            AppendIndent(sb, indent);
                        }
                        break;
                    case '}':
                    case ']':
                        indent = Math.Max(0, indent - 1);
                        sb.AppendLine();
                        AppendIndent(sb, indent);
                        sb.Append(ch);
                        break;
                    case ',':
                        sb.Append(ch);
                        sb.AppendLine();
                        AppendIndent(sb, indent);
                        break;
                    case ':':
                        sb.Append(": ");
                        break;
                    default:
                        if (!char.IsWhiteSpace(ch))
                        {
                            sb.Append(ch);
                        }
                        break;
                }
            }
            return sb.ToString();
        }

        private static void AppendIndent(StringBuilder sb, int level)
        {
            for (int i = 0; i < level * 2; i++)
            {
                sb.Append(' ');
            }
        }
    }

    public sealed class AppConfig
    {
        public string FilePath { get; private set; }
        public ConfigData Data { get; private set; }

        public AppConfig(string dir)
        {
            FilePath = Path.Combine(dir, "config.json");
            Data = new ConfigData();
            Load();
        }

        public AppConfig Load()
        {
            Dictionary<string, object> raw = null;
            try
            {
                if (!File.Exists(FilePath))
                {
                    Data = new ConfigData();
                    return this;
                }
                string text = File.ReadAllText(FilePath, Encoding.UTF8);
                raw = JsonHelper.DeserializeObject(text);
            }
            catch
            {
                Data = new ConfigData();
                return this;
            }

            if (raw == null)
            {
                Data = new ConfigData();
                return this;
            }

            var loaded = new ConfigData();
            loaded.targetPath = ReadString(raw, "targetPath", null);
            loaded.proxyUrl = ReadString(raw, "proxyUrl", string.Empty) ?? string.Empty;
            loaded.autoRestore = ReadBool(raw, "autoRestore", true);
            loaded.autoLaunch = ReadBool(raw, "autoLaunch", false);
            loaded.injectProxy = ReadBool(raw, "injectProxy", true);
            loaded.skipRegion = ReadBool(raw, "skipRegion", true);
            loaded.extraArgs = ReadString(raw, "extraArgs", string.Empty) ?? string.Empty;

            int version;
            bool hasValidVersion = TryReadInt(raw, "settingsVersion", out version);
            loaded.settingsVersion = hasValidVersion ? version : 0;

            Data = loaded;

            if (!hasValidVersion || loaded.settingsVersion < 2)
            {
                Data.autoLaunch = false;
                Data.settingsVersion = 2;
                try
                {
                    Save();
                }
                catch
                {
                    // Keep migration chance on next launch if save fails.
                }
            }

            return this;
        }

        public void Save()
        {
            string dir = Path.GetDirectoryName(FilePath);
            if (!string.IsNullOrEmpty(dir))
            {
                Directory.CreateDirectory(dir);
            }
            string json = JsonHelper.SerializePretty(Data);
            Patcher.AtomicWrite(FilePath, new UTF8Encoding(false).GetBytes(json));
        }

        public ConfigData Update(Action<ConfigData> mutator)
        {
            if (mutator != null)
            {
                mutator(Data);
            }
            Save();
            return Data;
        }

        private static string ReadString(Dictionary<string, object> dict, string key, string fallback)
        {
            object value;
            if (!dict.TryGetValue(key, out value) || value == null)
            {
                return fallback;
            }
            return Convert.ToString(value);
        }

        private static bool ReadBool(Dictionary<string, object> dict, string key, bool fallback)
        {
            object value;
            if (!dict.TryGetValue(key, out value) || value == null)
            {
                return fallback;
            }
            if (value is bool)
            {
                return (bool)value;
            }
            bool parsed;
            if (bool.TryParse(Convert.ToString(value), out parsed))
            {
                return parsed;
            }
            return fallback;
        }

        private static bool TryReadInt(Dictionary<string, object> dict, string key, out int result)
        {
            result = 0;
            object value;
            if (!dict.TryGetValue(key, out value) || value == null)
            {
                return false;
            }
            if (value is int)
            {
                result = (int)value;
                return true;
            }
            if (value is long)
            {
                long l = (long)value;
                if (l >= int.MinValue && l <= int.MaxValue)
                {
                    result = (int)l;
                    return true;
                }
                return false;
            }
            return false;
        }
    }
}
