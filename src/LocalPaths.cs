using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.Serialization;
using System.Runtime.Serialization.Json;

namespace DshLabels
{
    internal static class LocalPaths
    {
        public static readonly string Home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        public static readonly string Local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        public static readonly string Config = Path.Combine(Home, @".dsh\storages\workspace.json");
        internal static readonly StringComparison Compare = StringComparison.OrdinalIgnoreCase;
        static string Special(Environment.SpecialFolder folder) { return Environment.GetFolderPath(folder); }

        // A registered installation may be outside Program Files. Treat it as read-only.
        static string HarnessInstall(string hive)
        {
            try {
                string key=hive+@"\SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall\1bf39983-50d0-5fe0-9ef4-cece76f67c5e";
                if (!String.Equals(Microsoft.Win32.Registry.GetValue(key,"DisplayName",null) as string,
                    "DeepSeek Harness",Compare)) return null;
                string location=Microsoft.Win32.Registry.GetValue(key,"InstallLocation",null) as string;
                return String.IsNullOrWhiteSpace(location) ? null : Normalize(location);
            } catch(Exception) { return null; }
        }

        static readonly string[] ProtectedTrees = new string[] {
            Special(Environment.SpecialFolder.Windows), Special(Environment.SpecialFolder.ProgramFiles),
            Special(Environment.SpecialFolder.ProgramFilesX86), Special(Environment.SpecialFolder.CommonApplicationData),
            Path.Combine(Home,"AppData"), Path.Combine(Home,".dsh"), Path.Combine(Home,".codex"),
            Path.Combine(Home,".ssh"), Path.Combine(Home, ".gnupg"), Path.Combine(Home, ".aws"),
            HarnessInstall("HKEY_CURRENT_USER"), HarnessInstall("HKEY_LOCAL_MACHINE"),
            AppDomain.CurrentDomain.BaseDirectory.TrimEnd('\\')
        };
        static readonly string[] ProtectedRoots = new string[] {
            Home, Path.GetDirectoryName(Home), Special(Environment.SpecialFolder.MyDocuments),
            Special(Environment.SpecialFolder.DesktopDirectory), Special(Environment.SpecialFolder.CommonDesktopDirectory),
            Path.Combine(Home, "Downloads"), Path.Combine(Home, "OneDrive"),
            Special(Environment.SpecialFolder.MyPictures), Special(Environment.SpecialFolder.MyMusic),
            Special(Environment.SpecialFolder.MyVideos)
        };
        static readonly string[] Reserved = new string[] { "$RECYCLE.BIN", "System Volume Information",
            "Recovery", "Windows", "ProgramData", "Program Files", "Program Files (x86)", "WindowsApps",
            "Windows.old", "PerfLogs", "Boot", "EFI", "Config.Msi", "$WinREAgent" };

        public static bool Inside(string path, string root)
        {
            if (String.IsNullOrWhiteSpace(root)) return false;
            return path.Equals(root, Compare) || path.StartsWith(root.TrimEnd('\\') + "\\", Compare);
        }

        public static string Normalize(string input)
        {
            if (String.IsNullOrWhiteSpace(input)) throw new IOException("路径为空。");
            string s = input.Replace('/','\\');
            if (s.Length < 3 || !Char.IsLetter(s[0]) || s[1] != ':' || s[2] != '\\' ||
                s.IndexOf(':', 2) >= 0 || s.IndexOfAny(new char[]{'*','?','"','|','<','>'}) >= 0)
                throw new IOException("只支持带盘符的本地绝对路径。");
            if (s.Length > 3) s = s.TrimEnd('\\');
            if (s.Length > 3) {
                foreach (string part in s.Substring(3).Split('\\')) {
                    if (part.Length == 0 || part.EndsWith(" ") || part.EndsWith("."))
                        throw new IOException("路径中含有不明确的目录名。");
                    if (part.Any(c => Char.IsControl(c) || (c >= 0x202a && c <= 0x202e) ||
                        (c >= 0x2066 && c <= 0x2069))) throw new IOException("路径包含不可见控制字符。");
                }
            }
            string path = Path.GetFullPath(s);
            if (!path.Equals(s, Compare)) throw new IOException("请选择未重定向的规范路径。");
            return path;
        }

        public static void CheckDisk(string path) {
            var drive = new DriveInfo(Path.GetPathRoot(path));
            if (drive.DriveType != DriveType.Fixed || !String.Equals(drive.DriveFormat, "NTFS", Compare))
                throw new IOException("只支持本机固定 NTFS 磁盘。");
        }

        public static string Restriction(string path)
        {
            if (path.Length <= 3) return "磁盘根目录仅供查看。";
            string top = path.Substring(3).Split('\\')[0];
            if (Reserved.Contains(top, StringComparer.OrdinalIgnoreCase) ||
                ProtectedTrees.Any(x => Inside(path,x)) || ProtectedRoots.Any(x => path.Equals(x,Compare)))
                return "系统、个人主目录或程序保留位置仅供查看。";
            if (top.Equals("Users",Compare) && !Inside(path,Home))
                return "其他用户或共享配置目录仅供查看。";
            if (path.IndexOf(@"\AppData\", Compare) >= 0 || path.EndsWith(@"\AppData",Compare))
                return "应用数据目录仅供查看。";
            return null;
        }

        public static void CheckComponents(string path, bool includeLast)
        {
            var chain=new Stack<string>();
            for(string p=includeLast ? path : Path.GetDirectoryName(path); !String.IsNullOrEmpty(p); p=Path.GetDirectoryName(p))
                chain.Push(p);
            while(chain.Count>0) {
                if ((File.GetAttributes(chain.Pop()) & FileAttributes.ReparsePoint) != 0)
                    throw new ReparseException("路径含符号链接、联接点或其他重解析点。");
            }
        }

        [DataContract] class Workspace { [DataMember(Name="path")] public string Location {get;set;} }
        [DataContract] class Tables { [DataMember(Name="workspaces")] public Dictionary<string,Workspace> Map {get;set;} }
        [DataContract] class Document { [DataMember(Name="tables")] public Tables Data {get;set;} }

        public static string[] Defaults(out string notice)
        {
            notice = "";
            try {
                CheckDisk(Config);
                CheckComponents(Config, true);
                Document doc;
                using (var f = new FileStream(Config, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete)) {
                    if (f.Length > 8388608) throw new IOException("配置文件过大。");
                    var parser = new DataContractJsonSerializer(typeof(Document),
                        new DataContractJsonSerializerSettings { UseSimpleDictionaryFormat = true, MaxItemsInObjectGraph = 100000 });
                    doc = (Document)parser.ReadObject(f);
                }
                if (doc == null || doc.Data == null || doc.Data.Map == null) throw new IOException("未识别工作区列表。");
                var paths = new List<string>();
                int ignored = 0;
                foreach (var w in doc.Data.Map.Values) {
                    try {
                        string p = Normalize(w.Location);
                        CheckDisk(p);
                        if (Restriction(p) != null) { ignored++; continue; }
                        if (!paths.Contains(p,StringComparer.OrdinalIgnoreCase)) paths.Add(p);
                    } catch { ignored++; }
                }
                if (ignored != 0) notice = "已略过 " + ignored + " 个不支持的配置路径。";
                if (paths.Count != 0) return paths.OrderBy(p=>p.Length).ToArray();
                notice = "未找到可用的 DSH 工作区。请选择文件或目录。";
            } catch (Exception ex) { notice = "未读取到 DSH 工作区，请手动选择。 " + ex.Message; }
            return new string[0];
        }
    }
    internal class ReparseException : IOException { public ReparseException(string message) : base(message) {} }
}
