using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using AntigravityStartpad.Core;

namespace AntigravityStartpad.Tests
{
    internal static class Program
    {
        private static int _passed;
        private static int _failed;

        private static readonly byte[] ORIGINAL_X64 = new byte[] { 0x80, 0x78, 0x08, 0x00, 0x74, 0x11, 0x48, 0x8b, 0x22, 0x24, 0x33, 0x48, 0x89, 0x44, 0x60 };
        private static readonly byte[] PREFIX = new byte[] { 0x00, 0x0a, 0x0d, 0xff, 0x41, 0x42 };
        private static readonly byte[] SUFFIX = new byte[] { 0x90, 0x00, 0x0a, 0xcc, 0x55 };
        private static readonly byte[] ORIGINAL = Concat(PREFIX, ORIGINAL_X64, SUFFIX);

        private static readonly byte[] OLD_REAL = FromHex("4885db7544" + "80780800743e" + "488b542478" + "48895060" + "488b942480000000" + "48895068" + "833dcaccc909007507" + "488b742470");
        private static readonly byte[] NEW_REAL = FromHex("756a488b5c24384885db7407488b442440eb52488b442440" + "807808007447" + "488b94249000000048895060488b94249800000048895068833d6b46250b00750a" + "488bb42488000000eb18488b5058");
        private static readonly byte[] X64_242_REAL = FromHex("807808007447488b94248800000048895060");
        private static readonly byte[] ARM64_W4_242_REAL = FromHex("64204039a4010036e49749a9641406a9");
        private static readonly byte[] MODE_LS_BYTES = FromHex("00755c246080780800744a488b54247848895060488b9424800000004889506805");

        public static int Main(string[] args)
        {
            Console.OutputEncoding = Encoding.UTF8;
            RunAllAsync().GetAwaiter().GetResult();
            Console.WriteLine();
            Console.WriteLine(string.Format("TOTAL: {0} passed, {1} failed", _passed, _failed));
            return _failed == 0 ? 0 : 1;
        }

        private static async Task RunAllAsync()
        {
            // --- Config Tests ---
            Test("Config: 旧版本只迁移一次为不自动启动，之后尊重用户选择", delegate
            {
                string root = TempDir("cfg-");
                try
                {
                    File.WriteAllText(Path.Combine(root, "config.json"), "{\"autoLaunch\":true,\"proxyUrl\":\"http://127.0.0.1:18080\"}");
                    var migrated = new AppConfig(root);
                    AssertEqual(false, new ConfigData().autoLaunch);
                    AssertEqual(false, migrated.Data.autoLaunch);
                    AssertEqual(2, migrated.Data.settingsVersion);
                    AssertEqual("http://127.0.0.1:18080", migrated.Data.proxyUrl);

                    migrated.Update(c => { c.autoLaunch = true; });
                    var reopened = new AppConfig(root);
                    AssertEqual(true, reopened.Data.autoLaunch);
                    AssertEqual(2, reopened.Data.settingsVersion);
                }
                finally { CleanDir(root); }
            });

            Test("Config: 两个启动开关默认开启，缺失时保持开启，关闭后记住", delegate
            {
                string root = TempDir("cfg-modes-");
                try
                {
                    File.WriteAllText(Path.Combine(root, "config.json"), "{\"autoLaunch\":false,\"proxyUrl\":\"http://127.0.0.1:17897\",\"settingsVersion\":2}");
                    var legacy = new AppConfig(root);
                    AssertEqual(true, legacy.Data.injectProxy);
                    AssertEqual(true, legacy.Data.skipRegion);
                    legacy.Update(c => { c.injectProxy = false; });
                    var reopened = new AppConfig(root);
                    AssertEqual(false, reopened.Data.injectProxy);
                    AssertEqual(true, reopened.Data.skipRegion);
                    AssertEqual("http://127.0.0.1:17897", reopened.Data.proxyUrl);
                }
                finally { CleanDir(root); }
            });

            Test("Config: 附加启动参数默认为空，保存后能记住", delegate
            {
                string root = TempDir("cfg-args-");
                try
                {
                    File.WriteAllText(Path.Combine(root, "config.json"), "{\"settingsVersion\":2,\"proxyUrl\":\"http://127.0.0.1:7897\"}");
                    var legacy = new AppConfig(root);
                    AssertEqual(string.Empty, legacy.Data.extraArgs);
                    legacy.Update(c => { c.extraArgs = "--remote-debugging-port=0"; });
                    var reopened = new AppConfig(root);
                    AssertEqual("--remote-debugging-port=0", reopened.Data.extraArgs);
                }
                finally { CleanDir(root); }
            });

            // --- Patcher Tests ---
            Test("Patcher: x64 特征能补丁并识别，且不改变文件长度", delegate
            {
                GateResolution resolved = Patcher.ResolveGate(ORIGINAL);
                AssertEqual("unpatched", resolved.Status);
                AssertEqual(PREFIX.Length, resolved.Offset);
                byte[] patched = Patcher.ApplyGate(ORIGINAL).Data;
                AssertEqual(ORIGINAL.Length, patched.Length);
                AssertEqual("patched", Patcher.ResolveGate(patched).Status);
                AssertBytesEqual(PREFIX, Slice(patched, 0, PREFIX.Length));
                AssertBytesEqual(SUFFIX, Slice(patched, patched.Length - SUFFIX.Length, SUFFIX.Length));
            });

            Test("Patcher: arm64 特征通配任意字节，包括换行", delegate
            {
                byte[] orig = new byte[] { 0x03, 0x20, 0x40, 0x39, 0x03, 0x0a, 0x0d, 0x36, 0xaa, 0x0a, 0xbb, 0x0d, 0x03, 0x10, 0x06, 0xa9 };
                byte[] patched = Patcher.ApplyGate(orig).Data;
                AssertEqual("unpatched", Patcher.ResolveGate(orig).Status);
                AssertEqual("patched", Patcher.ResolveGate(patched).Status);
                AssertBytesEqual(new byte[] { 0x23, 0x00, 0x80, 0x52, 0x03, 0x20, 0x00, 0x39 }, Slice(patched, 0, 8));
            });

            Test("Patcher: 重复特征会拒绝猜测", delegate
            {
                AssertThrows(() => Patcher.ResolveGate(Concat(ORIGINAL_X64, ORIGINAL_X64)), "不是唯一");
            });

            Test("Patcher: 完整流程：备份、补丁、重复启动、恢复、再次补丁", delegate
            {
                string root = TempDir("patch-");
                string target = Path.Combine(root, "language_server.exe");
                string data = Path.Combine(root, "userdata");
                try
                {
                    File.WriteAllBytes(target, ORIGINAL);
                    var patcher = new Patcher(data);
                    PatchOperationResult first = patcher.Apply(target);
                    AssertEqual(false, first.Already);
                    AssertEqual("patched", Patcher.GetStatus(target));
                    AssertEqual(true, patcher.Inspect(target).Restorable);
                    string patchedHash = Patcher.FileHash(target);

                    PatchOperationResult second = patcher.Apply(target);
                    AssertEqual(true, second.Already);
                    AssertEqual(patchedHash, Patcher.FileHash(target));

                    patcher.Restore(target);
                    AssertBytesEqual(ORIGINAL, File.ReadAllBytes(target));
                    AssertEqual(false, File.Exists(patcher.SessionFile));

                    patcher.Apply(target);
                    patcher.Restore(target);
                    AssertBytesEqual(ORIGINAL, File.ReadAllBytes(target));
                }
                finally { CleanDir(root); }
            });

            await TestAsync("Patcher: 恢复完成后可重复执行退出清理", async delegate
            {
                string root = TempDir("shutdown-");
                string data = Path.Combine(root, "userdata");
                try
                {
                    string exe = Path.Combine(root, "Antigravity.exe");
                    string ls = Path.Combine(root, "resources", "bin", "language_server.exe");
                    Directory.CreateDirectory(Path.GetDirectoryName(ls));
                    File.WriteAllText(exe, "");
                    File.WriteAllBytes(ls, ORIGINAL);

                    var cfg = new AppConfig(data);
                    cfg.Update(c => { c.targetPath = exe; c.autoRestore = true; });
                    var patcher = new Patcher(data);
                    using (var session = new LauncherSession(cfg, patcher))
                    {
                        session.RunningForOverride = t => new List<RunningProcessInfo>();
                        patcher.Apply(ls);
                        SessionActionResult first = await session.ShutdownAsync(false);
                        AssertEqual(true, first.Ok);
                        AssertBytesEqual(ORIGINAL, File.ReadAllBytes(ls));

                        SessionActionResult second = await session.ShutdownAsync(false);
                        AssertEqual(true, second.Ok);
                        AssertBytesEqual(ORIGINAL, File.ReadAllBytes(ls));
                    }
                }
                finally { CleanDir(root); }
            });

            Test("Patcher: 可以接管第一个项目留下的 .agybak", delegate
            {
                string root = TempDir("agybak-");
                string target = Path.Combine(root, "language_server.exe");
                string data = Path.Combine(root, "userdata");
                try
                {
                    File.WriteAllBytes(target + ".agybak", ORIGINAL);
                    File.WriteAllBytes(target, Patcher.ApplyGate(ORIGINAL).Data);
                    var patcher = new Patcher(data);
                    PatchOperationResult res = patcher.Apply(target);
                    AssertEqual(true, res.Already);
                    AssertEqual(true, patcher.Inspect(target).Restorable);
                    patcher.Restore(target);
                    AssertBytesEqual(ORIGINAL, File.ReadAllBytes(target));
                }
                finally { CleanDir(root); }
            });

            Test("Patcher: 崩溃在补丁写入后、记录完成前，仍能恢复", delegate
            {
                string root = TempDir("crash-");
                string target = Path.Combine(root, "language_server.exe");
                string data = Path.Combine(root, "userdata");
                try
                {
                    File.WriteAllBytes(target, ORIGINAL);
                    var patcher = new Patcher(data);
                    patcher.Apply(target);
                    PatchSessionRecord rec = patcher.ReadSession();
                    rec.phase = "prepared";
                    rec.patchedHash = null;
                    patcher.SaveSession(rec);

                    var reopened = new Patcher(data);
                    reopened.Restore(target);
                    AssertBytesEqual(ORIGINAL, File.ReadAllBytes(target));
                }
                finally { CleanDir(root); }
            });

            Test("Patcher: 补丁后文件被第三方改变时拒绝覆盖", delegate
            {
                string root = TempDir("tamper-");
                string target = Path.Combine(root, "language_server.exe");
                string data = Path.Combine(root, "userdata");
                try
                {
                    File.WriteAllBytes(target, ORIGINAL);
                    var patcher = new Patcher(data);
                    patcher.Apply(target);
                    byte[] changed = Concat(File.ReadAllBytes(target), new byte[] { 0x42 });
                    File.WriteAllBytes(target, changed);
                    AssertThrows(() => patcher.Restore(target), "其他程序改变");
                    AssertBytesEqual(changed, File.ReadAllBytes(target));
                    AssertEqual(true, File.Exists(patcher.SessionFile));
                }
                finally { CleanDir(root); }
            });

            Test("Patcher: 原版备份损坏时拒绝恢复", delegate
            {
                string root = TempDir("corrupt-");
                string target = Path.Combine(root, "language_server.exe");
                string data = Path.Combine(root, "userdata");
                try
                {
                    File.WriteAllBytes(target, ORIGINAL);
                    var patcher = new Patcher(data);
                    patcher.Apply(target);
                    PatchSessionRecord rec = patcher.ReadSession();
                    byte[] damaged = (byte[])ORIGINAL.Clone();
                    damaged[0] ^= 0xFF;
                    File.WriteAllBytes(rec.backupFile, damaged);
                    AssertThrows(() => patcher.Restore(target), "哈希不匹配");
                    AssertEqual("patched", Patcher.GetStatus(target));
                }
                finally { CleanDir(root); }
            });

            Test("Patcher: 未知版本不会被修改", delegate
            {
                string root = TempDir("unknown-");
                string target = Path.Combine(root, "language_server.exe");
                string data = Path.Combine(root, "userdata");
                try
                {
                    byte[] unknown = new byte[] { 1, 2, 3, 4, 5, 6, 7, 8 };
                    File.WriteAllBytes(target, unknown);
                    var patcher = new Patcher(data);
                    AssertThrows(() => patcher.Apply(target), "没有匹配");
                    AssertBytesEqual(unknown, File.ReadAllBytes(target));
                }
                finally { CleanDir(root); }
            });

            Test("Patcher: Antigravity 2.40.0 真实字节能补丁、识别、不互相误认并完整恢复", delegate
            {
                GateResolution resolved = Patcher.ResolveGate(NEW_REAL);
                AssertEqual("unpatched", resolved.Status);
                AssertTrue(resolved.Gate.Desc.Contains("wide stack offset"), "should match wide stack offset");

                byte[] patched = Patcher.ApplyGate(NEW_REAL).Data;
                AssertEqual(NEW_REAL.Length, patched.Length);
                AssertEqual("patched", Patcher.ResolveGate(patched).Status);
                AssertTrue(Patcher.ResolveGate(patched).Gate.Desc.Contains("wide stack offset"), "patched wide gate");

                byte[] expected = FromHex(ToHex(NEW_REAL).Replace("807808007447", "c64008019090"));
                AssertBytesEqual(expected, patched);

                AssertTrue(Patcher.ResolveGate(OLD_REAL).Gate.Desc.EndsWith("x64)"), "old real gate");
                AssertTrue(Patcher.ResolveGate(Patcher.ApplyGate(OLD_REAL).Data).Gate.Desc.EndsWith("x64)"), "old patched gate");
                AssertThrows(() => Patcher.ResolveGate(Concat(NEW_REAL, NEW_REAL)), "不是唯一");

                string root = TempDir("real240-");
                string target = Path.Combine(root, "language_server.exe");
                string data = Path.Combine(root, "userdata");
                try
                {
                    File.WriteAllBytes(target, NEW_REAL);
                    var patcher = new Patcher(data);
                    AssertEqual(false, patcher.Apply(target).Already);
                    AssertEqual("patched", Patcher.GetStatus(target));
                    patcher.Restore(target);
                    AssertBytesEqual(NEW_REAL, File.ReadAllBytes(target));
                    AssertEqual("unpatched", Patcher.GetStatus(target));
                }
                finally { CleanDir(root); }
            });

            Test("Patcher: 跨 256KB 流式分块边界的特征能精确识别、补丁并恢复", delegate
            {
                string root = TempDir("boundary-");
                string target = Path.Combine(root, "language_server.exe");
                string data = Path.Combine(root, "userdata");
                try
                {
                    int boundaryOffset = Patcher.StreamChunkSize - 7;
                    byte[] big = new byte[Patcher.StreamChunkSize * 2 + 123];
                    for (int i = 0; i < big.Length; i++) big[i] = (byte)(i % 251);
                    Buffer.BlockCopy(NEW_REAL, 0, big, boundaryOffset, NEW_REAL.Length);
                    File.WriteAllBytes(target, big);

                    GateResolution res = Patcher.ResolveGateFile(target);
                    AssertEqual("unpatched", res.Status);
                    AssertTrue(res.Offset > boundaryOffset && res.Offset < boundaryOffset + NEW_REAL.Length, "offset inside boundary sig");

                    var patcher = new Patcher(data);
                    patcher.Apply(target);
                    AssertEqual("patched", Patcher.GetStatus(target));

                    patcher.Restore(target);
                    AssertEqual("unpatched", Patcher.GetStatus(target));
                    AssertEqual(Patcher.Sha256(big), Patcher.FileHash(target));
                }
                finally { CleanDir(root); }
            });

            Test("Patcher: Antigravity 2.42.0 x64 (disp32 0x88) 与 arm64 (w4) 特征识别及 ModRM 约束", delegate
            {
                GateResolution x64Res = Patcher.ResolveGate(X64_242_REAL);
                AssertEqual("unpatched", x64Res.Status);
                AssertTrue(x64Res.Gate.Desc.Contains("wide stack offset"), "2.42.0 x64 gate");
                byte[] x64Patched = Patcher.ApplyGate(X64_242_REAL).Data;
                AssertEqual(X64_242_REAL.Length, x64Patched.Length);
                AssertEqual("patched", Patcher.ResolveGate(x64Patched).Status);

                byte[] badModRm = (byte[])X64_242_REAL.Clone();
                badModRm[8] = 0x81;
                AssertEqual("unknown", Patcher.ResolveGate(badModRm).Status);

                GateResolution armW4Res = Patcher.ResolveGate(ARM64_W4_242_REAL);
                AssertEqual("unpatched", armW4Res.Status);
                AssertEqual("hasValidAuth=true (arm64, w4)", armW4Res.Gate.Desc);
                byte[] armW4Patched = Patcher.ApplyGate(ARM64_W4_242_REAL).Data;
                AssertEqual(ARM64_W4_242_REAL.Length, armW4Patched.Length);
                AssertEqual("patched", Patcher.ResolveGate(armW4Patched).Status);
                AssertEqual("hasValidAuth=true (arm64, w4)", Patcher.ResolveGate(armW4Patched).Gate.Desc);
            });

            Test("Patcher: ineligible -> inexigible 双门联动补丁与完整恢复", delegate
            {
                byte[] clientChunk = Encoding.ASCII.GetBytes("\0ineligible\0foo_ineligible_bar\0");
                byte[] combined = Concat(PREFIX, X64_242_REAL, clientChunk, SUFFIX);

                GateResolution res = Patcher.ResolveGate(combined);
                AssertEqual("unpatched", res.Status);
                AssertEqual("unpatched", res.AuthStatus);
                AssertEqual("unpatched", res.ClientStatus);
                AssertEqual(2, res.ClientOldCount);
                AssertEqual(0, res.ClientNewCount);

                string root = TempDir("dual-");
                string target = Path.Combine(root, "language_server.exe");
                string data = Path.Combine(root, "userdata");
                try
                {
                    File.WriteAllBytes(target, combined);
                    var patcher = new Patcher(data);

                    PatchOperationResult first = patcher.Apply(target);
                    AssertEqual(false, first.Already);
                    AssertTrue(first.Detail.Contains("ineligible->inexigible"), "reports client gate count");
                    GateResolution after = Patcher.ResolveGateFile(target);
                    AssertEqual("patched", after.Status);
                    AssertEqual("patched", after.AuthStatus);
                    AssertEqual("patched", after.ClientStatus);
                    AssertEqual(0, after.ClientOldCount);
                    AssertEqual(2, after.ClientNewCount);
                    AssertEqual(combined.Length, File.ReadAllBytes(target).Length);

                    PatchOperationResult second = patcher.Apply(target);
                    AssertEqual(true, second.Already);

                    patcher.Restore(target);
                    AssertBytesEqual(combined, File.ReadAllBytes(target));
                    AssertEqual("unpatched", Patcher.GetStatus(target));
                }
                finally { CleanDir(root); }
            });

            Test("Patcher: 部分补丁状态 (仅第一道门) 可安全接管补全并还原，无备份时拒绝", delegate
            {
                byte[] clientChunk = Encoding.ASCII.GetBytes("\0ineligible\0ineligible\0");
                byte[] pristine = Concat(PREFIX, X64_242_REAL, clientChunk, SUFFIX);
                byte[] authOnly = Concat(PREFIX, FromHex("c64008019090" + "488b94248800000048895060"), clientChunk, SUFFIX);

                string root = TempDir("partial-");
                string target = Path.Combine(root, "language_server.exe");
                string data = Path.Combine(root, "userdata");
                try
                {
                    // Case 1: no backup at all -> refuses
                    File.WriteAllBytes(target, authOnly);
                    AssertEqual("partial", Patcher.GetStatus(target));
                    var patcher = new Patcher(data);
                    AssertThrows(() => patcher.Apply(target), "找不到可验证的原版备份");

                    // Case 2: legacy v2.1.0 session (backup = pristine, target = authOnly, patchedHash = authOnlyHash) -> upgrades & restores
                    File.WriteAllBytes(target, pristine);
                    string backupPath = Path.Combine(data, "patch-backups", "legacy-backup.bin");
                    Directory.CreateDirectory(Path.GetDirectoryName(backupPath));
                    File.WriteAllBytes(backupPath, pristine);
                    File.WriteAllBytes(target, authOnly);
                    patcher.SaveSession(new PatchSessionRecord
                    {
                        version = 1,
                        targetPath = Path.GetFullPath(target),
                        backupFile = backupPath,
                        originalHash = Patcher.Sha256(pristine),
                        patchedHash = Patcher.Sha256(authOnly),
                        phase = "patched"
                    });

                    PatchOperationResult upgraded = patcher.Apply(target);
                    AssertEqual(false, upgraded.Already);
                    AssertEqual("patched", Patcher.GetStatus(target));
                    AssertTrue(File.ReadAllBytes(target).Length == pristine.Length, "same length after upgrade");

                    patcher.Restore(target);
                    AssertBytesEqual(pristine, File.ReadAllBytes(target));

                    // Case 3: direct Restore from partial v2.1.0 state without Apply first
                    File.WriteAllBytes(target, authOnly);
                    patcher.SaveSession(new PatchSessionRecord
                    {
                        version = 1,
                        targetPath = Path.GetFullPath(target),
                        backupFile = backupPath,
                        originalHash = Patcher.Sha256(pristine),
                        patchedHash = Patcher.Sha256(authOnly),
                        phase = "patched"
                    });
                    patcher.Restore(target);
                    AssertBytesEqual(pristine, File.ReadAllBytes(target));
                }
                finally { CleanDir(root); }
            });

            Test("Patcher: 跨 256KB 分块边界的 ineligible 字面量也能全部替换并恢复", delegate
            {
                string root = TempDir("client-boundary-");
                string target = Path.Combine(root, "language_server.exe");
                string data = Path.Combine(root, "userdata");
                try
                {
                    byte[] needle = Encoding.ASCII.GetBytes("ineligible");
                    byte[] big = new byte[Patcher.StreamChunkSize * 2 + 200];
                    for (int i = 0; i < big.Length; i++) big[i] = 0x90;

                    Buffer.BlockCopy(X64_242_REAL, 0, big, Patcher.StreamChunkSize - 6, X64_242_REAL.Length);
                    // Put "ineligible" straddling the second 256KB boundary and near chunk edges
                    int b2 = Patcher.StreamChunkSize * 2;
                    Buffer.BlockCopy(needle, 0, big, b2 - 3, needle.Length);
                    Buffer.BlockCopy(needle, 0, big, b2 - 20, needle.Length);
                    Buffer.BlockCopy(needle, 0, big, big.Length - needle.Length, needle.Length);

                    File.WriteAllBytes(target, big);
                    GateResolution before = Patcher.ResolveGateFile(target);
                    AssertEqual("unpatched", before.Status);
                    AssertEqual(3, before.ClientOldCount);

                    var patcher = new Patcher(data);
                    patcher.Apply(target);
                    GateResolution after = Patcher.ResolveGateFile(target);
                    AssertEqual("patched", after.Status);
                    AssertEqual(0, after.ClientOldCount);
                    AssertEqual(3, after.ClientNewCount);

                    patcher.Restore(target);
                    AssertEqual("unpatched", Patcher.GetStatus(target));
                    AssertEqual(Patcher.Sha256(big), Patcher.FileHash(target));
                }
                finally { CleanDir(root); }
            });

            // --- LaunchArgs Tests ---
            Test("LaunchArgs: 手填参数按空白切分，保留引号内空格", delegate
            {
                AssertSeqEqual(new[] { "--remote-debugging-port=0" }, LaunchArgs.TokenizeArgs("--remote-debugging-port=0"));
                AssertSeqEqual(new[] { "--user-data-dir=C:\\My Dir", "--a" }, LaunchArgs.TokenizeArgs("--user-data-dir=\"C:\\My Dir\" --a"));
                AssertSeqEqual(new[] { "--title=x y", "--b", "--c" }, LaunchArgs.TokenizeArgs("--title='x y'\n--b\t--c"));
                AssertEqual(0, LaunchArgs.TokenizeArgs("   ").Count);
                AssertEqual(0, LaunchArgs.TokenizeArgs(null).Count);
            });

            Test("LaunchArgs: 代理保留项与误贴路径会被忽略", delegate
            {
                ParsedExtraArgs parsed = LaunchArgs.ParseExtraArgs("\"C:\\Apps\\Antigravity.exe\" --proxy-server=http://1.2.3.4:1 --remote-debugging-port=0 --Proxy-Bypass-List=x");
                AssertSeqEqual(new[] { "--remote-debugging-port=0" }, parsed.Args);
                AssertSeqEqual(new[] { "C:\\Apps\\Antigravity.exe", "--proxy-server", "--proxy-bypass-list" }, parsed.Dropped);
            });

            Test("LaunchArgs: 默认参数预览与最终参数合并", delegate
            {
                AssertSeqEqual(new[] { "--proxy-server=http://127.0.0.1:7897", LaunchArgs.BypassArgument }, LaunchArgs.DefaultArgsFor("http://127.0.0.1:7897"));
                AssertSeqEqual(new[] { "--proxy-server=socks5://127.0.0.1:1080", LaunchArgs.BypassArgument }, LaunchArgs.DefaultArgsFor("socks5://127.0.0.1:1080"));
                AssertSeqEqual(new[] { "--proxy-server=http://127.0.0.1:7897", LaunchArgs.BypassArgument }, LaunchArgs.DefaultArgsFor("7897"));
                AssertSeqEqual(new[] { "--proxy-server=自动探测后填入", LaunchArgs.BypassArgument }, LaunchArgs.DefaultArgsFor(""));
                AssertEqual("--proxy-server=代理地址格式不正确", LaunchArgs.DefaultArgsFor("not a url")[0]);

                var ep = new ProxyCheckResult { Kind = "mixed", Host = "127.0.0.1", Port = 7897, Scheme = "http" };
                BuiltLaunchArgs on = LaunchArgs.BuildLaunchArgs(true, ep, "--remote-debugging-port=0");
                AssertSeqEqual(new[] { "--proxy-server=http://127.0.0.1:7897", LaunchArgs.BypassArgument, "--remote-debugging-port=0" }, on.Args);

                BuiltLaunchArgs off = LaunchArgs.BuildLaunchArgs(false, null, "--remote-debugging-port=0");
                AssertSeqEqual(new[] { "--remote-debugging-port=0" }, off.Args);

                string formatted = LaunchArgs.FormatWindowsArguments(new[] { "--a", "--dir=C:\\My Dir\\" });
                AssertEqual("--a \"--dir=C:\\My Dir\\\\\"", formatted);
            });

            // --- Proxy Tests ---
            Test("Proxy: 解析简写、端口边界、环境变量与凭证脱敏", delegate
            {
                AssertTrue(ProxyManager.ParseProxyUrl("") == null, "empty");
                AssertTrue(ProxyManager.ParseProxyUrl("   ") == null, "spaces");
                AssertTrue(ProxyManager.ParseProxyUrl("http://127.0.0.1:0") == null, "port 0");
                AssertTrue(ProxyManager.ParseProxyUrl("http://127.0.0.1:99999") == null, "port 99999");

                ProxyEndpoint shortEp = ProxyManager.ParseProxyUrl("18080");
                AssertEqual("127.0.0.1", shortEp.Host);
                AssertEqual(18080, shortEp.Port);

                var mixed = new ProxyCheckResult { Kind = "mixed", Host = "127.0.0.1", Port = 18080 };
                var env = ProxyManager.BuildEnv(mixed);
                AssertEqual("http://127.0.0.1:18080", env["HTTP_PROXY"]);
                AssertEqual("http://127.0.0.1:18080", env["https_proxy"]);
                AssertEqual("socks5://127.0.0.1:18080", env["ALL_PROXY"]);
                AssertEqual("localhost,127.0.0.1,::1", env["NO_PROXY"]);
                AssertEqual("--proxy-server=http://127.0.0.1:18080", ProxyManager.ProxyArgument(mixed));

                var socks = new ProxyCheckResult { Kind = "socks5", Scheme = "socks5", Host = "127.0.0.1", Port = 1080, User = "secret", Pass = "password" };
                var sEnv = ProxyManager.BuildEnv(socks);
                AssertEqual("socks5://secret:password@127.0.0.1:1080", sEnv["HTTPS_PROXY"]);
                AssertEqual("socks5://127.0.0.1:1080", ProxyManager.Redact(socks));
                AssertTrue(!ProxyManager.Redact(socks).Contains("secret"), "no secret leak");
            });

            await TestAsync("Proxy: 候选排序去重与扫描优先级", async delegate
            {
                Func<List<ProxyEndpoint>> sysReader = () => new List<ProxyEndpoint>
                {
                    new ProxyEndpoint { Host = "127.0.0.1", Port = 18082, Scheme = "http", Origin = "系统代理" },
                    new ProxyEndpoint { Host = "127.0.0.1", Port = 18081, Scheme = "http", Origin = "系统代理" },
                    new ProxyEndpoint { Host = "127.0.0.1", Port = 18080, Scheme = "http", Origin = "系统代理" }
                };
                List<ProxyEndpoint> cands = ProxyManager.BuildCandidates("http://127.0.0.1:18080", sysReader);
                AssertEqual(18080, cands[0].Port);
                AssertEqual(18082, cands[1].Port);
                AssertEqual(1, cands.Count(e => e.Port == 18080));

                Func<ProxyEndpoint, Task<ProxyCheckResult>> mockClassify = ep =>
                {
                    ProxyCheckResult r = ProxyCheckResult.FromEndpoint(ep);
                    r.Kind = "http";
                    r.LoginOk = ep.Port == 18080 || ep.Port == 18081 || ep.Port == 18082;
                    r.ModelOk = ep.Port == 18081;
                    r.Rtt = 1;
                    return Task.FromResult(r);
                };

                ProxyScanResponse manual = await ProxyManager.ScanAsync("http://127.0.0.1:18080", sysReader, mockClassify);
                AssertEqual(18080, manual.Best.Port);
                AssertEqual("手动填写", manual.Best.Origin);

                ProxyScanResponse auto = await ProxyManager.ScanAsync("", sysReader, mockClassify);
                AssertEqual(18081, auto.Best.Port);
                AssertEqual("系统代理", auto.Best.Origin);
            });

            await TestAsync("Proxy: 真实本地 TCP 回环 mixed 代理握手与双目标检查", async delegate
            {
                var listener = new TcpListener(IPAddress.Loopback, 0);
                listener.Start();
                int port = ((IPEndPoint)listener.LocalEndpoint).Port;
                var cts = new CancellationTokenSource();

                Task serverLoop = Task.Run(async () =>
                {
                    while (!cts.IsCancellationRequested)
                    {
                        TcpClient client;
                        try { client = await listener.AcceptTcpClientAsync(); }
                        catch { break; }
                        Task ignored = Task.Run(async () =>
                        {
                            using (client)
                            {
                                try
                                {
                                    NetworkStream ns = client.GetStream();
                                    byte[] buf = new byte[512];
                                    int n = await ns.ReadAsync(buf, 0, buf.Length);
                                    if (n <= 0) return;
                                    if (buf[0] == 0x05)
                                    {
                                        await ns.WriteAsync(new byte[] { 0x05, 0x00 }, 0, 2);
                                        int n2 = await ns.ReadAsync(buf, 0, buf.Length);
                                        if (n2 > 0)
                                        {
                                            byte[] okResp = new byte[] { 0x05, 0x00, 0x00, 0x01, 0, 0, 0, 0, 0, 0 };
                                            await ns.WriteAsync(okResp, 0, okResp.Length);
                                        }
                                    }
                                    else
                                    {
                                        byte[] httpOk = Encoding.ASCII.GetBytes("HTTP/1.1 200 Connection Established\r\n\r\n");
                                        await ns.WriteAsync(httpOk, 0, httpOk.Length);
                                    }
                                }
                                catch { }
                            }
                        });
                    }
                });

                try
                {
                    ProxyProbeResponse res = await ProxyManager.ProbeAsync("http://127.0.0.1:" + port);
                    AssertEqual(true, res.Ok);
                    AssertEqual("mixed", res.Result.Kind);
                    AssertEqual(true, res.Result.LoginOk);
                    AssertEqual(true, res.Result.ModelOk);
                }
                finally
                {
                    cts.Cancel();
                    listener.Stop();
                    try { serverLoop.Wait(500); } catch { }
                }
            });

            // --- Session Mode & Lifecycle Tests ---
            await TestAsync("Session: 四种开关组合 + 附加参数 + 保留项过滤 + 自动恢复", async delegate
            {
                // Case 1: injectProxy=true, skipRegion=false
                await RunSessionCase(true, false, "http://127.0.0.1:17890", "--remote-debugging-port=0",
                    async (session, ls, launchedArgs, launchedEnv, logs) =>
                    {
                        SessionStartResult res = await session.StartAsync();
                        AssertEqual(true, res.Ok);
                        AssertEqual(true, res.InjectedProxy);
                        AssertEqual(false, res.Patched);
                        AssertEqual("unpatched", Patcher.GetStatus(ls));
                        AssertSeqEqual(new[] { "--proxy-server=http://127.0.0.1:17890", LaunchArgs.BypassArgument, "--remote-debugging-port=0" }, launchedArgs());
                        AssertTrue(launchedEnv() != null && launchedEnv()["HTTPS_PROXY"].Contains("127.0.0.1:17890"), "HTTPS_PROXY injected");
                        await session.FinishClientExitAsync();
                        AssertEqual("idle", session.Phase);
                    });

                // Case 2: injectProxy=false, skipRegion=true
                await RunSessionCase(false, true, "http://127.0.0.1:17890", "",
                    async (session, ls, launchedArgs, launchedEnv, logs) =>
                    {
                        SessionStartResult res = await session.StartAsync();
                        AssertEqual(true, res.Ok);
                        AssertEqual(false, res.InjectedProxy);
                        AssertEqual(true, res.Patched);
                        AssertEqual("patched", Patcher.GetStatus(ls));
                        AssertEqual(0, launchedArgs().Count);
                        AssertTrue(launchedEnv() == null, "no proxy env");
                        await session.FinishClientExitAsync();
                        AssertEqual("idle", session.Phase);
                        AssertEqual("unpatched", Patcher.GetStatus(ls));
                        AssertBytesEqual(MODE_LS_BYTES, File.ReadAllBytes(ls));
                    });

                // Case 3: both off + extra args with reserved --proxy-server
                await RunSessionCase(false, false, "http://127.0.0.1:17890", "--proxy-server=http://9.9.9.9:9 --remote-debugging-port=0",
                    async (session, ls, launchedArgs, launchedEnv, logs) =>
                    {
                        SessionStartResult res = await session.StartAsync();
                        AssertEqual(true, res.Ok);
                        AssertSeqEqual(new[] { "--remote-debugging-port=0" }, launchedArgs());
                        AssertEqual("unpatched", Patcher.GetStatus(ls));
                        AssertTrue(logs.Any(l => l.Level == "warning" && l.Message.Contains("--proxy-server")), "dropped flag logged");
                        await session.FinishClientExitAsync();
                        AssertEqual("idle", session.Phase);
                    });

                // Case 4: injectProxy=true but empty proxyUrl -> stops before patching
                await RunSessionCase(true, true, "", "",
                    async (session, ls, launchedArgs, launchedEnv, logs) =>
                    {
                        SessionStartResult res = await session.StartAsync();
                        AssertEqual(false, res.Ok);
                        AssertTrue(res.Error.Contains("关闭“注入代理”"), "mentions toggle");
                        AssertEqual("unpatched", Patcher.GetStatus(ls));
                        AssertEqual("error", session.Phase);
                    });
            });

            await TestAsync("Session: 启动失败时自动回滚已写入的补丁", async delegate
            {
                string root = TempDir("rollback-");
                string exe = Path.Combine(root, "Antigravity.exe");
                string ls = Path.Combine(root, "resources", "bin", "language_server.exe");
                string data = Path.Combine(root, "userdata");
                try
                {
                    Directory.CreateDirectory(Path.GetDirectoryName(ls));
                    File.WriteAllText(exe, "");
                    File.WriteAllBytes(ls, MODE_LS_BYTES);

                    var cfg = new AppConfig(data);
                    cfg.Update(c => { c.targetPath = exe; c.injectProxy = false; c.skipRegion = true; c.autoRestore = true; });
                    var patcher = new Patcher(data);
                    using (var session = new LauncherSession(cfg, patcher))
                    {
                        session.LaunchVerifyDelayMs = 10;
                        session.RunningForOverride = t => new List<RunningProcessInfo>();
                        session.ProcessLauncherOverride = (f, a, e, cwd) => { throw new InvalidOperationException("模拟启动异常"); };

                        SessionStartResult res = await session.StartAsync();
                        AssertEqual(false, res.Ok);
                        AssertEqual("unpatched", Patcher.GetStatus(ls));
                        AssertBytesEqual(MODE_LS_BYTES, File.ReadAllBytes(ls));
                    }
                }
                finally { CleanDir(root); }
            });
        }

        private static async Task RunSessionCase(
            bool injectProxy, bool skipRegion, string proxyUrl, string extraArgs,
            Func<LauncherSession, string, Func<List<string>>, Func<Dictionary<string, string>>, List<LogEntry>, Task> body)
        {
            string root = TempDir("sess-");
            string exe = Path.Combine(root, "Antigravity.exe");
            string ls = Path.Combine(root, "resources", "bin", "language_server.exe");
            string data = Path.Combine(root, "userdata");
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(ls));
                File.WriteAllText(exe, "");
                File.WriteAllBytes(ls, MODE_LS_BYTES);

                var cfg = new AppConfig(data);
                cfg.Update(c =>
                {
                    c.targetPath = exe;
                    c.proxyUrl = proxyUrl;
                    c.injectProxy = injectProxy;
                    c.skipRegion = skipRegion;
                    c.extraArgs = extraArgs;
                    c.autoRestore = true;
                });

                List<string> capturedArgs = null;
                Dictionary<string, string> capturedEnv = null;
                var logs = new List<LogEntry>();

                var patcher = new Patcher(data);
                using (var session = new LauncherSession(cfg, patcher))
                {
                    session.LaunchVerifyDelayMs = 10;
                    session.LogEmitted += entry => logs.Add(entry);
                    session.RunningForOverride = t => new List<RunningProcessInfo>();
                    session.ProxyProbeOverride = url => Task.FromResult(new ProxyProbeResponse
                    {
                        Ok = true,
                        Result = new ProxyCheckResult { Kind = "mixed", Host = "127.0.0.1", Port = 17890, Scheme = "http", LoginOk = true, ModelOk = true, Rtt = 1 }
                    });
                    session.ProcessLauncherOverride = (f, a, e, cwd) =>
                    {
                        capturedArgs = new List<string>(a);
                        capturedEnv = e;
                        return new LaunchedProcessHandle { Pid = 4242, HasExitedFunc = () => false };
                    };

                    await body(session, ls, () => capturedArgs, () => capturedEnv, logs);
                }
            }
            finally { CleanDir(root); }
        }

        // --- Tiny Test Harness ---
        private static void Test(string name, Action body)
        {
            try
            {
                body();
                _passed++;
                Console.WriteLine("[PASS] " + name);
            }
            catch (Exception ex)
            {
                _failed++;
                Console.WriteLine("[FAIL] " + name + " => " + ex.Message);
            }
        }

        private static async Task TestAsync(string name, Func<Task> body)
        {
            try
            {
                await body();
                _passed++;
                Console.WriteLine("[PASS] " + name);
            }
            catch (Exception ex)
            {
                _failed++;
                Console.WriteLine("[FAIL] " + name + " => " + ex.Message);
            }
        }

        private static void AssertTrue(bool cond, string msg)
        {
            if (!cond) throw new Exception("AssertTrue failed: " + msg);
        }

        private static void AssertEqual<T>(T expected, T actual)
        {
            if (!EqualityComparer<T>.Default.Equals(expected, actual))
            {
                throw new Exception(string.Format("Expected <{0}>, got <{1}>", expected, actual));
            }
        }

        private static void AssertSeqEqual(IEnumerable<string> expected, IEnumerable<string> actual)
        {
            List<string> e = expected.ToList();
            List<string> a = actual.ToList();
            if (e.Count != a.Count || !e.SequenceEqual(a))
            {
                throw new Exception(string.Format("Sequence mismatch. Expected [{0}], got [{1}]", string.Join(", ", e), string.Join(", ", a)));
            }
        }

        private static void AssertBytesEqual(byte[] expected, byte[] actual)
        {
            if (expected.Length != actual.Length)
            {
                throw new Exception(string.Format("Byte length mismatch: expected {0}, got {1}", expected.Length, actual.Length));
            }
            for (int i = 0; i < expected.Length; i++)
            {
                if (expected[i] != actual[i])
                {
                    throw new Exception(string.Format("Byte mismatch at {0}: expected {1:X2}, got {2:X2}", i, expected[i], actual[i]));
                }
            }
        }

        private static void AssertThrows(Action action, string messageSubstring)
        {
            try
            {
                action();
            }
            catch (Exception ex)
            {
                if (!string.IsNullOrEmpty(messageSubstring) && !ex.Message.Contains(messageSubstring))
                {
                    throw new Exception(string.Format("Expected exception containing '{0}', got '{1}'", messageSubstring, ex.Message));
                }
                return;
            }
            throw new Exception("Expected exception was not thrown");
        }

        private static byte[] Concat(params byte[][] parts)
        {
            int len = parts.Sum(p => p.Length);
            var res = new byte[len];
            int pos = 0;
            for (int i = 0; i < parts.Length; i++)
            {
                Buffer.BlockCopy(parts[i], 0, res, pos, parts[i].Length);
                pos += parts[i].Length;
            }
            return res;
        }

        private static byte[] Slice(byte[] src, int start, int len)
        {
            var res = new byte[len];
            Buffer.BlockCopy(src, start, res, 0, len);
            return res;
        }

        private static byte[] FromHex(string hex)
        {
            var res = new byte[hex.Length / 2];
            for (int i = 0; i < res.Length; i++)
            {
                res[i] = Convert.ToByte(hex.Substring(i * 2, 2), 16);
            }
            return res;
        }

        private static string ToHex(byte[] data)
        {
            var sb = new StringBuilder(data.Length * 2);
            for (int i = 0; i < data.Length; i++) sb.Append(data[i].ToString("x2"));
            return sb.ToString();
        }

        private static string TempDir(string prefix)
        {
            string p = Path.Combine(Path.GetTempPath(), "startpad-lite-test-" + prefix + Guid.NewGuid().ToString("N").Substring(0, 8));
            Directory.CreateDirectory(p);
            return p;
        }

        private static void CleanDir(string path)
        {
            try { if (Directory.Exists(path)) Directory.Delete(path, true); } catch { }
        }
    }
}
