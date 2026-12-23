using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.IO;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;

namespace AntigravityStartpad.Core
{
    public sealed class PatchGate
    {
        public string Desc { get; private set; }
        public byte[] Fix { get; private set; }
        private readonly Func<byte[], int, int, int> _matchOriginal;
        private readonly Func<byte[], int, int, int> _matchPatched;

        public PatchGate(string desc, byte[] fix, Func<byte[], int, int, int> matchOriginal, Func<byte[], int, int, int> matchPatched)
        {
            Desc = desc;
            Fix = fix;
            _matchOriginal = matchOriginal;
            _matchPatched = matchPatched;
        }

        public int MatchOriginalAt(byte[] data, int index, int length)
        {
            return _matchOriginal(data, index, length);
        }

        public int MatchPatchedAt(byte[] data, int index, int length)
        {
            return _matchPatched(data, index, length);
        }
    }

    public sealed class GateResolution
    {
        public string Status { get; set; }
        public string AuthStatus { get; set; }
        public string ClientStatus { get; set; }
        public long Offset { get; set; }
        public PatchGate Gate { get; set; }
        public int ClientOldCount { get; set; }
        public int ClientNewCount { get; set; }
        public byte[] Data { get; set; }
    }

    public sealed class PatchSessionRecord
    {
        public int version { get; set; }
        public string targetPath { get; set; }
        public string backupFile { get; set; }
        public string originalHash { get; set; }
        public string patchedHash { get; set; }
        public string phase { get; set; }
        public string updatedAt { get; set; }
    }

    public sealed class PatchInspection
    {
        public string Status { get; set; }
        public bool Restorable { get; set; }
        public string Phase { get; set; }
        public string BackupFile { get; set; }
        public bool LegacyBackup { get; set; }
    }

    public sealed class PatchOperationResult
    {
        public bool Ok { get; set; }
        public bool Already { get; set; }
        public string Detail { get; set; }
        public PatchInspection Inspection { get; set; }
    }

    public sealed class Patcher
    {
        public const int StreamChunkSize = 256 * 1024;
        private const int MaxSignatureLength = 20;
        private const int ClientGateLen = 10;

        // 2.35.1+ client-side gate: language_server checks protobuf field "ineligible".
        // Equal-length rename to "inexigible" keeps PE offsets and size unchanged.
        private static readonly byte[] ClientGateOld = new byte[] { 0x69, 0x6E, 0x65, 0x6C, 0x69, 0x67, 0x69, 0x62, 0x6C, 0x65 };
        private static readonly byte[] ClientGateNew = new byte[] { 0x69, 0x6E, 0x65, 0x78, 0x69, 0x67, 0x69, 0x62, 0x6C, 0x65 };

        public static readonly PatchGate[] Gates = new PatchGate[]
        {
            new PatchGate(
                "hasValidAuth=true (x64)",
                new byte[] { 0xC6, 0x40, 0x08, 0x01, 0x90, 0x90 },
                MatchX64Original,
                MatchX64Patched),
            new PatchGate(
                "hasValidAuth=true (x64, wide stack offset)",
                new byte[] { 0xC6, 0x40, 0x08, 0x01, 0x90, 0x90 },
                MatchX64WideOriginal,
                MatchX64WidePatched),
            new PatchGate(
                "hasValidAuth=true (arm64)",
                new byte[] { 0x23, 0x00, 0x80, 0x52, 0x03, 0x20, 0x00, 0x39 },
                MatchArm64Original,
                MatchArm64Patched),
            new PatchGate(
                "hasValidAuth=true (arm64, w4)",
                new byte[] { 0x24, 0x00, 0x80, 0x52, 0x64, 0x20, 0x00, 0x39 },
                MatchArm64W4Original,
                MatchArm64W4Patched)
        };

        public string BackupDirectory { get; private set; }
        public string SessionFile { get; private set; }

        public Patcher(string userDataDir)
        {
            BackupDirectory = Path.Combine(userDataDir, "patch-backups");
            SessionFile = Path.Combine(BackupDirectory, "session.json");
            Directory.CreateDirectory(BackupDirectory);
        }

        private static int MatchX64Original(byte[] d, int i, int len)
        {
            if (i + 15 > len) return 0;
            if (d[i] == 0x80 && d[i + 1] == 0x78 && d[i + 2] == 0x08 && d[i + 3] == 0x00 && d[i + 4] == 0x74 &&
                d[i + 6] == 0x48 && d[i + 7] == 0x8B && d[i + 9] == 0x24 &&
                d[i + 11] == 0x48 && d[i + 12] == 0x89 && d[i + 14] == 0x60)
            {
                return 15;
            }
            return 0;
        }

        private static int MatchX64Patched(byte[] d, int i, int len)
        {
            if (i + 15 > len) return 0;
            if (d[i] == 0xC6 && d[i + 1] == 0x40 && d[i + 2] == 0x08 && d[i + 3] == 0x01 && d[i + 4] == 0x90 && d[i + 5] == 0x90 &&
                d[i + 6] == 0x48 && d[i + 7] == 0x8B && d[i + 9] == 0x24 &&
                d[i + 11] == 0x48 && d[i + 12] == 0x89 && d[i + 14] == 0x60)
            {
                return 15;
            }
            return 0;
        }

        private static int MatchX64WideOriginal(byte[] d, int i, int len)
        {
            if (i + 18 > len) return 0;
            if (d[i] == 0x80 && d[i + 1] == 0x78 && d[i + 2] == 0x08 && d[i + 3] == 0x00 && d[i + 4] == 0x74 &&
                d[i + 6] == 0x48 && d[i + 7] == 0x8B && (d[i + 8] & 0xC7) == 0x84 && d[i + 9] == 0x24 &&
                d[i + 14] == 0x48 && d[i + 15] == 0x89 && d[i + 17] == 0x60)
            {
                return 18;
            }
            return 0;
        }

        private static int MatchX64WidePatched(byte[] d, int i, int len)
        {
            if (i + 18 > len) return 0;
            if (d[i] == 0xC6 && d[i + 1] == 0x40 && d[i + 2] == 0x08 && d[i + 3] == 0x01 && d[i + 4] == 0x90 && d[i + 5] == 0x90 &&
                d[i + 6] == 0x48 && d[i + 7] == 0x8B && (d[i + 8] & 0xC7) == 0x84 && d[i + 9] == 0x24 &&
                d[i + 14] == 0x48 && d[i + 15] == 0x89 && d[i + 17] == 0x60)
            {
                return 18;
            }
            return 0;
        }

        private static int MatchArm64TokenSetup(byte[] d, int offset, int len)
        {
            if (offset + 12 <= len &&
                d[offset + 8] == 0x03 && d[offset + 9] == 0x10 && d[offset + 10] == 0x06 && d[offset + 11] == 0xA9)
            {
                return 12;
            }
            if (offset + 8 <= len &&
                d[offset + 4] == 0x03 && d[offset + 5] == 0x10 && d[offset + 6] == 0x06 && d[offset + 7] == 0xA9)
            {
                return 8;
            }
            return 0;
        }

        private static int MatchArm64TokenCopyW4(byte[] d, int offset, int len)
        {
            if (offset + 12 <= len &&
                d[offset + 8] == 0x64 && d[offset + 9] == 0x14 && d[offset + 10] == 0x06 && d[offset + 11] == 0xA9)
            {
                return 12;
            }
            if (offset + 8 <= len &&
                d[offset + 4] == 0x64 && d[offset + 5] == 0x14 && d[offset + 6] == 0x06 && d[offset + 7] == 0xA9)
            {
                return 8;
            }
            return 0;
        }

        private static int MatchArm64Original(byte[] d, int i, int len)
        {
            if (i + 16 > len) return 0;
            if (d[i] == 0x03 && d[i + 1] == 0x20 && d[i + 2] == 0x40 && d[i + 3] == 0x39 &&
                (d[i + 4] & 0x1F) == 0x03 && d[i + 7] == 0x36)
            {
                int tail = MatchArm64TokenSetup(d, i + 8, len);
                if (tail > 0) return 8 + tail;
            }
            return 0;
        }

        private static int MatchArm64Patched(byte[] d, int i, int len)
        {
            if (i + 16 > len) return 0;
            if (d[i] == 0x23 && d[i + 1] == 0x00 && d[i + 2] == 0x80 && d[i + 3] == 0x52 &&
                d[i + 4] == 0x03 && d[i + 5] == 0x20 && d[i + 6] == 0x00 && d[i + 7] == 0x39)
            {
                int tail = MatchArm64TokenSetup(d, i + 8, len);
                if (tail > 0) return 8 + tail;
            }
            return 0;
        }

        private static int MatchArm64W4Original(byte[] d, int i, int len)
        {
            if (i + 16 > len) return 0;
            if (d[i] == 0x64 && d[i + 1] == 0x20 && d[i + 2] == 0x40 && d[i + 3] == 0x39 &&
                (d[i + 4] & 0x1F) == 0x04 && d[i + 7] == 0x36)
            {
                int tail = MatchArm64TokenCopyW4(d, i + 8, len);
                if (tail > 0) return 8 + tail;
            }
            return 0;
        }

        private static int MatchArm64W4Patched(byte[] d, int i, int len)
        {
            if (i + 16 > len) return 0;
            if (d[i] == 0x24 && d[i + 1] == 0x00 && d[i + 2] == 0x80 && d[i + 3] == 0x52 &&
                d[i + 4] == 0x64 && d[i + 5] == 0x20 && d[i + 6] == 0x00 && d[i + 7] == 0x39)
            {
                int tail = MatchArm64TokenCopyW4(d, i + 8, len);
                if (tail > 0) return 8 + tail;
            }
            return 0;
        }

        private static bool MatchClientGateAt(byte[] d, int i, int len, out bool isOld)
        {
            isOld = false;
            if (i + ClientGateLen > len || d[i] != 0x69 || d[i + 1] != 0x6E || d[i + 2] != 0x65)
            {
                return false;
            }
            byte b3 = d[i + 3];
            if (b3 != 0x6C && b3 != 0x78)
            {
                return false;
            }
            if (d[i + 4] == 0x69 && d[i + 5] == 0x67 && d[i + 6] == 0x69 &&
                d[i + 7] == 0x62 && d[i + 8] == 0x6C && d[i + 9] == 0x65)
            {
                isOld = (b3 == 0x6C);
                return true;
            }
            return false;
        }

        // Single-pass streaming scanner: scans 200+ MB binaries in 256 KB chunks with zero LOH allocations.
        public static GateResolution ResolveGate(Stream stream)
        {
            int gateCount = Gates.Length;
            long[] firstPatched = new long[gateCount];
            long[] firstOriginal = new long[gateCount];
            int[] originalCount = new int[gateCount];
            long[] nextPatchedPos = new long[gateCount];
            long[] nextOriginalPos = new long[gateCount];

            int clientOldCount = 0;
            int clientNewCount = 0;
            long nextClientPos = 0;

            for (int g = 0; g < gateCount; g++)
            {
                firstPatched[g] = -1;
                firstOriginal[g] = -1;
            }

            byte[] buf = new byte[StreamChunkSize + MaxSignatureLength];
            int carry = 0;
            long baseOffset = 0;

            while (true)
            {
                int totalValid = carry;
                bool isEof = false;
                while (totalValid < buf.Length)
                {
                    int read = stream.Read(buf, totalValid, buf.Length - totalValid);
                    if (read <= 0)
                    {
                        isEof = true;
                        break;
                    }
                    totalValid += read;
                }

                if (totalValid == 0)
                {
                    break;
                }

                int scanLimit = isEof ? totalValid : Math.Max(0, totalValid - MaxSignatureLength);

                for (int g = 0; g < gateCount; g++)
                {
                    PatchGate gate = Gates[g];

                    if (firstPatched[g] < 0)
                    {
                        int i = (int)Math.Max(0L, nextPatchedPos[g] - baseOffset);
                        while (i < scanLimit)
                        {
                            int mlen = gate.MatchPatchedAt(buf, i, totalValid);
                            if (mlen > 0)
                            {
                                firstPatched[g] = baseOffset + i;
                                nextPatchedPos[g] = baseOffset + i + mlen;
                                break;
                            }
                            i++;
                        }
                    }

                    if (originalCount[g] < 2)
                    {
                        int i = (int)Math.Max(0L, nextOriginalPos[g] - baseOffset);
                        while (i < scanLimit)
                        {
                            int mlen = gate.MatchOriginalAt(buf, i, totalValid);
                            if (mlen > 0)
                            {
                                if (firstOriginal[g] < 0) firstOriginal[g] = baseOffset + i;
                                originalCount[g]++;
                                nextOriginalPos[g] = baseOffset + i + mlen;
                                if (originalCount[g] >= 2) break;
                                i += mlen;
                            }
                            else
                            {
                                i++;
                            }
                        }
                    }
                }

                int ci = (int)Math.Max(0L, nextClientPos - baseOffset);
                while (ci < scanLimit)
                {
                    bool isOld;
                    if (MatchClientGateAt(buf, ci, totalValid, out isOld))
                    {
                        if (isOld) clientOldCount++;
                        else clientNewCount++;
                        nextClientPos = baseOffset + ci + ClientGateLen;
                        ci += ClientGateLen;
                    }
                    else
                    {
                        ci++;
                    }
                }

                if (isEof)
                {
                    break;
                }

                int nextCarry = totalValid - scanLimit;
                if (nextCarry > 0)
                {
                    Buffer.BlockCopy(buf, scanLimit, buf, 0, nextCarry);
                }
                baseOffset += scanLimit;
                carry = nextCarry;
            }

            string authStatus = "unknown";
            long authOffset = -1;
            PatchGate authGate = null;

            for (int g = 0; g < gateCount; g++)
            {
                if (firstPatched[g] >= 0)
                {
                    authStatus = "patched";
                    authOffset = firstPatched[g];
                    authGate = Gates[g];
                    break;
                }
                if (originalCount[g] > 1)
                {
                    throw new InvalidOperationException("补丁特征不是唯一的，为避免改错文件已停止");
                }
                if (originalCount[g] == 1)
                {
                    authStatus = "unpatched";
                    authOffset = firstOriginal[g];
                    authGate = Gates[g];
                    break;
                }
            }

            string clientStatus;
            if (clientOldCount == 0 && clientNewCount == 0)
            {
                clientStatus = "not_applicable";
            }
            else if (clientOldCount == 0)
            {
                clientStatus = "patched";
            }
            else if (clientNewCount == 0)
            {
                clientStatus = "unpatched";
            }
            else
            {
                clientStatus = "partial";
            }

            string overallStatus;
            if (authStatus == "unknown")
            {
                overallStatus = "unknown";
            }
            else if (authStatus == "patched" && (clientStatus == "patched" || clientStatus == "not_applicable"))
            {
                overallStatus = "patched";
            }
            else if (authStatus == "unpatched" && (clientStatus == "unpatched" || clientStatus == "not_applicable"))
            {
                overallStatus = "unpatched";
            }
            else
            {
                overallStatus = "partial";
            }

            return new GateResolution
            {
                Status = overallStatus,
                AuthStatus = authStatus,
                ClientStatus = clientStatus,
                Offset = authOffset,
                Gate = authGate,
                ClientOldCount = clientOldCount,
                ClientNewCount = clientNewCount
            };
        }

        public static GateResolution ResolveGate(byte[] data)
        {
            using (var ms = new MemoryStream(data, false))
            {
                return ResolveGate(ms);
            }
        }

        public static GateResolution ResolveGateFile(string filePath)
        {
            using (var fs = new FileStream(filePath, FileMode.Open, FileAccess.Read, FileShare.Read, 65536, FileOptions.SequentialScan))
            {
                return ResolveGate(fs);
            }
        }

        public static GateResolution ApplyGate(byte[] data)
        {
            GateResolution resolved = ResolveGate(data);
            if (resolved.Status == "patched")
            {
                var copy = new byte[data.Length];
                Buffer.BlockCopy(data, 0, copy, 0, data.Length);
                resolved.Data = copy;
                return resolved;
            }
            if (resolved.Status == "unknown")
            {
                throw new InvalidOperationException("没有匹配到受支持的补丁特征；可能是客户端版本已变化，未修改文件");
            }

            var output = new byte[data.Length];
            Buffer.BlockCopy(data, 0, output, 0, data.Length);
            if (resolved.AuthStatus == "unpatched")
            {
                if (resolved.Offset < 0 || resolved.Offset + resolved.Gate.Fix.Length > output.Length)
                {
                    throw new InvalidOperationException("补丁写入位置越界，已停止");
                }
                Buffer.BlockCopy(resolved.Gate.Fix, 0, output, (int)resolved.Offset, resolved.Gate.Fix.Length);
            }

            if (resolved.ClientOldCount > 0)
            {
                int i = 0;
                while (i <= output.Length - ClientGateLen)
                {
                    bool isOld;
                    if (MatchClientGateAt(output, i, output.Length, out isOld))
                    {
                        if (isOld)
                        {
                            output[i + 3] = 0x78;
                        }
                        i += ClientGateLen;
                    }
                    else
                    {
                        i++;
                    }
                }
            }

            resolved.Data = output;
            return resolved;
        }

        public static string GetStatus(string filePath)
        {
            try
            {
                return ResolveGateFile(filePath).Status;
            }
            catch
            {
                return "unknown";
            }
        }

        public static string Sha256(byte[] data)
        {
            using (SHA256 sha = SHA256.Create())
            {
                return BytesToHex(sha.ComputeHash(data));
            }
        }

        public static string FileHash(string filePath)
        {
            using (SHA256 sha = SHA256.Create())
            using (var fs = new FileStream(filePath, FileMode.Open, FileAccess.Read, FileShare.Read, 65536, FileOptions.SequentialScan))
            {
                return BytesToHex(sha.ComputeHash(fs));
            }
        }

        // Streams sourceFile through both patch gates in 256 KB chunks, computing SHA-256 and optionally writing to dst.
        private static string TransformAndHashStream(string sourceFile, Stream optionalDst, GateResolution unpatchedAuth, bool applyAuth, bool applyClientGate)
        {
            using (SHA256 sha = SHA256.Create())
            using (var src = new FileStream(sourceFile, FileMode.Open, FileAccess.Read, FileShare.Read, 65536, FileOptions.SequentialScan))
            {
                if (applyAuth)
                {
                    if (unpatchedAuth == null || unpatchedAuth.Gate == null ||
                        unpatchedAuth.Offset < 0 || unpatchedAuth.Offset + unpatchedAuth.Gate.Fix.Length > src.Length)
                    {
                        throw new InvalidOperationException("补丁写入位置越界，已停止");
                    }
                }

                byte[] buf = new byte[StreamChunkSize + ClientGateLen];
                int carry = 0;
                long filePos = 0;
                long nextClientPos = 0;

                while (true)
                {
                    int totalValid = carry;
                    bool isEof = false;
                    while (totalValid < buf.Length)
                    {
                        int read = src.Read(buf, totalValid, buf.Length - totalValid);
                        if (read <= 0)
                        {
                            isEof = true;
                            break;
                        }
                        totalValid += read;
                    }

                    if (totalValid == 0)
                    {
                        break;
                    }

                    int processLimit = isEof ? totalValid : Math.Max(0, totalValid - ClientGateLen);

                    if (applyClientGate && processLimit > 0)
                    {
                        int ci = (int)Math.Max(0L, nextClientPos - filePos);
                        while (ci < processLimit)
                        {
                            bool isOld;
                            if (MatchClientGateAt(buf, ci, totalValid, out isOld))
                            {
                                if (isOld)
                                {
                                    buf[ci + 3] = 0x78;
                                }
                                nextClientPos = filePos + ci + ClientGateLen;
                                ci += ClientGateLen;
                            }
                            else
                            {
                                ci++;
                            }
                        }
                    }

                    if (applyAuth && processLimit > 0)
                    {
                        ApplyPatchSlice(buf, processLimit, filePos, unpatchedAuth.Offset, unpatchedAuth.Gate.Fix);
                    }

                    if (processLimit > 0)
                    {
                        if (optionalDst != null)
                        {
                            optionalDst.Write(buf, 0, processLimit);
                        }
                        sha.TransformBlock(buf, 0, processLimit, null, 0);
                    }

                    if (isEof)
                    {
                        break;
                    }

                    int nextCarry = totalValid - processLimit;
                    if (nextCarry > 0)
                    {
                        Buffer.BlockCopy(buf, processLimit, buf, 0, nextCarry);
                    }
                    filePos += processLimit;
                    carry = nextCarry;
                }

                sha.TransformFinalBlock(new byte[0], 0, 0);
                return BytesToHex(sha.Hash);
            }
        }

        private static string ComputeExpectedHash(string backupFile, GateResolution unpatchedAuth, bool applyAuth, bool applyClientGate)
        {
            return TransformAndHashStream(backupFile, null, unpatchedAuth, applyAuth, applyClientGate);
        }

        private static void ApplyPatchSlice(byte[] buf, int count, long chunkStart, long patchOffset, byte[] fix)
        {
            long chunkEnd = chunkStart + count;
            long patchEnd = patchOffset + fix.Length;
            long overlapStart = Math.Max(chunkStart, patchOffset);
            long overlapEnd = Math.Min(chunkEnd, patchEnd);
            if (overlapStart < overlapEnd)
            {
                int dstIndex = (int)(overlapStart - chunkStart);
                int srcIndex = (int)(overlapStart - patchOffset);
                int len = (int)(overlapEnd - overlapStart);
                Buffer.BlockCopy(fix, srcIndex, buf, dstIndex, len);
            }
        }

        private static string BytesToHex(byte[] hash)
        {
            var sb = new StringBuilder(hash.Length * 2);
            for (int i = 0; i < hash.Length; i++)
            {
                sb.Append(hash[i].ToString("x2"));
            }
            return sb.ToString();
        }

        public static bool SamePath(string a, string b)
        {
            if (string.IsNullOrWhiteSpace(a) || string.IsNullOrWhiteSpace(b))
            {
                return false;
            }
            return string.Equals(Path.GetFullPath(a), Path.GetFullPath(b), StringComparison.OrdinalIgnoreCase);
        }

        private static string CreateTempPath(string targetFilePath)
        {
            string dir = Path.GetDirectoryName(Path.GetFullPath(targetFilePath));
            if (!string.IsNullOrEmpty(dir))
            {
                Directory.CreateDirectory(dir);
            }

            byte[] rnd = new byte[5];
            using (var rng = RandomNumberGenerator.Create())
            {
                rng.GetBytes(rnd);
            }
            return Path.Combine(
                dir,
                string.Format(".{0}.{1}.{2}.tmp", Path.GetFileName(targetFilePath), System.Diagnostics.Process.GetCurrentProcess().Id, BytesToHex(rnd)));
        }

        public static void AtomicWrite(string filePath, byte[] data)
        {
            string tempPath = CreateTempPath(filePath);
            try
            {
                using (var fs = new FileStream(tempPath, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                {
                    fs.Write(data, 0, data.Length);
                    fs.Flush(true);
                }
                ReplaceAtomically(tempPath, filePath);
            }
            finally
            {
                CleanupTemp(tempPath);
            }
        }

        private static void AtomicCopyFile(string sourceFile, string destFile)
        {
            string tempPath = CreateTempPath(destFile);
            try
            {
                using (var src = new FileStream(sourceFile, FileMode.Open, FileAccess.Read, FileShare.Read, 65536, FileOptions.SequentialScan))
                using (var dst = new FileStream(tempPath, FileMode.CreateNew, FileAccess.Write, FileShare.None, 65536))
                {
                    byte[] buf = new byte[StreamChunkSize];
                    int read;
                    while ((read = src.Read(buf, 0, buf.Length)) > 0)
                    {
                        dst.Write(buf, 0, read);
                    }
                    dst.Flush(true);
                }
                ReplaceAtomically(tempPath, destFile);
            }
            finally
            {
                CleanupTemp(tempPath);
            }
        }

        // Streams sourceFile into destFile atomically while applying the active patch gates, returning the new SHA-256.
        private static string AtomicPatchFile(string sourceFile, string destFile, GateResolution unpatchedAuth)
        {
            string tempPath = CreateTempPath(destFile);
            try
            {
                string writtenHash;
                using (var dst = new FileStream(tempPath, FileMode.CreateNew, FileAccess.Write, FileShare.None, 65536))
                {
                    writtenHash = TransformAndHashStream(sourceFile, dst, unpatchedAuth, true, true);
                    dst.Flush(true);
                }
                ReplaceAtomically(tempPath, destFile);
                return writtenHash;
            }
            finally
            {
                CleanupTemp(tempPath);
            }
        }

        private static void ReplaceAtomically(string tempPath, string destPath)
        {
            if (!NativeMethods.MoveFileExW(tempPath, destPath, NativeMethods.MOVEFILE_REPLACE_EXISTING | NativeMethods.MOVEFILE_WRITE_THROUGH))
            {
                int err = Marshal.GetLastWin32Error();
                throw new IOException("原子替换文件失败：" + new Win32Exception(err).Message, new Win32Exception(err));
            }
        }

        private static void CleanupTemp(string tempPath)
        {
            if (File.Exists(tempPath))
            {
                try { File.Delete(tempPath); } catch { }
            }
        }

        public PatchSessionRecord ReadSession()
        {
            try
            {
                if (!File.Exists(SessionFile))
                {
                    return null;
                }
                string text = File.ReadAllText(SessionFile, Encoding.UTF8);
                var raw = JsonHelper.DeserializeObject(text);
                if (raw == null) return null;

                object verObj;
                if (!raw.TryGetValue("version", out verObj) || Convert.ToInt32(verObj) != 1)
                {
                    return null;
                }

                return new PatchSessionRecord
                {
                    version = 1,
                    targetPath = GetDictString(raw, "targetPath"),
                    backupFile = GetDictString(raw, "backupFile"),
                    originalHash = GetDictString(raw, "originalHash"),
                    patchedHash = GetDictString(raw, "patchedHash"),
                    phase = GetDictString(raw, "phase"),
                    updatedAt = GetDictString(raw, "updatedAt")
                };
            }
            catch
            {
                return null;
            }
        }

        public void SaveSession(PatchSessionRecord session)
        {
            Directory.CreateDirectory(BackupDirectory);
            session.updatedAt = DateTime.UtcNow.ToString("yyyy-MM-ddTHH:mm:ss.fffZ");
            string json = JsonHelper.SerializePretty(session);
            AtomicWrite(SessionFile, new UTF8Encoding(false).GetBytes(json));
        }

        public void ClearSession()
        {
            try
            {
                if (File.Exists(SessionFile))
                {
                    File.Delete(SessionFile);
                }
            }
            catch
            {
                // Already absent.
            }
        }

        public PatchSessionRecord ValidSessionFor(string targetPath)
        {
            PatchSessionRecord session = ReadSession();
            if (session == null || !SamePath(session.targetPath, targetPath))
            {
                return null;
            }
            if (string.IsNullOrWhiteSpace(session.backupFile) || !File.Exists(session.backupFile))
            {
                return null;
            }
            return session;
        }

        public PatchInspection Inspect(string targetPath)
        {
            string status = (!string.IsNullOrWhiteSpace(targetPath) && File.Exists(targetPath))
                ? GetStatus(targetPath)
                : "missing";
            PatchSessionRecord session = ValidSessionFor(targetPath);
            return new PatchInspection
            {
                Status = status,
                Restorable = session != null,
                Phase = session != null ? session.phase : null,
                BackupFile = session != null ? session.backupFile : null,
                LegacyBackup = !string.IsNullOrWhiteSpace(targetPath) && File.Exists(targetPath + ".agybak")
            };
        }

        private BackupInfo MakeBackupFromFile(string targetPath, string sourceOriginalFile, string knownHash)
        {
            string originalHash = knownHash ?? FileHash(sourceOriginalFile);
            string key = Sha256(Encoding.UTF8.GetBytes(Path.GetFullPath(targetPath).ToLowerInvariant())).Substring(0, 16);
            string backupFile = Path.Combine(BackupDirectory, string.Format("{0}-{1}.bin", key, originalHash.Substring(0, 16)));
            if (!File.Exists(backupFile) || !string.Equals(FileHash(backupFile), originalHash, StringComparison.OrdinalIgnoreCase))
            {
                AtomicCopyFile(sourceOriginalFile, backupFile);
            }
            if (!string.Equals(FileHash(backupFile), originalHash, StringComparison.OrdinalIgnoreCase))
            {
                throw new InvalidOperationException("原版备份校验失败，已停止");
            }
            return new BackupInfo { BackupFile = backupFile, OriginalHash = originalHash };
        }

        private static bool MatchesBackupPatch(string backupFile, GateResolution backupGate, string currentHash, bool allowPartial, out string matchedExpectedHash)
        {
            matchedExpectedHash = ComputeExpectedHash(backupFile, backupGate, true, true);
            if (string.Equals(currentHash, matchedExpectedHash, StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
            if (allowPartial && backupGate.ClientOldCount > 0)
            {
                string authOnlyHash = ComputeExpectedHash(backupFile, backupGate, true, false);
                if (string.Equals(currentHash, authOnlyHash, StringComparison.OrdinalIgnoreCase))
                {
                    matchedExpectedHash = authOnlyHash;
                    return true;
                }
                string clientOnlyHash = ComputeExpectedHash(backupFile, backupGate, false, true);
                if (string.Equals(currentHash, clientOnlyHash, StringComparison.OrdinalIgnoreCase))
                {
                    matchedExpectedHash = clientOnlyHash;
                    return true;
                }
            }
            return false;
        }

        private BackupInfo AdoptExistingBackup(string targetPath, string currentHash, bool isPartial)
        {
            PatchSessionRecord existing = ValidSessionFor(targetPath);
            if (existing != null)
            {
                if (!string.Equals(FileHash(existing.backupFile), existing.originalHash, StringComparison.OrdinalIgnoreCase))
                {
                    throw new InvalidOperationException("已有备份未通过哈希校验");
                }
                GateResolution backupGate = ResolveGateFile(existing.backupFile);
                if (backupGate.Status != "unpatched")
                {
                    throw new InvalidOperationException("已有备份不是可识别的原版文件");
                }
                string matchedHash;
                if (!MatchesBackupPatch(existing.backupFile, backupGate, currentHash, isPartial, out matchedHash))
                {
                    throw new InvalidOperationException("当前补丁文件与备份不对应，可能客户端已更新；未强行覆盖");
                }
                if (!isPartial)
                {
                    SaveSession(new PatchSessionRecord
                    {
                        version = 1,
                        targetPath = existing.targetPath,
                        backupFile = existing.backupFile,
                        originalHash = existing.originalHash,
                        patchedHash = currentHash,
                        phase = "patched"
                    });
                }
                return new BackupInfo { BackupFile = existing.backupFile, OriginalHash = existing.originalHash, BackupGate = backupGate };
            }

            string legacy = targetPath + ".agybak";
            if (!File.Exists(legacy))
            {
                throw new InvalidOperationException(isPartial
                    ? "检测到客户端已部分打补丁，但找不到可验证的原版备份；为避免无法恢复，已取消启动"
                    : "检测到客户端已打补丁，但找不到可验证的原版备份；为避免无法恢复，已取消启动");
            }
            GateResolution legacyGate = ResolveGateFile(legacy);
            if (legacyGate.Status != "unpatched")
            {
                throw new InvalidOperationException("现有 .agybak 不是可识别的原版文件，已取消启动");
            }
            string matchedLegacyHash;
            if (!MatchesBackupPatch(legacy, legacyGate, currentHash, isPartial, out matchedLegacyHash))
            {
                throw new InvalidOperationException("当前文件与 .agybak 备份不属于同一版本，已取消启动");
            }
            BackupInfo adopted = MakeBackupFromFile(targetPath, legacy, null);
            adopted.BackupGate = legacyGate;
            return adopted;
        }

        public PatchOperationResult Apply(string targetPath)
        {
            if (string.IsNullOrWhiteSpace(targetPath) || !File.Exists(targetPath))
            {
                throw new InvalidOperationException("找不到 language_server.exe");
            }
            if ((File.GetAttributes(targetPath) & FileAttributes.ReparsePoint) != 0)
            {
                throw new InvalidOperationException("目标是符号链接，已拒绝修改");
            }

            GateResolution state = ResolveGateFile(targetPath);
            if (state.Status == "unknown")
            {
                throw new InvalidOperationException("没有匹配到受支持的补丁特征；可能是客户端版本已变化，未修改文件");
            }

            string currentHash = FileHash(targetPath);
            BackupInfo backupInfo;
            bool already = false;
            bool upgradedPartial = false;

            if (state.Status == "patched")
            {
                backupInfo = AdoptExistingBackup(targetPath, currentHash, false);
                already = true;
            }
            else if (state.Status == "partial")
            {
                backupInfo = AdoptExistingBackup(targetPath, currentHash, true);
                upgradedPartial = true;
            }
            else
            {
                PatchSessionRecord previous = ValidSessionFor(targetPath);
                if (previous != null &&
                    string.Equals(previous.originalHash, currentHash, StringComparison.OrdinalIgnoreCase) &&
                    string.Equals(FileHash(previous.backupFile), currentHash, StringComparison.OrdinalIgnoreCase))
                {
                    backupInfo = new BackupInfo { BackupFile = previous.backupFile, OriginalHash = currentHash, BackupGate = state };
                }
                else
                {
                    backupInfo = MakeBackupFromFile(targetPath, targetPath, currentHash);
                    backupInfo.BackupGate = state;
                }
            }

            var session = new PatchSessionRecord
            {
                version = 1,
                targetPath = Path.GetFullPath(targetPath),
                backupFile = backupInfo.BackupFile,
                originalHash = backupInfo.OriginalHash,
                patchedHash = null,
                phase = "prepared"
            };
            SaveSession(session);

            string expectedHash = currentHash;
            GateResolution sourceGate = backupInfo.BackupGate ?? state;
            if (!already)
            {
                try
                {
                    expectedHash = AtomicPatchFile(backupInfo.BackupFile, targetPath, sourceGate);
                    if (!string.Equals(FileHash(targetPath), expectedHash, StringComparison.OrdinalIgnoreCase) ||
                        GetStatus(targetPath) != "patched")
                    {
                        throw new InvalidOperationException("写入后的补丁复核失败");
                    }
                }
                catch (Exception ex)
                {
                    string restoreNote = string.Empty;
                    try
                    {
                        Restore(targetPath);
                    }
                    catch (Exception restoreEx)
                    {
                        restoreNote = "；自动回滚也未完成：" + restoreEx.Message;
                    }
                    throw new InvalidOperationException(ex.Message + restoreNote, ex);
                }
            }

            session.phase = "patched";
            session.patchedHash = expectedHash;
            SaveSession(session);

            string detail;
            if (already)
            {
                detail = "补丁已存在，备份与文件版本复核通过";
            }
            else if (upgradedPartial)
            {
                detail = sourceGate.ClientOldCount > 0
                    ? string.Format("已从原版备份补全双门补丁（{0} + ineligible->inexigible 共 {1} 处），写入并复核成功", sourceGate.Gate.Desc, sourceGate.ClientOldCount)
                    : string.Format("已从原版备份补全补丁（{0}），写入并复核成功", sourceGate.Gate.Desc);
            }
            else
            {
                detail = sourceGate.ClientOldCount > 0
                    ? string.Format("{0} + ineligible->inexigible（{1} 处），写入并复核成功", sourceGate.Gate.Desc, sourceGate.ClientOldCount)
                    : string.Format("{0}，写入并复核成功", sourceGate.Gate.Desc);
            }

            return new PatchOperationResult
            {
                Ok = true,
                Already = already,
                Detail = detail,
                Inspection = Inspect(targetPath)
            };
        }

        public PatchOperationResult Restore(string targetPath)
        {
            PatchSessionRecord session = ValidSessionFor(targetPath);
            if (session == null)
            {
                if (!string.IsNullOrWhiteSpace(targetPath) && File.Exists(targetPath) && GetStatus(targetPath) == "unpatched")
                {
                    return new PatchOperationResult { Ok = true, Already = true, Detail = "当前已经是原版" };
                }
                string currentStatus = (!string.IsNullOrWhiteSpace(targetPath) && File.Exists(targetPath))
                    ? GetStatus(targetPath)
                    : "missing";
                if (currentStatus == "patched" || currentStatus == "partial")
                {
                    string currentPatchedHash = FileHash(targetPath);
                    BackupInfo adopted = AdoptExistingBackup(targetPath, currentPatchedHash, currentStatus == "partial");
                    SaveSession(new PatchSessionRecord
                    {
                        version = 1,
                        targetPath = Path.GetFullPath(targetPath),
                        backupFile = adopted.BackupFile,
                        originalHash = adopted.OriginalHash,
                        patchedHash = currentPatchedHash,
                        phase = currentStatus
                    });
                    return Restore(targetPath);
                }
                throw new InvalidOperationException("没有可用于恢复的原版备份记录");
            }

            if (!File.Exists(targetPath))
            {
                throw new InvalidOperationException("找不到待恢复的 language_server.exe");
            }

            string targetStatus = ResolveGateFile(targetPath).Status;
            if (targetStatus == "unpatched")
            {
                ClearSession();
                return new PatchOperationResult { Ok = true, Already = true, Detail = "当前已经是原版" };
            }

            if (!string.Equals(FileHash(session.backupFile), session.originalHash, StringComparison.OrdinalIgnoreCase))
            {
                throw new InvalidOperationException("原版备份哈希不匹配，已拒绝恢复");
            }
            GateResolution backupGate = ResolveGateFile(session.backupFile);
            if (backupGate.Status != "unpatched")
            {
                throw new InvalidOperationException("备份不是可识别的原版文件，已拒绝恢复");
            }

            string currentHash = FileHash(targetPath);
            string expectedHash;
            if (!MatchesBackupPatch(session.backupFile, backupGate, currentHash, targetStatus == "partial", out expectedHash))
            {
                throw new InvalidOperationException("当前文件已在补丁后被其他程序改变，可能客户端刚更新；已拒绝用旧备份覆盖");
            }
            if (!string.IsNullOrEmpty(session.patchedHash) &&
                !string.Equals(session.patchedHash, expectedHash, StringComparison.OrdinalIgnoreCase))
            {
                throw new InvalidOperationException("补丁记录内部校验失败，已拒绝恢复");
            }

            AtomicCopyFile(session.backupFile, targetPath);
            if (!string.Equals(FileHash(targetPath), session.originalHash, StringComparison.OrdinalIgnoreCase) ||
                GetStatus(targetPath) != "unpatched")
            {
                throw new InvalidOperationException("恢复后的文件复核失败，原版备份仍保留，可再次尝试");
            }

            ClearSession();
            return new PatchOperationResult
            {
                Ok = true,
                Already = false,
                Detail = "已从校验通过的原版备份恢复，并复核文件哈希"
            };
        }

        private static string GetDictString(Dictionary<string, object> dict, string key)
        {
            object val;
            if (!dict.TryGetValue(key, out val) || val == null)
            {
                return null;
            }
            return Convert.ToString(val);
        }

        private sealed class BackupInfo
        {
            public string BackupFile;
            public string OriginalHash;
            public GateResolution BackupGate;
        }
    }
}
