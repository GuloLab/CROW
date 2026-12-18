using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Media.Imaging;
using Crow.Shell;

namespace Crow.Write;

/// <summary>Copie d'une image aplatie, pour toute application.</summary>
public static class ClipboardWriter
{
    static int last;

    /// <summary>Depuis le fil d'interface. Faux si une autre application occupe le presse-papiers.</summary>
    public static async Task<bool> Copy(BitmapSource image)
    {
        int turn = ++last;
        var (png, opaque) = await Task.Run(() => (ImageExporter.Png(image), ImageExporter.OnWhite(image)));
        if (turn != last) return true; // une copie plus récente suit
        try { Clipboard.SetDataObject(Data(png, opaque), copy: true); return true; } // WPF réessaie pendant une seconde
        catch (COMException e) { Log.Error("Presse-papiers", e); return false; }
    }

    /// <summary>PNG exact pour les navigateurs et Office, image standard pour le reste ; Windows en tire les autres formats.</summary>
    internal static DataObject Data(byte[] png, BitmapSource opaque)
    {
        var data = new DataObject();
        data.SetData("PNG", new MemoryStream(png));
        data.SetImage(opaque);
        data.SetData("CanUploadToCloudClipboard", new MemoryStream(new byte[4])); // 0 : reste sur ce PC, même si Windows synchronise le presse-papiers
        return data;
    }
}
