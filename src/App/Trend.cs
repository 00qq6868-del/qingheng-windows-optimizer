using System;
using System.Globalization;
using System.Windows;
using System.Windows.Media;
using static WinOpt.Ui;

namespace WinOpt
{
    internal sealed class Trend : FrameworkElement
    {
        public Capture Run;
        public bool Active;
        private readonly Typeface face = new Typeface(Face, FontStyles.Normal,FontWeights.Normal,FontStretches.Normal);

        public Trend() { Height = 182; }
        internal double TimeSpanSeconds
        {
            get
            {
                if (Run==null) return 15;
                double lastMark=Run.Marks.Count==0 ? 0 : Run.Marks[Run.Marks.Count-1];
                return Math.Max(1, Math.Max(Active ? Run.Planned : 0, Math.Max(Run.Duration,lastMark)));
            }
        }
        private FormattedText Label(string text)
        {
            return new FormattedText(text, CultureInfo.CurrentCulture, FlowDirection.LeftToRight,
                face, 12, Brush(Muted), VisualTreeHelper.GetDpi(this).PixelsPerDip);
        }
        protected override void OnRender(DrawingContext dc)
        {
            base.OnRender(dc);
            double width = ActualWidth-55, h = ActualHeight-37;
            if (width < 60 || h < 50) return;
            const double left = 39, top = 10;
            double span = TimeSpanSeconds;
            var rule = new Pen(Brush("#E1EAF0"),1);
            for(int i=0;i<5;++i)
            {
                double y = top+h*i/4;
                var label = Label((100 - 25*i) + "%");
                dc.DrawText(label,new Point(left - label.Width - 9,y-9));
                dc.DrawLine(rule,new Point(left,y),new Point(left+width,y));
                double x = left+width*i/4;
                var seconds = Label(Num(span*i/4, "s", "0.#"));
                dc.DrawText(seconds,new Point(Math.Min(ActualWidth - seconds.Width,x-seconds.Width/2),top+h+6));
            }
            if (Run==null || Run.Samples.Count==0)
            {
                var waiting = Label(Active ? "正在准备计数器…" : "开始采样后显示曲线");
                var origin = new Point(left+(width-waiting.Width)/2, top+h/2-10);
                dc.DrawRectangle(Brush(White),null,new Rect(origin.X-8,origin.Y,waiting.Width+16,22));
                dc.DrawText(waiting,origin);
                return;
            }
            foreach(double mark in Run.Marks)
            {
                double x = left+width*mark/span;
                if (x>left+width) continue;
                var p = new Pen(Brush(Gold),1.5) { DashStyle = DashStyles.Dash };
                dc.DrawLine(p,new Point(x,top),new Point(x,top+h));
            }
            Action<Func<Sample,double?>,string> draw = (select,color) =>
            {
                var pen = new Pen(Brush(color),2.2) { StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round };
                Point? previous = null;
                double prior = 0;
                foreach(var s in Run.Samples)
                {
                    double? value = select(s);
                    if (!value.HasValue || !Capture.ValidTime(s.Seconds)) { previous=null; continue; }
                    Point current = new Point(left+width*(s.Seconds/span), top+h*(1-value.Value/100));
                    if (previous.HasValue && Capture.Connected(prior,s.Seconds)) dc.DrawLine(pen,previous.Value,current);
                    else dc.DrawEllipse(Brush(color),null,current,2,2);
                    previous=current;
                    prior=s.Seconds;
                }
                if (previous.HasValue) dc.DrawEllipse(Brush(color),null,previous.Value,3.3,3.3);
            };
            draw(ResourceValues.Commit,Violet);
            draw(ResourceValues.Gpu,Blue);
            draw(ResourceValues.Cpu,Accent);
        }
    }
}
