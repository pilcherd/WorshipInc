using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;

namespace Worship;

// Both the settings preview and live window render this panel. Sizes are relative
// to a 1080-line display so the preview remains accurate across different DPI.
internal sealed class ProjectionSlide : Panel
{
    private readonly TextBlock text = Label(64), credit = Label(24);
    private readonly Image image = new() { ZIndex=-3 };
    private readonly Border tint = new() { ZIndex=-2, Background=Brushes.Black };
    private readonly List<(TextBlock Label,double X,double Y)> edges = [];
    private ProjectionStyle style = new();
    private SlideContent? shown;

    private static TextBlock Label(int size) => new()
    {
        FontSize=size, TextWrapping=TextWrapping.NoWrap, RenderTransformOrigin=RelativePoint.TopLeft,
        RenderTransform=new ScaleTransform(), Foreground=Brushes.White
    };

    public ProjectionSlide()
    {
        ClipToBounds=true;
        Children.AddRange([text,credit,image,tint]);
    }

    public void Present(SlideContent content, ProjectionStyle? options=null, IImage? picture=null)
    {
        if (content is { Lyrics:"",Credit:"",SongId:null }) { options=null; picture=null; }
        var next=options ?? new ProjectionStyle();
        if (shown!=null && style==next && ReferenceEquals(image.Source,picture))
        {
            if (shown==content) return;
            shown=content;
            text.Text=content.Lyrics;
            foreach (var edge in edges) edge.Label.Text=content.Lyrics;
            credit.Text=content.Credit;
            credit.IsVisible=style.ShowCredits && content.Credit.Length>0;
            InvalidateMeasure();
            return;
        }
        shown=content;
        style=next;
        Background=Brush.Parse(style.BackgroundColor);
        image.Source=picture;
        image.Stretch=style.Fit switch
        {
            PictureFit.Stretch=>Stretch.Fill, PictureFit.Contain=>Stretch.Uniform, _=>Stretch.UniformToFill
        };
        tint.Opacity=picture==null ? 0 : style.Darken/100d;
        var family = FontFamily.Default;
        if (!string.IsNullOrWhiteSpace(style.Font))
        {
            try { family=new FontFamily(style.Font); } catch (ArgumentException) { }
        }
        var ink=Brush.Parse(style.TextColor);
        var outline=Brush.Parse(style.EdgeColor);
        void Format(TextBlock label,IBrush brush)
        {
            label.Text=content.Lyrics;
            label.FontFamily=family;
            label.FontWeight=style.Bold ? FontWeight.SemiBold : FontWeight.Normal;
            label.TextAlignment=style.Horizontal switch { 0=>TextAlignment.Left, 2=>TextAlignment.Right, _=>TextAlignment.Center };
            label.LineSpacing=label.FontSize*style.LineSpacing/100;
            label.Foreground=brush;
        }
        Format(text,ink);
        credit.FontFamily=family;
        credit.Foreground=ink;
        credit.Text=content.Credit;
        credit.IsVisible=style.ShowCredits && content.Credit.Length>0;
        foreach (var edge in edges) Children.Remove(edge.Label);
        edges.Clear();
        void Edge(double angle,double radius)
        {
            var layer=Label(64);
            layer.ZIndex=-1;
            Format(layer,outline);
            Children.Add(layer);
            edges.Add((layer,radius*Math.Cos(angle),-radius*Math.Sin(angle)));
        }
        if (style.Shadow) Edge(style.ShadowDirection*Math.PI/180,style.ShadowDepth);
        if (style.Outline)
            for (int i=0;i<8;i++) Edge(i*Math.PI/4,1.65);
        InvalidateMeasure();
    }

    protected override Size MeasureOverride(Size available)
    {
        foreach (var child in Children) child.Measure(child==image || child==tint ? available : Size.Infinity);
        if (!double.IsFinite(available.Width) || !double.IsFinite(available.Height)) return text.DesiredSize;
        return available;
    }

    private static void Position(TextBlock label,double x,double y,double scale)
    {
        var transform=(ScaleTransform)label.RenderTransform!;
        transform.ScaleX=transform.ScaleY=scale;
        label.Arrange(new Rect(new Point(x,y),label.DesiredSize));
    }

    protected override Size ArrangeOverride(Size size)
    {
        image.Arrange(new Rect(size));
        tint.Arrange(new Rect(size));
        double unit=size.Height/1080;
        double left=size.Width*style.Left/100, top=size.Height*style.Top/100;
        double width=size.Width*(100-style.Left-style.Right)/100;
        double height=size.Height*(100-style.Top-style.Bottom)/100;
        var line=credit.DesiredSize;
        var footerZoom=Math.Min(style.CreditSize*unit/credit.FontSize,width/Math.Max(1,line.Width));
        var footer=new Point(left,top+height-line.Height*footerZoom);
        if (credit.IsVisible) height-=line.Height*footerZoom+size.Height*.025;
        var area=new Rect(left,top,width,Math.Max(0,height));
        var natural=text.DesiredSize;
        var pad=Math.Max(style.Shadow ? style.ShadowDepth : 0,style.Outline ? 2 : 0);
        var zoom=Math.Min(area.Width/Math.Max(1,natural.Width+2*pad),area.Height/Math.Max(1,natural.Height+2*pad));
        if (!style.AutoSize) zoom=Math.Min(zoom,style.FontSize*unit/text.FontSize);
        var x=area.X+pad*zoom+(area.Width-(natural.Width+2*pad)*zoom)*style.Horizontal/2;
        var y=area.Y+pad*zoom+(area.Height-(natural.Height+2*pad)*zoom)*style.Vertical/2;
        Position(text,x,y,zoom);
        foreach (var edge in edges) Position(edge.Label,x+edge.X*zoom,y+edge.Y*zoom,zoom);
        Position(credit,footer.X,footer.Y,footerZoom);
        return size;
    }
}
