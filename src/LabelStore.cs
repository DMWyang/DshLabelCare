using System;
using System.IO;
using System.ComponentModel;
using Microsoft.Win32.SafeHandles;
using System.Runtime.InteropServices;
using System.Security.Principal;
using System.Text;
using System.Collections.Generic;
using System.Linq;

namespace DshLabels
{
    internal sealed class Entry
    {
        public string Path,Kind,Status,Detail,Identity;
        public bool Directory,Reparse,Low,ExplicitLow,CanRepair,Failed;
        public int LabelCount;
        internal byte Flags;
        public string ScopeText { get; set; }
        public string DisplayPath { get { return Path; } }
        public string DisplayKind { get { return Kind; } }
        public string DisplayStatus { get { return Status; } }
        public string DisplayDetail { get { return Detail; } }
        public string TextColor { get { return Failed ? "#B13A2C" : Low ? "#A15308" :
            Reparse ? "#776B53" : LabelCount == 0 ? "#087367" : "#375585"; } }
        public string ChipColor { get { return Failed ? "#FCEAE7" : Low ? "#FFF0D8" :
            Reparse ? "#F5F1EA" : LabelCount == 0 ? "#E4F5EE" : "#E8F0FD"; } }
    }

    internal static partial class LabelStore
    {
        const uint ReadControl = 0x20000, ReadAttr = 0x80, WriteOwner = 0x80000;
        const uint BackupSemantics = 0x02000000, OpenReparsePoint = 0x00200000;
        const uint FileObject = 1, LabelInfo = 0x10, OpenExisting = 3;
        const byte LabelType = 0x11, Inherited = 0x10;
        const string LowSid = "S-1-16-4096";
        static readonly IntPtr Nil = IntPtr.Zero;

        [StructLayout(LayoutKind.Sequential)]
        struct FileInfoNative {
            internal uint Attributes, CreatedLo, CreatedHi, AccessLo, AccessHi,
                    WriteLo, WriteHi, Serial, SizeHi, SizeLo, Links, IndexHi, IndexLo;
        }
        [DllImport("kernel32.dll", CharSet=CharSet.Unicode, SetLastError=true)]
        static extern SafeFileHandle CreateFile(string path, uint desired, uint share, IntPtr sa,
            uint disposition, uint flags, IntPtr template);
        [DllImport("kernel32.dll", SetLastError=true)]
        static extern bool GetFileInformationByHandle(SafeFileHandle handle, out FileInfoNative info);
        [DllImport("kernel32.dll", CharSet=CharSet.Unicode, SetLastError=true)]
        static extern uint GetFinalPathNameByHandle(SafeFileHandle h, StringBuilder path, uint length, uint flags);
        [DllImport("advapi32.dll")]
        static extern uint GetSecurityInfo(SafeFileHandle handle, uint type, uint info, IntPtr owner, IntPtr group,
            IntPtr dacl, out IntPtr sacl, out IntPtr descriptor);
        [DllImport("advapi32.dll", SetLastError=true)]
        static extern bool GetAce(IntPtr acl, uint index, out IntPtr ace);
        [DllImport("advapi32.dll")]
        static extern bool IsValidAcl(IntPtr acl);
        [DllImport("advapi32.dll")]
        static extern uint SetSecurityInfo(SafeFileHandle handle, uint type, uint info, IntPtr owner, IntPtr group,
            IntPtr dacl, byte[] sacl);
        [DllImport("kernel32.dll")]
        static extern IntPtr LocalFree(IntPtr memory);

        static SafeFileHandle Open(string path, bool write)
        {
            LocalPaths.CheckDisk(path);
            LocalPaths.CheckComponents(path,false);
            var h = CreateFile(@"\\?\" + path, ReadAttr | ReadControl | (write ? WriteOwner : 0),
                write ? 3u : 7u, Nil, OpenExisting, BackupSemantics | OpenReparsePoint, Nil);
            if (h.IsInvalid) { int e = Marshal.GetLastWin32Error(); h.Dispose(); throw new Win32Exception(e); }
            return h;
        }

        static string PrettySid(string sid)
        {
            switch(sid) {
                case "S-1-16-0": return "Untrusted";
                case LowSid: return "Low";
                case "S-1-16-8192": return "Medium";
                case "S-1-16-8448": return "Medium+";
                case "S-1-16-12288": return "High";
                case "S-1-16-16384": return "System";
                default: return sid;
            }
        }
        static string FlagsText(byte flags) {
            var result = new List<string>();
            if ((flags & 1) != 0) result.Add("文件继承");
            if ((flags & 2) != 0) result.Add("目录继承");
            if ((flags & 4) != 0) result.Add("仅一层");
            if ((flags & 8) != 0) result.Add("仅供继承");
            return result.Count > 0 ? String.Join("、",result) : "仅此对象";
        }
        static bool SimpleFlags(byte flags, bool directory) {
            return flags == 0 || (directory && (flags & ~15) == 0 && (flags & 3) != 0);
        }

        static Entry Read(SafeFileHandle h, string path)
        {
            FileInfoNative f;
            if (!GetFileInformationByHandle(h,out f)) throw new Win32Exception();
            if ((f.Attributes & (uint)FileAttributes.ReparsePoint) != 0)
                throw new ReparseException("跳过符号链接、联接点或其他重解析点。");
            var name = new StringBuilder(Math.Max(512,path.Length+32));
            uint len = GetFinalPathNameByHandle(h,name,(uint)name.Capacity,0);
            if (len == 0) throw new Win32Exception();
            if (len >= name.Capacity || !name.ToString().Equals(@"\\?\"+path,LocalPaths.Compare))
                throw new ReparseException("最终路径不一致，请选择真实路径。");
            var e = new Entry { Path=path, Directory=(f.Attributes & 16) != 0,
                Identity=String.Format("{0:X8}:{1:X8}{2:X8}:{3:X8}{4:X8}", f.Serial,f.IndexHi,f.IndexLo,f.CreatedHi,f.CreatedLo) };
            e.Kind=e.Directory ? "文件夹" : path.EndsWith(".exe", LocalPaths.Compare) ? "应用程序" :
                path.EndsWith(".lnk", LocalPaths.Compare) ? "快捷方式" : "文件";
            string limit = LocalPaths.Restriction(path);
            if (!e.Directory && f.Links != 1) limit="文件存在多个硬链接或链接数未知，仅供查看。";
            if ((f.Attributes & (uint)FileAttributes.System) != 0) limit="系统属性对象仅供查看。";
            if (f.IndexHi == 0 && f.IndexLo == 0) limit="无法核对文件身份，仅供查看。";
            IntPtr acl, sd;
            uint rc=GetSecurityInfo(h,FileObject,LabelInfo,Nil,Nil,Nil,out acl,out sd);
            if (rc!=0) throw new Win32Exception((int)rc);
            try {
                if (acl != Nil) {
                    if (!IsValidAcl(acl)) throw new InvalidDataException("标签记录无效。");
                    e.LabelCount = (ushort)Marshal.ReadInt16(acl,4);
                }
                if (e.LabelCount == 0) {
                    e.Status="无标签";
                    e.Detail="没有完整性标签，Windows 默认按 Medium 处理。";
                }
                for (uint i=0; i<e.LabelCount; ++i) {
                    IntPtr a;
                    if (!GetAce(acl,i,out a)) throw new Win32Exception();
                    int size=(ushort)Marshal.ReadInt16(a,2);
                    if (Marshal.ReadByte(a)!=LabelType || size<16)
                        throw new InvalidDataException("发现不支持的标签结构。");
                    byte flags = Marshal.ReadByte(a,1);
                    int policy = Marshal.ReadInt32(a,4);
                    var bytes=new byte[size-8];
                    Marshal.Copy(IntPtr.Add(a,8),bytes,0,bytes.Length);
                    SecurityIdentifier sid = new SecurityIdentifier(bytes,0);
                    bool low=sid.Value==LowSid, inherited=(flags & Inherited)!=0;
                    e.Low |= low; e.ExplicitLow |= low && !inherited;
                    if (e.LabelCount != 1) continue;
                    e.Flags=flags;
                    e.Status=(inherited ? "继承 " : "显式 ") + PrettySid(sid.Value);
                    e.Detail=FlagsText(flags) + " · " + (policy==1 ? "禁止向上写入" : "策略 0x"+policy.ToString("X"));
                    if (low && inherited) e.Detail+="。请向上查找显式 Low 来源。";
                    if (low && !inherited) {
                        if (!SimpleFlags(flags,e.Directory) || policy!=1 || sid.BinaryLength!=bytes.Length)
                            limit="非标准标签，仅供查看。";
                        e.CanRepair=limit==null;
                        e.Detail+="。"+(limit ?? "仅在确认误标且内容可信时修复。");
                    }
                }
                if (e.LabelCount>1) {
                    e.Status=e.Low ? "混合含 Low" : "混合标签";
                    e.Detail="同一对象有多条记录，仅供查看。";
                }
                if (e.Kind=="快捷方式") e.Detail+=" 仅检查 .lnk 本身。";
                return e;
            } finally { if (sd!=Nil) LocalFree(sd); }
        }

        public static Entry Inspect(string path)
        {
            try {
                path=LocalPaths.Normalize(path);
                using(var h=Open(path,false)) return Read(h,path);
            } catch (ReparseException ex) {
                return new Entry { Path=path, Kind="链接", Status="已跳过", Reparse=true, Detail=ex.Message };
            } catch(Exception ex) {
                return new Entry { Path=path ?? "", Kind="未知", Status="读取失败", Failed=true, Detail=ex.Message };
            }
        }

        // Construct only an empty ACL or the single supported mandatory label ACE.
        static byte[] MakeLabel(byte? flags)
        {
            if (!flags.HasValue) return new byte[]{2,0,8,0,0,0,0,0};
            byte[] acl = new byte[]{2,0,28,0,1,0,0,0,LabelType,flags.Value,20,0,1,0,0,0,
                1,1,0,0,0,0,0,16,0,16,0,0};
            return acl;
        }

        static void WriteLabel(SafeFileHandle h, byte? flags)
        {
            uint rc = SetSecurityInfo(h,FileObject,LabelInfo,Nil,Nil,Nil,MakeLabel(flags));
            if (rc!=0) throw new Win32Exception((int)rc);
        }
    }
}
