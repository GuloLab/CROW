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
