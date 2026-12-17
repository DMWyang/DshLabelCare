using System;
using System.IO;
using System.Text;
using System.Security.Cryptography;
using System.Linq;

namespace DshLabels
{
    internal static partial class LabelStore
    {
#if TEST
        public static readonly string BackupDir = Path.GetFullPath(@"checks\Backups");
#else
        public static readonly string BackupDir = Path.Combine(LocalPaths.Local, @"DshLabelCare\Backups");
#endif
        static readonly byte[] entropy = Encoding.ASCII.GetBytes("DshLabelCare.SingleLow.v1");

        static void VerifyWritable(string path) {
            string reason=LocalPaths.Restriction(path);
            if (reason!=null) throw new IOException(reason);
            LocalPaths.CheckComponents(path,true);
        }

        static void VerifySame(Entry a, Entry b)
        {
            if (a.Identity!=b.Identity || a.Directory!=b.Directory || a.Path!=b.Path)
                throw new IOException("路径或文件身份已变化，请重新检查。");
        }

        static void VerifyLow(Entry a, Entry b)
        {
            VerifySame(a,b);
            if (!a.CanRepair || !b.CanRepair || a.Flags!=b.Flags || b.LabelCount!=1 || !b.ExplicitLow)
                throw new IOException("当前不是可处理的单一显式 Low，或标签已变化。");
        }

        static string Save(Entry e)
        {
            LocalPaths.CheckDisk(BackupDir);
            string parent=Path.GetDirectoryName(BackupDir);
            LocalPaths.CheckComponents(Path.GetDirectoryName(parent),true);
            Directory.CreateDirectory(parent);
            LocalPaths.CheckComponents(parent,true);
            Directory.CreateDirectory(BackupDir);
            LocalPaths.CheckComponents(BackupDir,true);
            string file=Path.Combine(BackupDir,DateTime.Now.ToString("yyyyMMdd-HHmmss-fff")+"-"+Guid.NewGuid().ToString("N").Substring(0,10)+".dlb");
            byte[] data;
            using(var stream=new MemoryStream())
            using(var writer=new BinaryWriter(stream,Encoding.UTF8)) {
                writer.Write("DshLabelCare.v1");
                writer.Write(e.Path);
                writer.Write(e.Identity);
                writer.Write(e.Directory);
                writer.Write(e.Flags);
                writer.Write(MakeLabel(e.Flags));
                writer.Flush();
                data=ProtectedData.Protect(stream.ToArray(),entropy,DataProtectionScope.CurrentUser);
            }
            using(var dest=new FileStream(file,FileMode.CreateNew,FileAccess.Write,FileShare.None)) {
                dest.Write(data,0,data.Length);
                dest.Flush(true);
            }
            VerifyLow(e,Load(file));
            return file;
        }

        public static Entry Load(string file)
        {
            file=LocalPaths.Normalize(file);
            if (!String.Equals(Path.GetDirectoryName(file),BackupDir,LocalPaths.Compare) ||
                !file.EndsWith(".dlb",LocalPaths.Compare)) throw new IOException("请选择本工具备份目录里的 .dlb 文件。");
            LocalPaths.CheckDisk(file);
            LocalPaths.CheckComponents(file,true);
            byte[] data;
            using(var input=new BinaryReader(new FileStream(file,FileMode.Open,FileAccess.Read,FileShare.Read))) {
                if (input.BaseStream.Length>65536 || input.BaseStream.Length<32) throw new InvalidDataException("备份长度无效。");
                data=ProtectedData.Unprotect(input.ReadBytes((int)input.BaseStream.Length),entropy,DataProtectionScope.CurrentUser);
            }
            using(var source=new MemoryStream(data))
            using(var reader=new BinaryReader(source,new UTF8Encoding(false,true))) {
                if(reader.ReadString()!="DshLabelCare.v1") throw new InvalidDataException("备份格式不兼容。");
                var e=new Entry {Path=LocalPaths.Normalize(reader.ReadString()),Identity=reader.ReadString(),
                    Directory=reader.ReadBoolean(),Flags=reader.ReadByte(),CanRepair=true,Low=true,ExplicitLow=true,LabelCount=1};
                if (!SimpleFlags(e.Flags,e.Directory) || !MakeLabel(e.Flags).SequenceEqual(reader.ReadBytes(28)) ||
                    source.Position!=source.Length) throw new InvalidDataException("备份内容不符合单一显式 Low 的限制。");
                e.Detail=FlagsText(e.Flags);
                return e;
            }
        }

        public static string Repair(Entry original)
        {
            if (original==null || !original.CanRepair) throw new IOException("此对象仅供查看。");
            string path=LocalPaths.Normalize(original.Path);
            VerifyWritable(path);
            using (var h=Open(path,true)) {
                Entry current=Read(h,path);
                VerifyLow(original,current);
                string backup=Save(current);
                try {
                    VerifyLow(current,Read(h,path));
                    WriteLabel(h,null);
                    Entry after=Read(h,path);
                    VerifySame(current,after);
                    if(after.LabelCount!=0) throw new IOException("复查发现仍存在标签，可能受上级继承影响。");
                    return backup;
                } catch(Exception ex) {
                    throw new IOException(ex.Message + "\n请重新检查目标。已保存原标签备份\n"+backup,ex);
                }
            }
        }

        public static void Restore(string file) { Restore(file,Load(file)); }
        public static void Restore(string file, Entry approved)
        {
            Entry original=Load(file);
            VerifyLow(approved,original);
            string path=original.Path;
            VerifyWritable(path);
            using (var h=Open(path,true)) {
                var current=Read(h,path);
                VerifySame(original,current);
                if (current.LabelCount!=0) throw new IOException("当前对象已带标签，停止恢复。");
                FileInfoNative f;
                if (!GetFileInformationByHandle(h,out f)) throw new System.ComponentModel.Win32Exception();
                if ((!current.Directory && f.Links!=1) || (f.Attributes & (uint)FileAttributes.System)!=0 ||
                    (f.IndexHi==0 && f.IndexLo==0)) throw new IOException("不支持多硬链接文件、系统对象或身份未知的对象。");
                WriteLabel(h,original.Flags);
                VerifyLow(original,Read(h,path));
            }
        }
    }
}
