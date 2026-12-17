using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading;

namespace DshLabels
{
    internal sealed class ScanResult
    {
        public List<Entry> Rows = new List<Entry>();
        public int Count, Low, ExplicitLow, Errors, Skipped, Exe, LowExe, Hidden;
        public bool Cancelled;
    }

    internal sealed class ScanProgress
    {
        public string Path;
        public int Count, Low;
    }

    internal static class Scanner
    {
        public static ScanResult Run(string[] paths, bool deep, CancellationToken token,
                                     Action<ScanProgress> progress)
        {
            return new Walk(token, progress).Run(paths, deep);
        }

        // Keep only requested paths, their ancestors and the pending directories.
        // A large number of ordinary files must not cause the result list to grow.
        sealed class Walk
        {
            readonly CancellationToken token;
            readonly Action<ScanProgress> progress;
            readonly Stopwatch clock = Stopwatch.StartNew();
            readonly ScanResult result = new ScanResult();
            readonly Dictionary<string, Entry> pinned =
                new Dictionary<string, Entry>(StringComparer.OrdinalIgnoreCase);
            readonly HashSet<string> requested = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            readonly Stack<Entry> pending = new Stack<Entry>();
            long nextReport;
            int errorsLeft = 100, skippedLeft = 100, explicitLeft = 200, lowLeft = 200;

            public Walk(CancellationToken token, Action<ScanProgress> progress)
            {
                this.token = token;
                this.progress = progress;
            }

            public ScanResult Run(string[] paths, bool deep)
            {
                try {
                    token.ThrowIfCancellationRequested();
                    foreach (string raw in paths) {
                        token.ThrowIfCancellationRequested();
                        InspectTarget(raw, deep);
                    }
                    while (pending.Count > 0) {
                        token.ThrowIfCancellationRequested();
                        Enumerate(pending.Pop());
                    }
                } catch (OperationCanceledException) {
                    if (!token.IsCancellationRequested) throw;
                    result.Cancelled = true;
                }
                result.Rows = result.Rows.OrderByDescending(e => e.CanRepair)
                    .ThenByDescending(e => e.ExplicitLow).ToList();
                return result;
            }

            void InspectTarget(string raw, bool deep)
            {
                string target;
                var chain = new Stack<string>();
                try {
                    target = LocalPaths.Normalize(raw);
                    if (!requested.Add(target)) return;
                    for (string p = target; !String.IsNullOrEmpty(p); p = Path.GetDirectoryName(p))
                        chain.Push(p);
                } catch (Exception ex) {
                    result.Errors++;
                    result.Rows.Add(new Entry { Path = raw ?? "", Kind = "目标", Status = "路径无效",
                        Failed = true, Detail = ex.Message });
                    return;
                }

                // Inspect from root to leaf so a target underneath a link is never opened.
                while (chain.Count != 0) {
                    string path = chain.Pop();
                    Entry entry;
                    if (!pinned.TryGetValue(path, out entry)) {
                        entry = Inspect(path, true);
                        pinned.Add(path, entry);
                    }
                    if (chain.Count == 0) {
                        if (deep && CanDescend(entry)) pending.Push(entry);
                    } else if (!CanDescend(entry)) {
                        result.Skipped++;
                        result.Rows.Add(new Entry { Path = target, Kind = "目标", Status = "未检查",
                            Reparse = entry.Reparse, Failed = !entry.Reparse,
                            Detail = "无法继续检查，请核对上级路径 " + path });
                        return;
                    }
                }
            }

            static bool CanDescend(Entry entry)
            {
                return entry.Directory && !entry.Failed && !entry.Reparse;
            }

            Entry Inspect(string path, bool keep)
            {
                token.ThrowIfCancellationRequested();
                if (progress != null && clock.ElapsedMilliseconds >= nextReport) {
                    progress(new ScanProgress { Path = path, Count = result.Count, Low = result.Low });
                    nextReport = clock.ElapsedMilliseconds + 150;
                    token.ThrowIfCancellationRequested();
                }
                Entry e = LabelStore.Inspect(path);
                result.Count++;
                if (e.Failed) result.Errors++;
                else if (e.Reparse) result.Skipped++;
                else {
                    if (e.Low) result.Low++;
                    if (e.ExplicitLow) result.ExplicitLow++;
                    if (!e.Directory && path.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)) {
                        result.Exe++;
                        if (e.Low) result.LowExe++;
                    }
                }

                if (keep || e.CanRepair) result.Rows.Add(e);
                else if (e.Failed) Sample(e, ref errorsLeft);
                else if (e.Reparse) Sample(e, ref skippedLeft);
                else if (e.ExplicitLow) Sample(e, ref explicitLeft);
                else if (e.Low) Sample(e, ref lowLeft);
                return e;
            }

            void Sample(Entry e, ref int remaining)
            {
                if (remaining > 0) {
                    remaining--;
                    result.Rows.Add(e);
                } else result.Hidden++;
            }

            void Enumerate(Entry directory)
            {
                try {
                    // Recheck the path after any wait on the pending stack.
                    LocalPaths.CheckComponents(directory.Path, true);
                    foreach (string path in Directory.EnumerateFileSystemEntries(directory.Path)) {
                        token.ThrowIfCancellationRequested();
                        // All requested directories are already scheduled. Their ancestors
                        // can also be inside the current tree and still need to be visited.
                        Entry child;
                        if (pinned.TryGetValue(path, out child)) {
                            if (requested.Contains(path)) continue;
                        } else child = Inspect(path, false);
                        if (CanDescend(child)) pending.Push(child);
                    }
                } catch (ReparseException ex) {
                    result.Skipped++;
                    EnumerationIssue(directory, true, ex.Message);
                } catch (Exception ex) {
                    if (!(ex is IOException || ex is UnauthorizedAccessException ||
                          ex is System.Security.SecurityException || ex is ArgumentException ||
                          ex is NotSupportedException)) throw;
                    result.Errors++;
                    EnumerationIssue(directory, false, ex.Message);
                }
            }

            void EnumerationIssue(Entry directory, bool reparse, string reason)
            {
                // Label lookup may have succeeded even if listing the children failed.
                // Retain the original label and distinguish the incomplete enumeration.
                bool visible = pinned.ContainsKey(directory.Path) || directory.CanRepair ||
                    (directory.Low && result.Rows.Contains(directory));
                directory.CanRepair = false;
                directory.Reparse = reparse;
                directory.Failed = !reparse;
                directory.Detail = "未能完整检查子项。" + reason + " " + directory.Detail;
                directory.Status += reparse ? " · 跳过" : " · 枚举失败";
                if (visible) return;
                if (directory.Low) result.Hidden--; // Already counted as an omitted Low sample.
                if (reparse) Sample(directory, ref skippedLeft);
                else Sample(directory, ref errorsLeft);
            }
        }
    }
}
