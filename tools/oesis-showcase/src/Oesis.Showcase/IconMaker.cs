using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Shapes;
using Avalonia.Media;
using Avalonia.Media.Imaging;

namespace Oesis.Showcase;

/// <summary>
/// Draws the app icon: a blue rounded tile with three stacked layers, for "one SDK, layer on layer".
/// Run "OesisShowcase --make-icon &lt;folder&gt;" to write app-icon.png (512 px) and app.ico (16 to 256 px).
/// The files in Assets were made this way; run it again only to change the design.
/// </summary>
internal static class IconMaker
{
    public static void Write(string folder)
    {
        Directory.CreateDirectory(folder);
        Control drawing = Draw();
        drawing.Measure(new Size(256, 256));
        drawing.Arrange(new Rect(0, 0, 256, 256));

        // 512 px PNG, for macOS, Linux and documentation.
        using (var large = new RenderTargetBitmap(new PixelSize(512, 512), new Vector(192, 192)))
        {
            large.Render(drawing);
            large.Save(System.IO.Path.Combine(folder, "app-icon.png"));
        }

        // Windows .ico: one PNG per size, behind a small directory.
        int[] sizes = [16, 24, 32, 48, 64, 128, 256];
        byte[][] images = sizes.Select(size =>
        {
            // The drawing is 256 units wide; the resolution decides how many pixels that becomes.
            using var picture = new RenderTargetBitmap(new PixelSize(size, size), new Vector(96.0 * size / 256, 96.0 * size / 256));
            picture.Render(drawing);
            using var bytes = new MemoryStream();
            picture.Save(bytes);
            return bytes.ToArray();
        }).ToArray();

        using var ico = new BinaryWriter(File.Create(System.IO.Path.Combine(folder, "app.ico")));
        ico.Write((short)0); ico.Write((short)1); ico.Write((short)sizes.Length);   // reserved, type "icon", count
        int offset = 6 + 16 * sizes.Length;
        for (int i = 0; i < sizes.Length; i++)
        {
            ico.Write((byte)(sizes[i] == 256 ? 0 : sizes[i]));  // width; 0 means 256
            ico.Write((byte)(sizes[i] == 256 ? 0 : sizes[i]));  // height
            ico.Write((byte)0); ico.Write((byte)0);              // colours in palette, reserved
            ico.Write((short)1); ico.Write((short)32);           // colour planes, bits per pixel
            ico.Write(images[i].Length); ico.Write(offset);      // size and position of the PNG
            offset += images[i].Length;
        }
        foreach (byte[] image in images) ico.Write(image);
    }

    private static Control Draw()
    {
        IBrush white = Brushes.White;
        var layers = new Canvas { Width = 256, Height = 256 };

        // The top layer, seen from above.
        layers.Children.Add(new Polygon { Points = [new(128, 58), new(204, 98), new(128, 138), new(52, 98)], Fill = white });

        // The two layers beneath it, seen edge-on.
        foreach (var (y, opacity) in new[] { (140.0, 0.92), (176.0, 0.72) })
        {
            layers.Children.Add(new Polyline
            {
                Points = [new(52, y), new(128, y + 40), new(204, y)],
                Stroke = white, StrokeThickness = 17, Opacity = opacity,
                StrokeLineCap = PenLineCap.Round, StrokeJoin = PenLineJoin.Round,
            });
        }

        return new Border
        {
            Width = 256, Height = 256, Padding = new Thickness(10),
            Child = new Border
            {
                CornerRadius = new CornerRadius(54),
                ClipToBounds = true,
                Background = new LinearGradientBrush
                {
                    StartPoint = new RelativePoint(0, 0, RelativeUnit.Relative),
                    EndPoint = new RelativePoint(0, 1, RelativeUnit.Relative),
                    GradientStops = { new GradientStop(Color.Parse("#3A74EB"), 0), new GradientStop(Color.Parse("#1E44B2"), 1) },
                },
                Child = new Viewbox { Child = layers, Margin = new Thickness(-10) },
            },
        };
    }
}
