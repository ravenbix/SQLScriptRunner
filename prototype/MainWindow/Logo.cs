// PROTOTYPE, throwaway. The logo from the design canvas (a database with a play mark), for the header and the window icon.
using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Media.Imaging;

namespace SqlScriptRunner.Prototype;

public static class Logo
{
    // Same strokes as the canvas TopBar SVG, on a 24 x 24 grid.
    const string Data = "M4,5.5 A7,2.5 0 1 1 18,5.5 A7,2.5 0 1 1 4,5.5 Z M4,5.5 v6 c0,1.4 3.1,2.5 7,2.5 s7,-1.1 7,-2.5 v-6 "
                      + "M4,11.5 v6 c0,1.4 3.1,2.5 7,2.5 M16,15.5 l4,2.75 l-4,2.75 Z";

    public static Geometry Geometry => Geometry.Parse(Data);

    public static Control Mark(double size) => new Viewbox
    {
        Width = size, Height = size,
        Child = new Canvas
        {
            Width = 24, Height = 24,
            Children = { new Avalonia.Controls.Shapes.Path { Data = Geometry, Stroke = Brushes.White, StrokeThickness = 1.7, StrokeLineCap = PenLineCap.Round, StrokeJoin = PenLineJoin.Round } },
        },
    };

    // The title-bar icon: the white mark on the header navy, so it reads on light and dark title bars.
    public static WindowIcon WindowIcon()
    {
        var root = new Border
        {
            Width = 64, Height = 64, CornerRadius = new CornerRadius(14), Padding = new Thickness(9),
            Background = new SolidColorBrush(Color.Parse("#1B2A3A")), Child = Mark(46),
        };
        root.Measure(new Size(64, 64));
        root.Arrange(new Rect(0, 0, 64, 64));
        var bmp = new RenderTargetBitmap(new PixelSize(64, 64));
        bmp.Render(root);
        return new WindowIcon(bmp);
    }
}
