using System.Windows.Media.Imaging;

// Ce que les fichiers communs demandent à des parties de CROW écrites pour Windows.
namespace Crow.Capture
{
    /// <summary>Texte d'une image. Chaque système branche son lecteur au démarrage ; sans lui, aucun texte n'est trouvé.</summary>
    public static class ScreenText
    {
        public static Func<BitmapSource, Task<string?>> Read { get; set; } = _ => Task.FromResult<string?>(null);
    }
}

namespace Crow.Record
{
    /// <summary>Noms des vidéos, les mêmes que sur Windows. La récupération après coupure viendra avec l'enregistrement (lot 5).</summary>
    public static class LostVideos
    {
        public const string Part = ".part.mp4", Extension = ".mp4";
        public static bool IsWork(string path) => path.EndsWith(Part, StringComparison.OrdinalIgnoreCase) || path.EndsWith(".tmp.mp4", StringComparison.OrdinalIgnoreCase);
    }
}
