using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Markup;
using System.Windows.Media;
using System.Windows.Threading;
using Microsoft.Win32;
using Forms = System.Windows.Forms;

[assembly: AssemblyTitle("DSH 工作区标签检查与修复")]
[assembly: AssemblyDescription("本地 Windows 完整性标签查看、备份及修复工具")]
[assembly: AssemblyVersion("1.0.0.0")]
[assembly: AssemblyFileVersion("1.0.0.0")]

namespace DshLabels
{
    internal sealed class Controller
    {
        internal Window Win;
        internal Report Latest;
        DataGrid grid;
        CancellationTokenSource stop;
        readonly DispatcherTimer timer=new DispatcherTimer();
        readonly Stopwatch watch=new Stopwatch();
        string[] paths=new string[0];
        string notice="";
        bool busy, writing, lastDeep;
        ScanProgress progress;
        Entry Selection {get { return grid.SelectedItem as Entry; }}
        T Find<T>(string name) where T:class { return (T)Win.FindName(name); }
        Button Btn(string name) { return Find<Button>(name); }
        TextBlock Txt(string name) { return Find<TextBlock>(name); }
        static Visibility Show(bool on) { return on ? Visibility.Visible : Visibility.Collapsed; }
        void Info(string title,string text) { MessageBox.Show(Win,text,title,MessageBoxButton.OK,MessageBoxImage.Information); }
        void Error(string text) { MessageBox.Show(Win,text,"操作未完成",MessageBoxButton.OK,MessageBoxImage.Warning); }

        public Controller(string[] args)
        {
            Application.Current.Resources["PathText"]=new PathText();
            using (Stream stream=Assembly.GetExecutingAssembly().GetManifestResourceStream("Main.xaml"))
                Win=(Window)XamlReader.Load(stream);
            var area=SystemParameters.WorkArea;
            Win.MinWidth=Math.Min(area.Width,Win.MinWidth);
            Win.MinHeight=Math.Min(area.Height,Win.MinHeight);
            Win.Width=Math.Min(Win.Width,area.Width);
            Win.Height=Math.Min(Win.Height,area.Height);
            grid=Find<DataGrid>("Results");
            grid.SelectionChanged+=delegate { SelectionChanged(); };
            grid.MouseDoubleClick+=delegate(object s,MouseButtonEventArgs ev) {
                if (Selection!=null && ItemsControl.ContainerFromElement(grid,ev.OriginalSource as DependencyObject) is DataGridRow)
                    Info("标签详情",Selection.Path+"\n\n"+Selection.Status+"   ·   "+Selection.Kind+"\n"+Selection.Detail);
            };
            Btn("Help").Click+=delegate { Help(); };
            Btn("Files").Click+=delegate { PickFiles(); };
            Btn("Folder").Click+=delegate { PickFolder(); };
            Btn("Defaults").Click+=delegate { Defaults(); };
            Btn("Quick").Click+=delegate { Scan(false); };
            Btn("Deep").Click+=delegate { Scan(true); };
            Btn("Cancel").Click+=delegate { Cancel(); };
            Btn("Fix").Click+=delegate { if (Selection!=null && Selection.CanRepair) Change(Selection,null); };
            Btn("Restore").Click+=delegate { Restore(); };
            Btn("Copy").Click+=delegate {
                try { if(Selection!=null) { Clipboard.SetText(Selection.Path); Txt("Foot").Text="路径已复制。"; } }
                catch(Exception ex) { Error(ex.Message); }
            };
            Btn("Export").Click+=delegate { Export(); };
            Win.PreviewDragOver+=delegate(object s,DragEventArgs ev) {
                ev.Effects=(!busy && ev.Data.GetDataPresent(DataFormats.FileDrop)) ? DragDropEffects.Copy : DragDropEffects.None;
                ev.Handled=true;
            };
            Win.PreviewDrop+=delegate(object s,DragEventArgs ev) {
                ev.Handled=true;
                if(!busy && ev.Data.GetDataPresent(DataFormats.FileDrop)) SetTargets((string[])ev.Data.GetData(DataFormats.FileDrop),false,"",false);
            };
            Win.PreviewKeyDown+=delegate(object s,KeyEventArgs ev) {
                if(ev.Key==Key.F5 && !busy) { Scan(lastDeep); ev.Handled=true; }
                if(ev.Key==Key.Escape && busy) { Cancel(); ev.Handled=true; }
            };
            Win.Closing+=delegate(object s,System.ComponentModel.CancelEventArgs ev) {
                if(writing) { ev.Cancel=true; Txt("Foot").Text="正在写入并复查标签，完成后可以关闭。"; }
                else Cancel();
            };
            timer.Interval=TimeSpan.FromMilliseconds(200);
            timer.Tick+=delegate { Heartbeat(); };
            Win.Loaded+=delegate {
                if (args.Length>0) SetTargets(args,false,"",false);
                else Defaults();
            };
        }

        void Help()
        {
            Info("使用帮助  ·  DSH 工作区标签检查 1.0",
                "快速检查只查看目标和上级路径。深度检查会继续遍历子目录、文件和应用程序。按 F5 重查，Esc 取消检查。\n\n"+
                "拖入程序实际的 .exe 可定位其标签来源。.lnk 只检查快捷方式本身。默认工作区来自当前账户的 DSH 配置，“重载工作区”可重新读取。\n\n"+
                "无标签通常按 Medium 处理。继承 Low 请向上查找显式 Low。上级超出检查范围时，请单独选择相应目录。标签不能证明谁写入了它。\n\n"+
                "请先关闭相关任务，确认文件可信且确属误标，再选中可处理的显式 Low。每次只移除一个来源，操作前会备份。修复后请重新启动受影响的软件。\n\n"+
                "恢复备份会重新写入 Low。只允许同一账户、同一路径、身份未变且当前没有标签的对象。备份不含文件内容。\n\n"+LabelStore.BackupDir);
        }
        void PickFiles() {
            var dlg=new OpenFileDialog {Title="选择文件或应用程序",Filter="全部文件|*.*|应用程序|*.exe",Multiselect=true,
                DereferenceLinks=false,CheckFileExists=true};
            if(dlg.ShowDialog(Win)==true) SetTargets(dlg.FileNames,false,"",false);
        }
        sealed class Owner : Forms.IWin32Window {
            public IntPtr Handle {get;set;}
        }
        void PickFolder() {
            using(var dlg=new Forms.FolderBrowserDialog { Description="选择要检查的文件夹",ShowNewFolderButton=false }) {
                if(dlg.ShowDialog(new Owner { Handle=new System.Windows.Interop.WindowInteropHelper(Win).Handle })==Forms.DialogResult.OK)
                    SetTargets(new[]{dlg.SelectedPath},false,"",false);
            }
        }
        void Defaults() {
            string hint;
            string[] all=LocalPaths.Defaults(out hint);
            SetTargets(all,true,hint,false);
        }
        void SetTargets(string[] input,bool defaults,string hint,bool deep) {
            if(busy || input==null) return;
            paths=input.Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
            notice=hint;
            if (paths.Any(x=>x.EndsWith(".lnk",LocalPaths.Compare)))
                notice+=" 仅检查 .lnk 本身，请选择实际的 .exe 检查程序。";
            Txt("Notice").Text=notice; Txt("Notice").Visibility=Show(notice.Length>0);
            Txt("Scope").Text=(defaults ? "DSH 工作区" : "自选目标")+"  ·  "+paths.Length+" 个";
            Find<ListBox>("Paths").ItemsSource=paths;
            if(paths.Length>0) Scan(deep);
            else {
                grid.ItemsSource=null; Latest=null;
                Header("等待选择目标","#526B8A");
                Txt("Stats").Text="可直接拖入文件或文件夹。"; Txt("Caption").Text="";
                Txt("Foot").Text="只读检查，不更改 DSH 设置。";
                Controls();
            }
        }
        void Header(string text,string color) {
            var brush=(SolidColorBrush)new BrushConverter().ConvertFromString(color);
            Txt("Summary").Text=text; Txt("Summary").Foreground=brush;
            Find<System.Windows.Shapes.Ellipse>("Dot").Fill=brush;
        }
        void Controls() {
            foreach(string id in new[]{"Restore","Defaults","Files","Folder"}) Btn(id).IsEnabled=!busy;
            Btn("Quick").IsEnabled=Btn("Deep").IsEnabled=!busy && paths.Length>0;
            Btn("Cancel").Visibility=Show(busy && !writing);
            Btn("Cancel").IsEnabled=stop!=null && !stop.IsCancellationRequested;
            Btn("Export").IsEnabled=!busy && Latest!=null;
            grid.IsEnabled=!busy;
            SelectionChanged();
        }
        void SelectionChanged() {
            Entry e=Selection;
            Btn("Copy").IsEnabled=!busy && e!=null;
            Btn("Fix").Visibility=Show(!busy && e!=null && e.CanRepair && Latest!=null && !Latest.Result.Cancelled);
            Txt("Detail").Text=e!=null ? e.Detail : busy ? "请稍候…" : "选择一行查看标签详情。";
            Txt("Detail").ToolTip=Txt("Detail").Text;
        }
        void Heartbeat() {
            var elapsed=watch.Elapsed;
            string t=String.Format("{0:00}:{1:00}",(int)elapsed.TotalMinutes,elapsed.Seconds);
            if (writing) { Txt("Stats").Text="正在更新标签并复查，请等待 Windows 完成。  "+t; return; }
            var p=progress;
            Txt("Stats").Text=p==null ? "正在读取标签   ·   "+t :
                String.Format("已检查 {0:N0} 项   ·   Low {1:N0}   ·   {2}",p.Count,p.Low,t);
            if(p!=null) { Txt("Foot").Text=p.Path; Txt("Foot").ToolTip=p.Path; }
        }
        void Cancel() {
            if(stop!=null && !writing) {
                stop.Cancel(); Btn("Cancel").IsEnabled=false;
                Header("正在取消检查","#8A5812");
            }
        }
        internal async void Scan(bool deep)
        {
            if(busy || paths.Length==0) return;
            if (deep && paths.Any(x=>x.TrimEnd('\\','/').Length==2)) {
                Error("不遍历整块磁盘，请选择具体的工作目录。"); return;
            }
            lastDeep=deep; busy=true; Latest=null; progress=null;
            grid.ItemsSource=null; stop=new CancellationTokenSource(); var source=stop;
            var p=new Progress<ScanProgress>(x=>{ if (stop==source) progress=x; });
            var callback=(IProgress<ScanProgress>)p;
            watch.Restart(); timer.Start(); Controls();
            Header(deep ? "正在深度检查" : "正在快速检查","#285982");
            Txt("Caption").Text="检查期间可按 Esc 取消。";
            Txt("Foot").Text="只读检查中…"; Heartbeat();
            try {
                var result=await Task.Run(()=>Scanner.Run(paths,deep,source.Token,callback.Report));
                Latest=new Report(paths,deep,result,notice);
                grid.ItemsSource=Latest.Rows;
                if(Latest.Rows.Count>0) grid.SelectedIndex=0;
                Header(Latest.Headline,Latest.Incomplete || result.Low>0 ? "#9B520B" : "#087366");
                Txt("Stats").Text=Latest.Totals; Txt("Stats").ToolTip=Latest.Totals;
                Txt("Caption").Text=Latest.Caption; Txt("Caption").ToolTip=Latest.Caption;
                Txt("Foot").Text=result.Low>0 ? "Low 不一定是误标。请先确认来源与文件可信性。" :
                    Latest.Time.ToString("HH:mm:ss")+"   ·   只读检查，统计包含上级路径。";
                Txt("Foot").ToolTip=Txt("Foot").Text;
            } catch(Exception ex) {
                Header("检查未完成","#B24527"); Txt("Stats").Text=ex.Message; Txt("Caption").Text="";
                Txt("Foot").Text="请核实路径后重试。";
            } finally {
                busy=false; stop=null; source.Dispose(); timer.Stop(); Controls();
            }
        }

        void Export() {
            if(Latest==null || busy) return;
            var dialog=new SaveFileDialog {FileName="DSH标签检查_"+Latest.Time.ToString("yyyyMMdd_HHmmss")+".txt",
                Title="导出当前只读检查报告",Filter="文本报告|*.txt",AddExtension=true,DefaultExt=".txt",OverwritePrompt=true};
            if(dialog.ShowDialog(Win)!=true) return;
            try {
                File.WriteAllText(dialog.FileName,Latest.Text(),new UTF8Encoding(true));
                Txt("Foot").Text="已导出报告   "+dialog.FileName;
            } catch(Exception ex) {Error(ex.Message);}
        }
        void Restore() {
            if(busy) return;
            if(!Directory.Exists(LabelStore.BackupDir)) { Info("恢复备份","此账户尚未创建过标签备份。");return; }
            var dlg=new OpenFileDialog { Title="选择备份，下一步核对恢复目标",InitialDirectory=LabelStore.BackupDir,
                Filter="本机加密标签备份|*.dlb",Multiselect=false,DereferenceLinks=false };
            if(dlg.ShowDialog(Win)!=true) return;
            try {Change(LabelStore.Load(dlg.FileName),dlg.FileName);}
            catch(Exception ex) {Error("无法读取备份。\n"+ex.Message);}
        }
        async void Change(Entry e,string file) {
            if (busy) return;
            bool restore=file!=null;
            string action=restore ? "恢复备份" : "修复所选项";
            string msg=(restore ? "将重新写入显式 Low。低完整性进程可能重新获得写入机会。" :
                "将先备份，再移除此对象的显式 Low。请先停止相关任务，只处理来源可信、已确认误标的对象。")+
                "\n\n"+e.Path+"\n\n"+e.Detail+
                (e.Directory ? "\n\nWindows 可能同时更新继承标签的子项，包括新建文件和有其他硬链接的文件。备份只保存所选对象的标签。" : "")+
                (restore ? "\n\n备份文件\n"+Path.GetFileName(file) : "\n\n移除后，程序下次运行时可能获得更高权限，沙箱也可能无法继续写入。")+
                "\n\n确定继续吗？";
            if(MessageBox.Show(Win,msg,action,MessageBoxButton.YesNo,MessageBoxImage.Warning,MessageBoxResult.No)!=MessageBoxResult.Yes) return;
            busy=writing=true; watch.Restart(); timer.Start(); Controls();
            Header("正在"+action,"#9B520B"); Txt("Foot").Text=e.Path; Heartbeat();
            bool success=false;
            try {
                string backup=await Task.Run(delegate {
                    if(restore) { LabelStore.Restore(file,e); return file; }
                    return LabelStore.Repair(e);
                });
                success=true;
                Info("已复查所选对象",(restore ? "已恢复显式 Low。" : "已移除显式 Low。")+
                    "\n\n"+e.Path+"\n\n备份文件\n"+backup+
                    (e.Directory ? "\n\n关闭此提示后将深度复查该目录。" : "\n\n如有相关应用程序，请重新启动。"));
            } catch(Exception ex) {
                Error(ex.Message+"\n\n请关闭相关任务并重新检查。如提示拒绝访问，可核实权限后手动以管理员身份运行。");
            } finally {
                busy=writing=false; timer.Stop(); Controls();
                if(success) SetTargets(new[]{e.Path},false,"",e.Directory);
                else Scan(lastDeep);
            }
        }
    }

    internal static class Program
    {
        [STAThread] public static int Main(string[] args)
        {
            try {
                var app=new Application();
                var controller=new Controller(args);
                return app.Run(controller.Win);
            } catch(Exception ex) {
                MessageBox.Show(ex.GetBaseException().Message,"DSH 标签检查启动失败",MessageBoxButton.OK,MessageBoxImage.Error);
                return 1;
            }
        }
    }
}
