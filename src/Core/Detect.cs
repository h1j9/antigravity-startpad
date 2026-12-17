using System;
using System.Collections.Generic;
using System.IO;

namespace AntigravityStartpad.Core
{
    public sealed class TargetInfo
    {
        public bool Found { get; set; }
        public string ExePath { get; set; }
        public string LanguageServerPath { get; set; }
        public string Source { get; set; }
        public string ProcessName { get; set; }
        public string Error { get; set; }
        public List<string> Candidates { get; set; }
    }

    public static class Detector
    {
        public const string ExeName = "Antigravity.exe";
        private static readonly string RelativeLanguageServer = Path.Combine("resources", Path.Combine("bin", "language_server.exe"));

        public static bool FileExists(string filePath)
        {
            if (string.IsNullOrWhiteSpace(filePath))
            {
                return false;
            }
            try
            {
                return File.Exists(filePath);
            }
            catch
            {
                return false;
            }
        }

        public static string LanguageServerFor(string exePath)
        {
            if (string.IsNullOrWhiteSpace(exePath))
            {
                return null;
            }
            string dir = Path.GetDirectoryName(exePath);
            if (string.IsNullOrEmpty(dir))
            {
                return null;
            }
            string candidate = Path.Combine(dir, RelativeLanguageServer);
            return FileExists(candidate) ? Path.GetFullPath(candidate) : null;
        }

        public static TargetInfo Pack(string exePath, string source)
        {
            if (!FileExists(exePath))
            {
                return new TargetInfo { Found = false };
            }
            string fullPath = Path.GetFullPath(exePath);
            string ls = LanguageServerFor(fullPath);
            return new TargetInfo
            {
                Found = !string.IsNullOrEmpty(ls),
                ExePath = fullPath,
                LanguageServerPath = ls,
                Source = source,
                ProcessName = Path.GetFileName(fullPath),
                Error = string.IsNullOrEmpty(ls) ? "所选程序旁边没有找到 resources/bin/language_server.exe" : null
            };
        }

        public static List<string> Candidates()
        {
            string local = Environment.GetEnvironmentVariable("LOCALAPPDATA") ?? string.Empty;
            string programFiles = Environment.GetEnvironmentVariable("ProgramFiles") ?? @"C:\Program Files";
            string programFilesX86 = Environment.GetEnvironmentVariable("ProgramFiles(x86)") ?? @"C:\Program Files (x86)";
            return new List<string>
            {
                Path.Combine(local, "Programs", "Antigravity", ExeName),
                Path.Combine(local, "Programs", "antigravity", ExeName),
                Path.Combine(programFiles, "Antigravity", ExeName),
                Path.Combine(programFilesX86, "Antigravity", ExeName)
            };
        }

        public static TargetInfo ScanPrograms(string root, int maxDepth)
        {
            if (string.IsNullOrWhiteSpace(root) || !Directory.Exists(root))
            {
                return null;
            }
            var stack = new Stack<KeyValuePair<string, int>>();
            stack.Push(new KeyValuePair<string, int>(root, 0));

            while (stack.Count > 0)
            {
                var current = stack.Pop();
                string dir = current.Key;
                int depth = current.Value;

                string[] files;
                try
                {
                    files = Directory.GetFiles(dir);
                }
                catch
                {
                    files = null;
                }

                if (files != null)
                {
                    for (int i = 0; i < files.Length; i++)
                    {
                        string name = Path.GetFileName(files[i]);
                        if (string.Equals(name, ExeName, StringComparison.OrdinalIgnoreCase))
                        {
                            TargetInfo packed = Pack(files[i], "auto:scan");
                            if (packed.Found)
                            {
                                return packed;
                            }
                        }
                    }
                }

                if (depth + 1 >= maxDepth)
                {
                    continue;
                }

                string[] subdirs;
                try
                {
                    subdirs = Directory.GetDirectories(dir);
                }
                catch
                {
                    subdirs = null;
                }

                if (subdirs != null)
                {
                    for (int i = 0; i < subdirs.Length; i++)
                    {
                        string subName = Path.GetFileName(subdirs[i]);
                        if (string.Equals(subName, "node_modules", StringComparison.OrdinalIgnoreCase) ||
                            string.Equals(subName, ".git", StringComparison.OrdinalIgnoreCase))
                        {
                            continue;
                        }
                        stack.Push(new KeyValuePair<string, int>(subdirs[i], depth + 1));
                    }
                }
            }
            return null;
        }

        public static TargetInfo Detect()
        {
            var known = Candidates();
            for (int i = 0; i < known.Count; i++)
            {
                TargetInfo packed = Pack(known[i], "auto:known-location");
                if (packed.Found)
                {
                    return packed;
                }
            }
            string localPrograms = Path.Combine(Environment.GetEnvironmentVariable("LOCALAPPDATA") ?? string.Empty, "Programs");
            TargetInfo scanned = ScanPrograms(localPrograms, 4);
            if (scanned != null)
            {
                return scanned;
            }
            return new TargetInfo
            {
                Found = false,
                Candidates = known
            };
        }

        public static TargetInfo ResolveSaved(string savedPath)
        {
            if (!string.IsNullOrWhiteSpace(savedPath))
            {
                TargetInfo saved = Pack(savedPath, "saved");
                if (saved.Found)
                {
                    return saved;
                }
            }
            return Detect();
        }
    }
}
