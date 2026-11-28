using System.Runtime.InteropServices;
using Avalonia;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using ModelingToolkit.Core.Model;
using ModelingToolkit.Gui.ViewModels;

namespace ModelingToolkit.Gui.Tests;

/// <summary>A swatch shows the texture of a material, tinted by its colour, or its colour alone.</summary>
[Collection(HeadlessCollection.Name)]
public sealed class MaterialSwatchTests(HeadlessSession headless)
{
    [Fact]
    public async Task A_textured_material_shows_its_texture_tinted_by_its_colour_the_others_their_colour()
    {
        // A white texture, so the swatch has the colour of the material.
        byte[] white = [.. Enumerable.Repeat((byte)255, 4 * 4 * 4)];
        var texture = new Texture("Fabric", "image/png", TextureImageTests.Png(white, 4, 4));
        var red = new Material("Red fabric") { BaseColor = new(1f, 0f, 0f), BaseColorTexture = texture };
        var plain = new Material("Oak") { BaseColor = new(1f, 0f, 0f) };
        var broken = new Material("Broken") { BaseColorTexture = new Texture("Broken", "image/png", [1, 2, 3]) };

        var result = await headless.Session.Dispatch(() =>
        {
            IBrush brush = MaterialSwatch.BrushOf(red);
            byte[] pixel = new byte[4];
            if (brush is IImageBrush { Source: Bitmap bitmap })
            {
                GCHandle handle = GCHandle.Alloc(pixel, GCHandleType.Pinned);
                try
                {
                    bitmap.CopyPixels(new PixelRect(0, 0, 1, 1), handle.AddrOfPinnedObject(), 4, 4);
                }
                finally
                {
                    handle.Free();
                }
            }
            bool bgra = brush is IImageBrush { Source: Bitmap { Format: var format } } && format == Avalonia.Platform.PixelFormat.Bgra8888;
            return (brush, Again: MaterialSwatch.BrushOf(red), Plain: MaterialSwatch.BrushOf(plain),
                Broken: MaterialSwatch.BrushOf(broken), Pixel: bgra ? pixel : [pixel[2], pixel[1], pixel[0], pixel[3]]);
        }, TestContext.Current.CancellationToken);

        Assert.IsAssignableFrom<IImageBrush>(result.brush);
        Assert.Same(result.brush, result.Again);
        Assert.Equal([0, 0, 255, 255], result.Pixel); // blue, green, red, alpha
        Assert.Equal(Colors.Red, Assert.IsAssignableFrom<ISolidColorBrush>(result.Plain).Color);
        Assert.Equal(Colors.White, Assert.IsAssignableFrom<ISolidColorBrush>(result.Broken).Color);
    }
}
