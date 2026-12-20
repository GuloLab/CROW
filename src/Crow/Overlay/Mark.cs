using System.Windows.Media;

namespace Crow.Overlay;

/// <summary>Traits du sélecteur. Toujours un cœur clair et un bord d'encre : l'un des deux se voit sur n'importe quel fond (NFR-06).</summary>
static class Mark
{
    public static readonly Color InkColor = Color.FromRgb(0x15, 0x18, 0x1E), PlumeColor = Color.FromRgb(0xF6, 0xF7, 0xF9), AmberColor = Color.FromRgb(0xFF, 0xB0, 0x00); // charte
    public static readonly Brush Ink = Solid(InkColor), Plume = Solid(PlumeColor), Amber = Solid(AmberColor),
        Red = Solid(Color.FromRgb(0xD3, 0x2F, 0x33)), // rouge de l'enregistrement, à peine assombri : un texte blanc y fait 5:1
        Hover = Solid(Color.FromRgb(0x2E, 0x34, 0x3F)), // fond d'un bouton sur l'encre
        Edge = Solid(Color.FromRgb(0x5A, 0x62, 0x70)); // contour des étiquettes, celui de la barre de modes

    public static Brush Solid(Color c) { var b = new SolidColorBrush(c); b.Freeze(); return b; }

    /// <summary>Épaisseur d'un trait en pixels physiques : impaire, pour qu'il soit centré sur le pixel visé.</summary>
    public static int Core(double scale) => scale < 2 ? 1 : 3;
}
