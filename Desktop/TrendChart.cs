using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
namespace StressBotBenchmark.Desktop;
public sealed class TrendChart : Control
{
    private BenchmarkSnapshot[] _samples = [];
    private readonly (string Name, Color Color, Func<BenchmarkSnapshot,double> Value)[] _series;
    private readonly double _minimumMax;
    public TrendChart(double minimumMax, params (string, Color, Func<BenchmarkSnapshot,double>)[] series)
    {
        _series = series; _minimumMax = minimumMax; Height = 190;
    }
    public void Update(BenchmarkSnapshot[] samples) { _samples = samples; InvalidateVisual(); }
    public override void Render(DrawingContext context)
    {
        base.Render(context);
        var width = Bounds.Width; var height = Bounds.Height;
        if (width < 100 || height < 80) return;
        var area = new Rect(56, 12, width - 68, height - 58);
        var muted = new SolidColorBrush(Color.Parse("#AAB8C9"));
        void Label(string text, double x, double y, IBrush brush) =>
            context.DrawText(new FormattedText(text, System.Globalization.CultureInfo.InvariantCulture,
                FlowDirection.LeftToRight, Typeface.Default, 11, brush), new Point(x,y));
        double max = Math.Max(1, _minimumMax);
        foreach (var s in _series) foreach (var p in _samples) max = Math.Max(max, s.Value(p));
        for (int i=0;i<=4;i++)
        {
            double y = area.Bottom - area.Height*i/4;
            context.DrawLine(new Pen(new SolidColorBrush(Color.Parse("#344254"))), new Point(area.Left,y),new Point(area.Right,y));
            Label((max*i/4).ToString("G3"), 2,y-7,muted);
        }
        if (_samples.Length > 0)
        {
            double first = _samples[0].Elapsed.TotalSeconds, last = _samples[^1].Elapsed.TotalSeconds;
            double span = Math.Max(1,last-first);
            foreach(var s in _series)
            {
                var pen = new Pen(new SolidColorBrush(s.Color),2);
                Point? previous = null;
                foreach(var p in _samples)
                {
                    var point = new Point(area.Left + (p.Elapsed.TotalSeconds-first)/span*area.Width,
                        area.Bottom-Math.Clamp(s.Value(p)/max,0,1)*area.Height);
                    if(previous is Point old) context.DrawLine(pen,old,point);
                    else context.DrawEllipse(pen.Brush,null,point,2,2);
                    previous=point;
                }
            }
            Label(TimeSpan.FromSeconds(first).ToString(@"d\.hh\:mm\:ss"),area.Left,area.Bottom+4,muted);
            Label(TimeSpan.FromSeconds(last).ToString(@"d\.hh\:mm\:ss"),Math.Max(area.Left,area.Right-78),area.Bottom+4,muted);
        }
        double x = area.Left;
        foreach(var s in _series) { Label(s.Name,x,height-17,new SolidColorBrush(s.Color)); x+=s.Name.Length*7+18; }
    }
}
