using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using VideoEngine;

namespace Studio;

public sealed class CropSurface : FrameworkElement
{
    static readonly Brush shade = new SolidColorBrush(Color.FromArgb(155, 0, 0, 0));
    static readonly Pen guide = new(new SolidColorBrush(Color.FromArgb(125,255,255,255)), 1);
    static readonly Pen outline = new(Brushes.White, 1.5);
    static readonly Pen handlePen = new(Brushes.DodgerBlue, 2);
    const double HandleRadius = 5;
    ImageSource? frame;
    double aspect;
    CropArea full, initial;
    Point origin;
    Point? press;
    int handle;
    public CropArea Area { get; private set; }
    public double Ratio { get; set; }
    public event Action<CropArea>? Changed;

    public void ClearFrame() { frame=null; InvalidateVisual(); }

    public void SetFrame(ImageSource? image, Track video)
    {
        frame = image;
        full = CropArea.Full(video);
        aspect = video.DisplayAspect > 0 ? video.DisplayAspect : (double)full.Width / full.Height;
        InvalidateVisual();
    }

    public void SetArea(CropArea value)
    {
        Area = value;
        InvalidateVisual();
    }

    internal Rect Picture
    {
        get
        {
            double w = Math.Min(ActualWidth, ActualHeight * aspect), h = w / aspect;
            return new((ActualWidth-w)/2, (ActualHeight-h)/2, w, h);
        }
    }

    Rect Selection
    {
        get
        {
            Rect p = Picture;
            double x = p.Width / full.Width, y = p.Height / full.Height;
            return new(p.X+Area.X*x, p.Y+Area.Y*y, Area.Width*x, Area.Height*y);
        }
    }

    static Point[] Corners(Rect r) => [r.TopLeft, r.TopRight, r.BottomRight, r.BottomLeft];

    protected override void OnRender(DrawingContext dc)
    {
        if (frame == null || ActualWidth == 0 || ActualHeight == 0) return;
        var p = Picture;
        var r = Selection;
        dc.DrawImage(frame,p);
        dc.DrawGeometry(shade,null,new CombinedGeometry(GeometryCombineMode.Exclude,
            new RectangleGeometry(p),new RectangleGeometry(r)));
        for(int i=1;i<=2;i++)
        {
            double x=r.X+r.Width*i/3, y=r.Y+r.Height*i/3;
            dc.DrawLine(guide,new(x,r.Top),new(x,r.Bottom));
            dc.DrawLine(guide,new(r.Left,y),new(r.Right,y));
        }
        dc.DrawRectangle(null,outline,r);
        foreach (var c in Corners(r)) dc.DrawEllipse(Brushes.White,handlePen,c,HandleRadius,HandleRadius);
    }

    int Hit(Point point)
    {
        var r = Selection;
        var corners = Corners(r);
        int corner = -1;
        double nearest = HandleRadius + handlePen.Thickness/2;
        for(int i=0;i<corners.Length;i++)
        {
            double distance=(point-corners[i]).Length;
            if(distance>nearest) continue;
            nearest=distance;
            corner=i;
        }
        if(corner>=0) return corner;
        return r.Contains(point) && Area != full && !Keyboard.Modifiers.HasFlag(ModifierKeys.Shift) ? 4 : 5;
    }

    static int Even(double n) => (int)Math.Round(n/2)*2;
    public static CropArea Centered(CropArea full, double ratio)
    {
        if (ratio <= 0) return full;
        int w = Math.Clamp(Even(Math.Min(full.Width,full.Height*ratio)),2,full.Width);
        int h = Math.Clamp(Even(Math.Min(full.Height,full.Width/ratio)),2,full.Height);
        return new((full.Width-w)/2 & ~1,(full.Height-h)/2 & ~1,w,h);
    }

    internal void BeginDrag(Point point)
    {
        initial=Area;
        press=point;
        handle=Hit(point);
        origin=handle<4 ? Corners(Selection)[(handle+2)%4] : point;
    }

    internal void Drag(Point point)
    {
        if (press is Point start)
        {
            var delta=point-start;
            if (Math.Abs(delta.X)<SystemParameters.MinimumHorizontalDragDistance &&
                Math.Abs(delta.Y)<SystemParameters.MinimumVerticalDragDistance) return;
            press=null;
        }
        var p=Picture;
        double sx=full.Width/p.Width, sy=full.Height/p.Height;
        if(handle==4)
        {
            SetArea(initial with {
                X=Math.Clamp(initial.X+Even((point.X-origin.X)*sx),0,full.Width-initial.Width),
                Y=Math.Clamp(initial.Y+Even((point.Y-origin.Y)*sy),0,full.Height-initial.Height) });
        }
        else
        {
            int x=Math.Clamp(Even((origin.X-p.X)*sx),0,full.Width);
            int y=Math.Clamp(Even((origin.Y-p.Y)*sy),0,full.Height);
            double dx=(Math.Clamp(point.X,p.Left,p.Right)-origin.X)*sx;
            double dy=(Math.Clamp(point.Y,p.Top,p.Bottom)-origin.Y)*sy;
            double w=Math.Abs(dx),h=Math.Abs(dy);
            if(Ratio>0)
            {
                w=Math.Min(Math.Max(w,h*Ratio), Math.Min(dx<0?x:full.Width-x,(dy<0?y:full.Height-y)*Ratio));
                h=w/Ratio;
            }
            int width=Even(w),height=Even(h);
            if(width<2 || height<2) return;
            SetArea(new(dx<0?x-width:x,dy<0?y-height:y,width,height));
        }
        Changed?.Invoke(Area);
    }

    protected override void OnMouseLeftButtonDown(MouseButtonEventArgs e)
    {
        Focus();
        BeginDrag(e.GetPosition(this));
        CaptureMouse();
        e.Handled=true;
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        var point=e.GetPosition(this);
        if(IsMouseCaptured)
        {
            if(e.LeftButton==MouseButtonState.Pressed) Drag(point);
            else ReleaseMouseCapture();
        }
        else Cursor=Hit(point) switch { 0 or 2=>Cursors.SizeNWSE, 1 or 3=>Cursors.SizeNESW, 4=>Cursors.SizeAll, _=>Cursors.Cross };
    }

    protected override void OnMouseLeftButtonUp(MouseButtonEventArgs e)
    {
        if(IsMouseCaptured) ReleaseMouseCapture();
    }
}
