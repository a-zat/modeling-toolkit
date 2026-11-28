using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using Avalonia;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Media.Immutable;
using Avalonia.Platform;
using ModelingToolkit.Core.Model;
using MaterialColor = ModelingToolkit.Core.Model.Color;

namespace ModelingToolkit.Gui.ViewModels;

/// <summary>
/// The look of a material in a swatch: its colour, or its texture made small and tinted by its colour, as the view
/// multiplies them; the small images are kept for each texture and colour.
/// </summary>
internal static class MaterialSwatchBrushes
{
    private const int Size = 48;

    private static readonly ImmutableSolidColorBrush Default = new(Avalonia.Media.Color.FromRgb(0x6C, 0x73, 0x80));

    private static readonly ConditionalWeakTable<Texture, Dictionary<MaterialColor, IBrush>> Textured = [];

    public static IBrush Of(Material? material)
    {
        if (material is null)
        {
            return Default;
        }
        var solid = new ImmutableSolidColorBrush(ColorSpaces.ToSrgb(material.BaseColor));
        if (material.BaseColorTexture is not { } texture)
        {
            return solid;
        }
        Dictionary<MaterialColor, IBrush> brushes = Textured.GetValue(texture, _ => []);
        lock (brushes)
        {
            if (!brushes.TryGetValue(material.BaseColor, out IBrush? brush))
            {
                brush = ImageOf(texture, material.BaseColor) is { } image
                    ? new ImageBrush(image) { Stretch = Stretch.UniformToFill }.ToImmutable()
                    : solid;
                brushes[material.BaseColor] = brush;
            }
            return brush;
        }
    }

    // The texture made small, its pixels multiplied by the colour; null for an image that cannot be read.
    private static Bitmap? ImageOf(Texture texture, MaterialColor color)
    {
        try
        {
            using var stream = new MemoryStream(texture.Data, writable: false);
            Bitmap decoded = Bitmap.DecodeToWidth(stream, Size);
            Avalonia.Media.Color tint = ColorSpaces.ToSrgb(color);
            bool bgra = decoded.Format == PixelFormat.Bgra8888;
            if (tint is { R: 255, G: 255, B: 255, A: 255 } || !(bgra || decoded.Format == PixelFormat.Rgba8888))
            {
                return decoded;
            }
            using (decoded)
            {
                var image = new WriteableBitmap(decoded.PixelSize, decoded.Dpi, decoded.Format,
                    decoded.AlphaFormat ?? AlphaFormat.Premul);
                using (ILockedFramebuffer frame = image.Lock())
                {
                    decoded.CopyPixels(new PixelRect(decoded.PixelSize), frame.Address,
                        frame.RowBytes * frame.Size.Height, frame.RowBytes);
                    Tint(frame, bgra ? [tint.B, tint.G, tint.R, tint.A] : [tint.R, tint.G, tint.B, tint.A],
                        image.AlphaFormat == AlphaFormat.Premul);
                }
                return image;
            }
        }
        catch (Exception exception) when (exception is not OutOfMemoryException)
        {
            return null;
        }
    }

    // Multiplies each pixel by the tint, given in the order of the channels; premultiplied, the opacity scales them all.
    private static void Tint(ILockedFramebuffer frame, byte[] tint, bool premultiplied)
    {
        int alpha = tint[3];
        var pixels = new byte[frame.RowBytes * frame.Size.Height];
        Marshal.Copy(frame.Address, pixels, 0, pixels.Length);
        for (int row = 0; row < frame.Size.Height; row++)
        {
            for (int i = row * frame.RowBytes, end = i + frame.Size.Width * 4; i < end; i += 4)
            {
                for (int channel = 0; channel < 3; channel++)
                {
                    int value = pixels[i + channel] * tint[channel] / 255;
                    pixels[i + channel] = (byte)(premultiplied ? value * alpha / 255 : value);
                }
                pixels[i + 3] = (byte)(pixels[i + 3] * alpha / 255);
            }
        }
        Marshal.Copy(pixels, 0, frame.Address, pixels.Length);
    }
}
