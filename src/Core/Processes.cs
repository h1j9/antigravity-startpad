using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;

namespace AntigravityStartpad.Core
{
    public sealed class RunningProcessInfo
    {
        public string Name { get; set; }
        public int Pid { get; set; }
    }

    public static class ProcessManager
    {
        public static List<RunningProcessInfo> ListRunning(string targetPath, string languageServerPath)
        {
            var result = new List<RunningProcessInfo>();
            if (string.IsNullOrWhiteSpace(targetPath))
            {
                return result;
            }

            int selfPid = Process.GetCurrentProcess().Id;
            var expectedBaseNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            string targetBase = Path.GetFileNameWithoutExtension(targetPath);
            if (!string.IsNullOrEmpty(targetBase))
            {
                expectedBaseNames.Add(targetBase);
            }
            if (!string.IsNullOrWhiteSpace(languageServerPath))
            {
                string lsBase = Path.GetFileNameWithoutExtension(languageServerPath);
                if (!string.IsNullOrEmpty(lsBase))
                {
                    expectedBaseNames.Add(lsBase);
                }
            }

            foreach (string procName in expectedBaseNames)
            {
                Process[] procs;
                try
                {
                    procs = Process.GetProcessesByName(procName);
                }
                catch
                {
                    continue;
                }

                for (int i = 0; i < procs.Length; i++)
                {
                    Process p = procs[i];
                    try
                    {
                        if (p.Id == selfPid)
                        {
                            continue;
                        }
                        result.Add(new RunningProcessInfo
                        {
                            Name = p.ProcessName + ".exe",
                            Pid = p.Id
                        });
                    }
                    catch
                    {
                        // Process may have exited during enumeration.
                    }
                    finally
                    {
                        p.Dispose();
                    }
                }
            }

            return result;
        }

        public static void KillInstances(IEnumerable<int> pids)
        {
            if (pids == null)
            {
                return;
            }

            int selfPid = Process.GetCurrentProcess().Id;
            var roots = new HashSet<int>();
            foreach (int pid in pids)
            {
                if (pid > 0 && pid != selfPid)
                {
                    roots.Add(pid);
                }
            }
            if (roots.Count == 0)
            {
                return;
            }

            // Use Win32 Toolhelp32 snapshot to terminate each target and its descendant processes
            // in-process, without spawning taskkill.exe.
            var tree = NativeMethods.BuildProcessTree();
            var toKill = new List<int>();
            var visited = new HashSet<int>();

            foreach (int root in roots)
            {
                CollectDescendantsPostOrder(root, tree, visited, toKill, selfPid);
            }

            for (int i = 0; i < toKill.Count; i++)
            {
                KillSingle(toKill[i]);
            }
        }

        private static void CollectDescendantsPostOrder(int pid, Dictionary<int, List<int>> tree, HashSet<int> visited, List<int> output, int selfPid)
        {
            if (pid <= 0 || pid == selfPid || !visited.Add(pid))
            {
                return;
            }
            List<int> children;
            if (tree.TryGetValue(pid, out children))
            {
                for (int i = 0; i < children.Count; i++)
                {
                    CollectDescendantsPostOrder(children[i], tree, visited, output, selfPid);
                }
            }
            output.Add(pid);
        }

        private static void KillSingle(int pid)
        {
            try
            {
                using (Process proc = Process.GetProcessById(pid))
                {
                    if (!proc.HasExited)
                    {
                        proc.Kill();
                        proc.WaitForExit(3000);
                    }
                }
            }
            catch
            {
                // Already exited or inaccessible.
            }
        }
    }
}
