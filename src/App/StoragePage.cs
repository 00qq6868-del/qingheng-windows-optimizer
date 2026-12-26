using System;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using static WinOpt.Ui;

namespace WinOpt
{
    internal sealed class Confirmation : Window
    {
        public string Entered { get; private set; }
        public Confirmation(Window parent, string heading, string prompt, string details, string accept, string phrase)
        {
            Owner=parent;
            Title="轻衡  ·  复核单个文件";
            WindowStartupLocation=WindowStartupLocation.CenterOwner;
            ResizeMode=ResizeMode.NoResize;
            Width=510; SizeToContent=SizeToContent.Height;
            MaxHeight=Math.Min(640,SystemParameters.WorkArea.Height-12);
            Background=Brush(White); FontFamily=Face; FontSize=14;
            var input=new TextBox { MaxLength=40 }.Identify("Challenge","输入删除确认文字");
            var ok=Btn("Accept",accept,()=> { Entered=input.Text;DialogResult=true; },true,null,phrase!=null);
            var cancel=Btn("Cancel","取消",()=>DialogResult=false);
            cancel.IsCancel=true;
            var panel=Col(Head(heading), Notice(prompt,true).Space(0,14),
                Txt(details,14).Space(0,15,0,15));
            if (phrase!=null)
            {
                panel.Add(Txt("确认已另存备份后，请逐字输入下方文字。",13,Red,true),
                    Txt(phrase,18,Red,true).Space(0,5,0,7),input.Space(0,0,0,16));
                ok.IsEnabled=false;
                input.TextChanged += delegate { ok.IsEnabled=input.Text==phrase; };
            }
            var actions=Row(cancel,ok.Space(10));
            actions.HorizontalAlignment=HorizontalAlignment.Right;
            panel.Add(actions);
            Content=new ScrollViewer { VerticalScrollBarVisibility=ScrollBarVisibility.Auto,Content=panel.Space(23,19,23,23) };
            Loaded += delegate { Keyboard.Focus(cancel); };
        }
    }

    internal sealed partial class Shell
    {
        private readonly int[] ages={14,30,60,90};
        private ComboBox age;
        private Button preview, isolate, reload, restore, purge;
        private TextBlock previewInfo, heldInfo, chosenFile, chosenHeld;
        private DataGrid candidates, held;
        private bool readingFiles;
        private TempVault vault;
        private readonly StackPanel fileBanner=Col(), vaultBanner=Col();
        private sealed class FileRow
        {
            public string Name { get; set; }
            public string Size { get; set; }
            public string Written { get; set; }
            public string Info { get; set; }
            public Candidate Choice { get; set; }
            public Held Item { get; set; }
        }

        partial void InitStorage()
        {
            age=Choice("Age","最短保留时间",1,"14 天","30 天","60 天","90 天");
            preview=Btn("Preview","只读预览",()=>ScanFiles(false),true,"\uE721");
            isolate=Btn("Isolate","复核并隔离",()=>HandleFile(0),true);
            reload=Btn("Inventory","读取隔离区",()=>ScanFiles(true),true,"\uE72C");
            restore=Btn("Restore","复核并恢复",()=>HandleFile(1),true);
            purge=Btn("Purge","永久删除…",()=>HandleFile(2));
            purge.Foreground=Brush(Red);
            previewInfo=Sub("尚未预览。扫描不会读取文件内容或创建隔离区。");
            heldInfo=Sub("尚未读取。程序不会自动清空隔离区。");
            chosenFile=Sub("未选中文件");
            chosenHeld=Sub("未选中文件");
            candidates=Table("CandidateList","可隔离的文件",277,"文件名","Name","-3","大小","Size","108",
                "最后写入","Written","157","入选原因","Info","-2");
            held=Table("HeldList","隔离条目",265,"原文件名","Name","-3","大小","Size","104",
                "隔离时间","Written","157","最早可删除","Info","157");
            candidates.Visibility=held.Visibility=Visibility.Collapsed;
            candidates.SelectionChanged += delegate { UpdateSelection(); };
            held.SelectionChanged += delegate { UpdateSelection(); };
            age.SelectionChanged += delegate {
                candidates.Fill(null);previewInfo.Text="保留时间已更改，请重新预览。";fileBanner.Children.Clear();UpdateSelection();
            };
            var criteria=Box(Col(Sides(Head("过期的 .tmp 文件"),Row(Sub("保留至少").Space(0,0,10),age,preview.Space(10))),
                Txt(@"%LOCALAPPDATA%\Temp",14,Accent,true).Space(0,8),
                Sub("创建和最后写入均达到指定天数，单个不超过 128 MiB。跳过目录、链接、特殊属性和无法核实的文件。").Space(0,5)));
            var list=Box(Col(Head("候选文件"),previewInfo.Space(0,6,0,10),candidates,
                Sides(chosenFile.Space(0,0,14),isolate).Space(0,15)));
            pages[4].Add(criteria,fileBanner,list.Space(0,14),Notice("隔离会移走原文件，可能影响仍需它的应用。先关闭相关程序并另存重要文件。隔离不释放磁盘空间，可在「隔离与恢复」中撤销。",true).Space(0,14));
            var rules=Box(Col(Sides(Head("本账户的隔离区"),reload),
                Txt(@"%LOCALAPPDATA%\" + TempVault.VaultName,14,Accent,true).Space(0,8),
                Sub("仅处理本工具留下的完整记录。恢复到原临时目录，遇到同名文件立即停止。隔离文件仍占用磁盘。").Space(0,6)));
            var entries=Box(Col(Head("可核对的条目"),heldInfo.Space(0,6,0,10),held,
                Sides(chosenHeld.Space(0,0,12),Row(purge.Space(0,0,9),restore)).Space(0,14)));
            pages[5].Add(rules,vaultBanner,entries.Space(0,14),
                Notice("从隔离和记录创建都满 7 天起，才允许逐个永久删除。删除会绕过回收站，无法由本工具撤销。若仍需该文件，请先恢复并另存备份。",true).Space(0,14));
            UpdateSelection();
        }
        private void UpdateSelection()
        {
            bool ready=!changing && !readingFiles && stop==null;
            preview.IsEnabled=reload.IsEnabled=age.IsEnabled=candidates.IsEnabled=held.IsEnabled=ready;
            var a=candidates.SelectedItem as FileRow;
            var b=held.SelectedItem as FileRow;
            isolate.IsEnabled=ready && a!=null;
            restore.IsEnabled=ready && b!=null;
            purge.IsEnabled=restore.IsEnabled && b.Item.Earliest<=DateTime.UtcNow;
            chosenFile.Text=a==null?"未选中文件":"选中  "+a.Name+"   ·   "+a.Size;
            chosenHeld.Text=b==null?"未选中文件":"选中  "+b.Name+"   ·   "+(purge.IsEnabled?"请优先恢复":"处于保护期");
        }
        private void ShowResult(bool inventory, string text, bool caution)
        {
            var holder=inventory?vaultBanner:fileBanner;
            holder.Children.Clear();
            holder.Add(Notice(text,caution).Space(0,14));
        }
        private async void ScanFiles(bool inventory)
        {
            if (readingFiles || changing || stop!=null) return;
            readingFiles=true;
            int days=ages[Math.Max(age.SelectedIndex,0)];
            var grid=inventory?held:candidates;
            var summary=inventory?heldInfo:previewInfo;
            (inventory?vaultBanner:fileBanner).Children.Clear();
            grid.Fill(null);
            UpdateSelection();
            summary.Text="正在核对路径与文件标识…";
            try
            {
                if (vault==null) vault=getVault();
                if (inventory)
                {
                    var data=await Task.Run(vault.Inventory);
                    if (closing) return;
                    grid.Fill(data.Rows.Select(x=>new FileRow { Name=x.Name,Size=Size(x.File.Size),Written=Date(x.At),
                        Info=Date(x.Earliest),Item=x }).ToArray());
                    summary.Text=data.Rows.Count+" 个条目   ·   逻辑大小 "+Size(data.Rows.Sum(x=>x.File.Size))+
                        (data.Limited?"   ·   本次仅展示部分条目":"");
                    if (data.Excluded>0) ShowResult(true,"有 "+data.Excluded+" 个文件或记录无法成对核实。未改动这些条目，原件是否存在需另行检查。请参考异常恢复步骤。",true);
                }
                else
                {
                    var data=await Task.Run(()=>vault.Scan(days));
                    if (closing) return;
                    grid.Fill(data.Rows.Select(x=>new FileRow { Name=x.Name,Size=Size(x.File.Size),Written=Date(x.File.LastWrite),
                        Info="两项时间 ≥ "+days+" 天",Choice=x }).ToArray());
                    summary.Text="检查 "+data.Seen+" 项   ·   排除 "+data.Excluded+" 项   ·   候选 "+data.Rows.Count+
                        " 项   ·   逻辑大小 "+Size(data.Rows.Sum(x=>x.File.Size));
                    if (data.Limited) ShowResult(false,"本次最多检查 4096 个条目，列出 500 个候选。结果仅涵盖已检查的部分。",false);
                    else if (data.Rows.Count==0) ShowResult(false,"没有符合条件的文件，无需处理。",false);
                }
                Feedback("读取完毕，未选中任何文件。");
            }
            catch(Exception e)
            {
                summary.Text="未能完成读取。";
                ShowResult(inventory,Reason(e),true);
            }
            finally { readingFiles=false;UpdateSelection(); }
        }

        // 0 = isolate, 1 = restore, 2 = permanently remove one verified expired payload.
        private async void HandleFile(int action)
        {
            if (changing || readingFiles || stop!=null || vault==null) return;
            bool inventory=action!=0;
            var row=(inventory?held:candidates).SelectedItem as FileRow;
            if(row==null) return;
            string source=Path.Combine(vault.Source,row.Name);
            string detail="原位置\n"+source+"\n\n大小  "+row.Size+"   ·   "+(inventory?"隔离时间":"最后写入")+"  "+row.Written;
            if (!inventory) detail+="\n\n目标隔离区\n"+vault.Store;
            else detail+="\n\n隔离编号  "+row.Item.Token;
            string[] heading={"隔离这个临时文件？","恢复到原位置？","永久删除这个隔离文件？"};
            string[] prompt={"文件会离开原路径，可能影响正在使用它的应用。请先另存备份。可从隔离区恢复，不会释放空间。",
                "将核对文件标识和内容摘要。若原位置已存在同名文件，不会覆盖。",
                "此操作永久移除隔离原件，不经过回收站。无法撤销，随后将尝试移除对应记录。"};
            string[] accept={"仅隔离此文件","仅恢复此文件","确认永久删除"};
            var dialog=new Confirmation(this,heading[action],prompt[action],detail,accept[action],action==2?TempVault.Challenge(row.Item):null);
            if (dialog.ShowDialog()!=true) { Feedback("已取消，文件未改动。");return; }
            string challenge=dialog.Entered;
            changing=true;
            UpdateSelection();
            Feedback("正在核对并处理单个文件，请稍候。");
            try
            {
                string token="";
                bool clean=await Task.Run(()=>{
                    if(action==0) { token=vault.Isolate(row.Choice).Token; return true; }
                    if(action==1) return vault.Restore(row.Item);
                    return vault.Purge(row.Item,challenge);
                });
                string result=action==0?"已隔离一个文件，编号 "+token+"。未释放空间，可到「隔离与恢复」核对。":
                    action==1?"文件已恢复到原位置。":"已永久删除一个隔离文件，逻辑大小 "+row.Size+"。实际可用空间以磁盘读数为准。";
                if(!clean) result+=" 原件操作已完成，仍有一份记录未能移除。";
                ShowResult(inventory,result,!clean);
                Feedback(result,!clean);
            }
            catch(Exception ex)
            {
                ShowResult(inventory,"操作未能确认完成。"+Reason(ex)+" 请重新读取两处状态，不要覆盖原件。",true);
                Feedback("操作已停止，请核对文件状态。",true);
            }
            finally
            {
                candidates.Fill(null);held.Fill(null);
                previewInfo.Text=heldInfo.Text="状态已变化，请重新读取。";
                changing=false;
                UpdateSelection();
            }
        }
    }
}
