using System.IO;
using System.Windows.Media.Imaging;
using Windows.Storage;
using Windows.Storage.FileProperties;

namespace Crow.Record;

/// <summary>Vignette, taille et durée d'une vidéo, lues et gardées par Windows comme dans l'Explorateur.</summary>
static class VideoPreview
{
    /// <returns>Sans image si Windows n'en a pas ; durée nulle si la vidéo est illisible.</returns>
    public static Task<(BitmapSource? Image, uint Width, uint Height, TimeSpan Length)> Read(string path, uint side = 400) => Task.Run(async () =>
    {
        try
        {
            var file = await StorageFile.GetFileFromPathAsync(Path.GetFullPath(path));
            var about = await file.Properties.GetVideoPropertiesAsync();
            using var thumbnail = await file.GetThumbnailAsync(ThumbnailMode.SingleItem, side); // les autres modes rognent l'image
            BitmapSource? image = null;
            if (thumbnail is { Type: ThumbnailType.Image }) // sinon, l'icône du lecteur
            {
                using var stream = thumbnail.AsStreamForRead();
                image = BitmapDecoder.Create(stream, BitmapCreateOptions.None, BitmapCacheOption.OnLoad).Frames[0];
                image.Freeze();
            }
            return (image, about.Width, about.Height, about.Duration);
        }
        catch (Exception) { return default((BitmapSource?, uint, uint, TimeSpan)); } // supprimée ou abîmée : elle reste dans la liste, sans image
    });
}
