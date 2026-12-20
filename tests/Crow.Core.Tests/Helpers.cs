using System.Windows.Media;
using System.Windows.Media.Imaging;
using Crow.Write;

namespace Crow.Tests;

/// <summary>Les images unies que d'autres tests empruntent à ceux du pointeur, qui ont besoin de Windows.</summary>
static class PointerTests
{
    internal static byte[] Png(int width, int height) => ImageExporter.Png(BitmapSource.Create(width, height, 96, 96, PixelFormats.Bgra32, null, Enumerable.Repeat(0xFFFF0000, width * height).ToArray(), width * 4));
}
