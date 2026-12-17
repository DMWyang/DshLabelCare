using System;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Security.AccessControl;
using System.Security.Cryptography;
using System.Security.Principal;
using System.Threading;

namespace DshLabels
{
    // Standalone test entry point only. Build with the checks-only backup directory.
    internal static class LabelTests
    {
        private static string root;
        private static string checks;
        private static int failed;

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, ExactSpelling = true, SetLastError = true)]
        private static extern bool CreateHardLinkW(string link, string original, IntPtr security);

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, ExactSpelling = true, SetLastError = true)]
        [return: MarshalAs(UnmanagedType.U1)]
        private static extern bool CreateSymbolicLinkW(string link, string target, uint flags);

        private sealed class SkipSymlinkException : Exception { }

        private static void Check(bool ok, string message)
        {
            if (!ok) throw new InvalidOperationException(message);
        }

        private static void Run(string name, Action test)
        {
            try
            {
                test();
                Console.WriteLine("PASS " + name);
            }
            catch (SkipSymlinkException)
            {
                Console.WriteLine("SKIP " + name + ": no symlink creation privilege");
            }
            catch (Exception error)
            {
                failed++;
                Console.Error.WriteLine("FAIL " + name + ": " + error);
            }
        }

        private static void MustReject(Action write, string reason)
        {
            try { write(); }
            catch (Exception e)
            {
                Console.WriteLine("  Rejected " + reason + ": " + e.Message);
                return;
            }
            throw new InvalidOperationException("Unexpectedly accepted " + reason);
        }

        private static void NoLinks(string path)
        {
            string parent = Path.GetDirectoryName(path);
            if (parent != null) NoLinks(parent);
            Check((File.GetAttributes(path) & FileAttributes.ReparsePoint) == 0,
                  "Reparse point in test path: " + path);
        }

        private static string FreshFile(string name)
        {
            string path = Path.Combine(root, name);
            NoLinks(Path.GetDirectoryName(path));
            using (new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None)) { }
            return path;
        }

        private static void SetSample(string path, string level)
        {
            Check(path.StartsWith(root + "\\", StringComparison.OrdinalIgnoreCase), "Outside fixture");
            NoLinks(path);
            var info = new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, "icacls.exe"),
                "\"" + path + "\" /setintegritylevel \"" + level + "\" /L");
            info.UseShellExecute = false;
            info.CreateNoWindow = true;
            info.RedirectStandardOutput = true;
            using (Process p = Process.Start(info))
            {
                string output = p.StandardOutput.ReadToEnd();
                p.WaitForExit();
                Check(p.ExitCode == 0, "icacls failed for " + level + " on " + path + ": " + output);
            }
        }

        private static string Dacl(string path)
        {
            NoLinks(path);
            const AccessControlSections access = AccessControlSections.Access;
            FileSystemSecurity acl = Directory.Exists(path)
                ? (FileSystemSecurity)Directory.GetAccessControl(path, access)
                : File.GetAccessControl(path, access);
            return acl.GetSecurityDescriptorSddlForm(access);
        }

        private static Entry Read(string path)
        {
            NoLinks(path);
            Entry item = LabelStore.Inspect(path);
            Check(!item.Failed && !item.Reparse, path + ": " + item.Status + " " + item.Detail);
            return item;
        }

        private static Entry Unlabeled(string path)
        {
            Entry item = Read(path);
            Check(item.LabelCount == 0 && !item.Low && !item.ExplicitLow && !item.CanRepair,
                  "Expected no label: " + path + " " + item.Status);
            return item;
        }

        private static Entry Low(string path, bool direct)
        {
            Entry item = Read(path);
            Check(item.LabelCount == 1 && item.Low && item.ExplicitLow == direct && item.CanRepair == direct,
                  "Expected " + (direct ? "explicit" : "inherited") + " Low: " +
                  path + " " + item.Status + " " + item.Detail);
            return item;
        }

        private static string Repair(Entry item)
        {
            string backup = LabelStore.Repair(item);
            Check(Path.IsPathRooted(backup) &&
                  Path.GetFullPath(backup).StartsWith(checks + "\\", StringComparison.OrdinalIgnoreCase),
                  "Expected a test backup under checks");
            NoLinks(backup);
            Check(new FileInfo(backup).Length > 0, "Empty backup");
            Unlabeled(item.Path);
            return backup;
        }

        private static void ProtectedLevel(string level, string expected)
        {
            string path = FreshFile(expected + ".txt");
            SetSample(path, level);
            Entry item = Read(path);
            Check(item.LabelCount == 1 && item.Status.Contains(expected) &&
                  !item.Low && !item.CanRepair, "Unexpected level: " + item.Status);
            MustReject(delegate { LabelStore.Repair(item); }, expected);
            Check(Read(path).Status == item.Status, expected + " changed");
        }

        private static void RoundTrip()
        {
            string path = FreshFile("\u6837\u672c file.exe");
            Entry initial = Unlabeled(path);
            MustReject(delegate { LabelStore.Repair(initial); }, "unlabeled file");
            SetSample(path, "L");
            Entry original = Low(path, true);
            string before = Dacl(path);
            string backup = Repair(original);
            Check(Dacl(path) == before, "DACL changed on repair");
            LabelStore.Restore(backup);
            Check(Low(path, true).Identity == original.Identity, "Identity changed on restore");
            Check(Dacl(path) == before, "DACL changed on restore");
            MustReject(delegate { LabelStore.Restore(backup); }, "restore over existing Low");
            Low(path, true);
        }

        private static void DirectoryRoundTrip()
        {
            string folder = Directory.CreateDirectory(Path.Combine(root, "parent")).FullName;
            NoLinks(folder);
            string child = Directory.CreateDirectory(Path.Combine(folder, "child")).FullName;
            string leaf = FreshFile(@"parent\child\leaf.exe");
            SetSample(folder, "(OI)(CI)L");
            Entry parent = Low(folder, true);
            Low(child, false);
            Entry inherited = Low(leaf, false);
            MustReject(delegate { LabelStore.Repair(inherited); }, "inherited Low");
            Low(leaf, false);
            string a = Dacl(folder), b = Dacl(child), c = Dacl(leaf);
            string backup = Repair(parent);
            Unlabeled(child);
            Unlabeled(leaf);
            Check(a == Dacl(folder) && b == Dacl(child) && c == Dacl(leaf), "Tree DACL changed on repair");
            LabelStore.Restore(backup);
            Low(folder, true);
            Low(child, false);
            Low(leaf, false);
            Check(a == Dacl(folder) && b == Dacl(child) && c == Dacl(leaf), "Tree DACL changed on restore");
        }

        private static void ChangedIdentity()
        {
            string path = FreshFile("replace.txt");
            SetSample(path, "L");
            Entry old = Low(path, true);
            string backup = Repair(old);
            File.Move(path, Path.Combine(root, "original.txt"));
            FreshFile("replace.txt");
            Check(Unlabeled(path).Identity != old.Identity, "Reused file identity");
            MustReject(delegate { LabelStore.Restore(backup); }, "restore to replacement");
            Unlabeled(path);
            SetSample(path, "L");
            MustReject(delegate { LabelStore.Repair(old); }, "stale selection, same label on replacement");
            Low(path, true);
        }

        private static void ChangedLevel()
        {
            string path = FreshFile("changed.txt");
            SetSample(path, "L");
            Entry old = Low(path, true);
            string backup = Repair(old);
            SetSample(path, "M");
            MustReject(delegate { LabelStore.Restore(backup); }, "restore over Medium");
            MustReject(delegate { LabelStore.Repair(old); }, "stale selection, new Medium");
            Check(Read(path).Status.Contains("Medium"), "Medium was not preserved");
        }

        private static void DamagedRecord()
        {
            string path = FreshFile("damaged.txt");
            SetSample(path, "L");
            string backup = Repair(Low(path, true));
            byte[] copy = File.ReadAllBytes(backup);
            copy[copy.Length / 2] ^= 1;
            string folder = Path.Combine(checks, "Backups");
            Check(String.Equals(Path.GetDirectoryName(backup), folder, StringComparison.OrdinalIgnoreCase),
                  "Wrong folder for encrypted backup test");
            NoLinks(folder);
            string damaged = Path.Combine(folder, "damaged-" + Guid.NewGuid().ToString("N") + ".dlb");
            using (var stream = new FileStream(damaged, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                stream.Write(copy, 0, copy.Length);
            try
            {
                LabelStore.Restore(damaged);
                throw new InvalidOperationException("Tampered backup was accepted");
            }
            catch (CryptographicException e)
            {
                Console.WriteLine("  DPAPI rejected damaged backup: " + e.Message);
            }
            Unlabeled(path);
            LabelStore.Restore(backup);
            Low(path, true);
        }

        private static void HardLinks()
        {
            string path = FreshFile("hardlink-original.txt");
            SetSample(path, "L");
            Entry prior = Low(path, true);
            string link = Path.Combine(root, "hardlink-other.txt");
            if (!CreateHardLinkW(link, path, IntPtr.Zero)) throw new Win32Exception(Marshal.GetLastWin32Error());
            foreach (string name in new[] { path, link })
            {
                Entry item = Read(name);
                Check(item.Identity == prior.Identity && item.ExplicitLow && !item.CanRepair,
                      "Multiple links must make both names read-only: " + name);
                MustReject(delegate { LabelStore.Repair(item); }, "hard link");
            }
            MustReject(delegate { LabelStore.Repair(prior); }, "selection predating hard link");
            Check(Read(path).ExplicitLow && Read(link).ExplicitLow, "Hard-linked file changed");
        }

        private static void SkipReparsePoint()
        {
            string folder = Directory.CreateDirectory(Path.Combine(root, "links")).FullName;
            string target = Directory.CreateDirectory(Path.Combine(root, "link-target")).FullName;
            NoLinks(folder);
            NoLinks(target);
            string leaf = FreshFile(@"link-target\skip.exe");
            SetSample(leaf, "L");
            string link = Path.Combine(folder, "shortcut");
            if (!CreateSymbolicLinkW(link, target, 1)) // SYMBOLIC_LINK_FLAG_DIRECTORY
            {
                int error = Marshal.GetLastWin32Error();
                if (error == 1314 || error == 5) throw new SkipSymlinkException();
                throw new Win32Exception(error);
            }
            Entry item = LabelStore.Inspect(link);
            Check(item.Reparse && !item.CanRepair, "Directory symlink not skipped");
            Check(LabelStore.Inspect(Path.Combine(link, "skip.exe")).Reparse, "Symlink ancestor not skipped");
            ScanResult result = Scanner.Run(new[] { folder }, true, CancellationToken.None, null);
            Check(result.Errors == 0 && result.Skipped == 1 && result.Exe == 0 &&
                  result.Rows.Any(row => row.Path == link && row.Reparse),
                  "Recursive scan must report but not follow the symlink");
            Low(leaf, true);
        }

        private static void ExplicitChild()
        {
            string folder = Directory.CreateDirectory(Path.Combine(root, "mixed")).FullName;
            string special = FreshFile(@"mixed\medium.exe");
            string other = FreshFile(@"mixed\ordinary.exe");
            SetSample(folder, "(OI)(CI)L");
            SetSample(special, "M");
            Entry medium = Read(special);
            Check(medium.LabelCount == 1 && !medium.Low && medium.Status.Contains("Medium") &&
                  (medium.Flags & 16) == 0, "Fixture lacks explicit Medium: " + medium.Status);
            Low(other, false);
            string backup = Repair(Low(folder, true));
            Unlabeled(other);
            Entry after = Read(special);
            Check(after.Status == medium.Status && after.Flags == medium.Flags && after.Detail == medium.Detail,
                  "Explicit Medium changed when repairing parent: " + after.Status);
            LabelStore.Restore(backup);
            Low(other, false);
            after = Read(special);
            Check(after.Status == medium.Status && after.Flags == medium.Flags && after.Detail == medium.Detail,
                  "Explicit Medium changed when restoring parent: " + after.Status);
        }

        private static void CancelScan()
        {
            string folder = Directory.CreateDirectory(Path.Combine(root, "cancel")).FullName;
            FreshFile(@"cancel\unread.exe");
            using (var stop = new CancellationTokenSource())
            {
                int reports = 0;
                ScanResult interrupted = Scanner.Run(new[] { folder }, true, stop.Token,
                    delegate(ScanProgress progress) { reports++; stop.Cancel(); });
                Check(reports == 1 && interrupted.Cancelled && interrupted.Errors == 0 && interrupted.Exe == 0,
                      "Cancelled scan did not stop on first progress report");
                ScanResult early = Scanner.Run(new[] { folder }, true, stop.Token, null);
                Check(early.Cancelled && early.Count == 0 && early.Rows.Count == 0, "Pre-cancelled scan did work");
            }
        }

        private static void OverlappingTargets()
        {
            string folder = Directory.CreateDirectory(Path.Combine(root, "overlap")).FullName;
            string child = Directory.CreateDirectory(Path.Combine(folder, "sub")).FullName;
            Directory.CreateDirectory(Path.Combine(child, "nested"));
            string low = FreshFile(@"overlap\sub\nested\low.exe");
            SetSample(low, "L");
            FreshFile(@"overlap\sub\regular.exe");
            FreshFile(@"overlap\other.txt");
            int ancestors = 0;
            for (string p = Path.GetDirectoryName(folder); p != null; p = Path.GetDirectoryName(p))
                ++ancestors;
            foreach (string[] paths in new[] {
                new[] { folder }, new[] { folder, low, child, folder, low },
                new[] { low, low.ToUpperInvariant(), folder, child, child } })
            {
                ScanResult scan = Scanner.Run(paths, true, CancellationToken.None, null);
                Check(scan.Count == ancestors + 6 && scan.Errors == 0 && scan.Skipped == 0 &&
                      scan.Exe == 2 && scan.LowExe == 1 && scan.Rows.Count(row => row.Path == low) == 1 &&
                      scan.Rows.Select(row => row.Path).Distinct(StringComparer.OrdinalIgnoreCase).Count() == scan.Rows.Count,
                      "Unexpected count or duplicate result in overlapping scan: " + scan.Count);
            }
        }

        public static int Main()
        {
            checks = Path.GetFullPath("checks");
            NoLinks(checks);
            Check(String.Equals(LabelStore.BackupDir, Path.Combine(checks, "Backups"), StringComparison.OrdinalIgnoreCase),
                  "Compile with /define:TEST to keep all test backups inside checks");
            root = Path.Combine(checks, "Test-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(root);
            NoLinks(root);
            Console.WriteLine("Fixtures: " + root);
            Run("single file, DACL, restore", RoundTrip);
            Run("Medium", delegate { ProtectedLevel("M", "Medium"); });
            if (new WindowsPrincipal(WindowsIdentity.GetCurrent()).IsInRole(WindowsBuiltInRole.Administrator))
                Run("High", delegate { ProtectedLevel("H", "High"); });
            else Console.WriteLine("SKIP High: elevated setup required");
            Run("directory inheritance and DACL", DirectoryRoundTrip);
            Run("replacement at same path", ChangedIdentity);
            Run("changed label", ChangedLevel);
            Run("damaged backup", DamagedRecord);
            Run("hard links", HardLinks);
            Run("reparse points", SkipReparsePoint);
            Run("explicit Medium child during propagation", ExplicitChild);
            Run("scanner cancellation", CancelScan);
            Run("overlapping scanner targets", OverlappingTargets);
            Console.WriteLine("Failures: " + failed);
            return failed == 0 ? 0 : 1;
        }
    }
}
