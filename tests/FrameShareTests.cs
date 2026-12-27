#if TESTING
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;

namespace WinOpt
{
    internal static class FrameShareTests
    {
        private const string Header="ProcessID,SwapChainAddress,DisplayedTime\n";

        private static string Render(string csv)
        {
            FrameReport frames;
            using(var input=new MemoryStream(Encoding.UTF8.GetBytes(csv))) frames=FrameReader.Read(input);
            return Report.Compose(null,null,null,frames,false,new List<double>(),new List<double>());
        }
        private static string Cell(string report,int number,string field)
        {
            string[] lines=report.Split(new[]{'\r','\n'},StringSplitOptions.RemoveEmptyEntries);
            string header=lines.FirstOrDefault(x=>x.StartsWith("序号\t"));
            if(header==null) return null;
            int at=Array.IndexOf(header.Split('\t'),field);
            var row=lines.FirstOrDefault(x=>x.StartsWith(number+"\t"));
            if(row==null || at<0) return null;
            var cols=row.Split('\t');
            return at<cols.Length?cols[at]:null;
        }

        public static void Run(Action<bool,string> check)
        {
            var two=Render(Header+"1,1,10\n2,1,30\n1,1,NA\n2,1,30\n1,1,10\n1,1,80\n2,1,60\n");
            check(Cell(two,1,">50")=="1" && Cell(two,2,">50")=="1" &&
                Cell(two,1,">50时长占比")=="80.00%" && Cell(two,2,">50时长占比")=="50.00%",
                "相同长间隔条数和有效数，按各组有效时长求占比分别为 80% 和 50%");
            check(Cell(two,1,"峰值首现记录")=="6" && Cell(two,2,"峰值首现记录")=="7",
                "交错分组按全表非空数据记录编号，排除行保留原始次序");
            var edge=Render(Header+"1,1,33.33\n1,1,50\n1,1,16.67\n");
            check(Cell(edge,1,">33.33时长占比")=="50.00%" && Cell(edge,1,">50时长占比")=="0.00%" &&
                Cell(edge,1,"峰值首现记录")=="2","等于 33.33 或 50 毫秒不计入相应的时长分子");
            var missing=Render(Header+"1,1,NA\n1,1,0\n1,1,NaN\n");
            check(Cell(missing,1,">33.33时长占比")=="—" && Cell(missing,1,">50时长占比")=="—" &&
                Cell(missing,1,"峰值首现记录")=="—","整组无有效值时不虚报零占比、首行峰值或除以零");
            var flags=Render("Application,ProcessID,SwapChainAddress,Dropped,DisplayedTime,MsBetweenPresents\r\n"+
                "\r\ninvalid\r\nprivate,1,1,1,1000,80\r\nprivate,1,1,0,NA,900\r\n"+
                "\"private\r\nname\",1,1,0,60,11\r\nmarker,1,1,0,60,11\r\nprivate,1,1,0,30,11\r\n");
            check(Cell(flags,1,"峰值首现记录")=="4" && Cell(flags,1,">50时长占比")=="80.00%" &&
                !flags.Contains("private") && !flags.Contains("marker"),
                "忽略空行，引号内换行不拆记录，相同峰值取首次，排除丢弃和缺测且不泄露名称");
            var submitted=Render("ProcessID,SwapChainAddress,MsBetweenPresents,Dropped\n1,1,80,1\n1,1,20,0\n");
            check(Cell(submitted,1,">50时长占比")=="80.00%" && submitted.Contains("提交间隔") &&
                submitted.Contains("有效间隔") && submitted.Contains("不能"),
                "提交间隔按原列计算，明确时间分母和显示解释限制");
            var tiny=Render(Header+"1,1,600000\n1,1,0.001\n2,1,600000\n");
            check(Cell(tiny,1,">50时长占比")==">99.99%" && Cell(tiny,2,">50时长占比")=="100.00%",
                "极端长短组合不因四舍五入把非全部写成全部");
            var sample=Report.Compose(null,null,null,Shell.ParseCsv(null),true,new List<double>(),new List<double>());
            check(Cell(sample,1,">33.33时长占比")=="52.30%" && Cell(sample,1,">50时长占比")=="28.53%" &&
                Cell(sample,1,"峰值首现记录")=="8" && Cell(sample,2,"峰值首现记录")=="10" &&
                Cell(sample,3,">33.33时长占比")=="100.00%","随附示例三个分组的时长占比及原记录号可手算复核");
        }
    }
}
#endif
