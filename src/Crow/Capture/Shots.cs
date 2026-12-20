using System.Windows;
using System.Windows.Media.Imaging;

namespace Crow.Capture;

/// <param name="Place">En pixels de l'image.</param>
public sealed record TextWord(string Text, Rect Place);

/// <param name="At">Le clic, en pixels de l'image.</param>
/// <param name="Target">Nom du bouton, du menu ou du champ cliqué ; null s'il n'en donne pas.</param>
/// <param name="Right">Bouton droit.</param>
sealed record StepShot(BitmapSource Image, Point At, string? Target, bool Right);
