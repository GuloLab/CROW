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
        var (png, dib) = await Task.Run(() => (ImageExporter.Png(image), Dib(image)));
        if (turn != last) return true; // une copie plus récente suit
        try { Clipboard.SetDataObject(Data(png, dib), copy: true); return true; } // WPF réessaie pendant une seconde
        catch (COMException e) { Log.Error("Presse-papiers", e); return false; }
    }

    /// <summary>Le fichier lui-même, à coller dans un dossier, un message ou une conversation.</summary>
    public static bool CopyFile(string path)
    {
        last++; // une image encore en préparation ne la remplacera pas
        try { Clipboard.SetDataObject(File(path), copy: true); return true; }
        catch (COMException e) { Log.Error("Presse-papiers", e); return false; }
    }

    /// <summary>Texte lu dans une image.</summary>
    public static bool CopyText(string text)
    {
        last++;
        var data = new DataObject(DataFormats.UnicodeText, text);
        data.SetData("CanUploadToCloudClipboard", new MemoryStream(new byte[4])); // comme les images : reste sur ce PC
        try { Clipboard.SetDataObject(data, copy: true); return true; }
        catch (COMException e) { Log.Error("Presse-papiers", e); return false; }
    }

    internal static DataObject File(string path) => new(DataFormats.FileDrop, new[] { path });

    /// <summary>Un fichier BMP sans ses 14 premiers octets, sur fond blanc.</summary>
    internal static byte[] Dib(BitmapSource image)
    {
        byte[] file = ImageExporter.Encode(new BmpBitmapEncoder(), ImageExporter.OnWhite(image));
        return file[14..];
    }

    /// <summary>PNG exact pour les navigateurs et Office, image standard pour le reste ; Windows en tire les autres formats.</summary>
    internal static DataObject Data(byte[] png, byte[] dib)
    {
        var data = new DataObject();
        data.SetData("PNG", new MemoryStream(png));
        data.SetData(DataFormats.Dib, new MemoryStream(dib)); // SetImage garderait en mémoire une image par copie
        data.SetData("CanUploadToCloudClipboard", new MemoryStream(new byte[4])); // 0 : reste sur ce PC, même si Windows synchronise le presse-papiers
        return data;
    }
}
