using System;
using System.IO;
using System.Collections.Generic;
using System.Linq;
using System.Text;

namespace DshLabels
{
    internal sealed class Report
    {
        public readonly string[] Targets;
        public readonly bool Deep;
        public readonly ScanResult Result;
        public readonly DateTime Time = DateTime.Now;
        public readonly string Notice, Headline, Totals, Scope, Caption;
        public readonly bool Incomplete;
        public readonly List<Entry> Rows;

        public Report(string[] paths,bool deep, ScanResult r,string notice)
        {
            Deep=deep; Targets=paths; Result=r; Notice=notice;
            Scope=deep ? "深度检查" : "快速检查";
            Incomplete=r.Cancelled || r.Errors>0 || r.Skipped>0 || !String.IsNullOrEmpty(notice);
            string headline = r.Low>0 ? String.Format("发现 {0:N0} 项 Low 标签", r.Low) :
                Incomplete ? "部分路径未检查" : deep ? "未发现 Low 标签" : "目标及上级未发现 Low 标签";
            if (r.Cancelled) headline="已取消，以下为部分结果";
            Headline=headline;
            Totals=String.Format("{0}   ·   共 {1:N0} 项   ·   {2}显式 Low {3:N0}   ·   失败 {4:N0}   ·   跳过 {5:N0}",
                Scope,r.Count,deep || r.Exe>0 ? String.Format("程序 {0:N0}（Low {1:N0}）  ·   ",r.Exe,r.LowExe) : "",r.ExplicitLow,r.Errors,r.Skipped);
            Caption=deep ? "列出目标、上级和异常样本" : "只检查目标和上级路径，目录内部请用深度检查";
            if (r.Hidden>0) Caption+="，另有 "+r.Hidden.ToString("N0")+" 条样本已省略";
            var targets=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach(string p in paths) { try {targets.Add(LocalPaths.Normalize(p));} catch { targets.Add(p); } }
            foreach (Entry e in r.Rows) {
                e.ScopeText=targets.Contains(e.Path) ? "目标" :
                    targets.Any(p=>LocalPaths.Inside(e.Path,p)) ? "子项" : "上级";
                if (e.ScopeText=="上级" && e.CanRepair) {
                    e.CanRepair=false;
                    e.Detail+=" 如需处理上级，请核实影响范围后单独选择该目录。";
                }
            }
            Rows=r.Rows.OrderByDescending(x=>x.CanRepair).ThenByDescending(x=>x.ExplicitLow)
                .ThenByDescending(x=>x.Low).ThenByDescending(x=>x.Failed || x.Reparse)
                .ThenBy(x=>x.ScopeText=="目标" ? 0 : x.ScopeText=="子项" ? 1 : 2)
                .ThenByDescending(x=>x.ScopeText=="上级" ? x.Path.Length : 0).ToList();
        }

        public string Text()
        {
            var s=new StringBuilder();
            s.AppendLine("DSH 工作区完整性标签检查报告");
            s.AppendLine(Time.ToString("yyyy-MM-dd HH:mm:ss") + "  " + Environment.MachineName);
            s.AppendLine().AppendLine(Headline).AppendLine(Totals);
            s.AppendFormat("含 Low 的应用程序 {0:N0} 个，含 Low 的对象合计 {1:N0} 项。\r\n", Result.LowExe,Result.Low);
            if(Incomplete) s.AppendLine("检查不完整，不代表未检查位置的状态。");
            if(!String.IsNullOrEmpty(Notice)) s.AppendLine(Notice);
            s.AppendLine().AppendLine("检查范围");
            foreach(string path in Targets) s.AppendLine("  "+path);
            s.AppendLine().AppendLine(Caption);
            foreach(var e in Rows) {
                s.AppendFormat("[{0} · {1} · {2}]  {3}\r\n  {4}\r\n",e.ScopeText,e.Kind,e.Status,e.Path,e.Detail);
            }
            s.AppendLine().AppendLine("计数含去重后的上级目录。无标签时 Windows 默认按 Medium 处理。");
            s.AppendLine("本次检查只读取完整性标签。标签不能证明由哪个程序写入，也不能证明文件内容可信。");
            return s.ToString();
        }
    }
}
