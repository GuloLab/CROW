using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace Crow.Capture;

/// <summary>Assemble les images successives d'une page qui défile vers le bas (CAP-12). Sans appel à Windows, donc testable.</summary>
public sealed class Stitcher
{
    const int Strips = 16; // colonnes comparées séparément : une barre de défilement ou une publicité animée n'en gêne qu'une ou deux
    const int MaxHeight = 30000; // un projet en accepte 32 768

    /// <summary>Image et empreinte de chacune de ses cellules, d'une ligne de haut et d'une bande de large.</summary>
    public sealed class Frame
    {
        internal readonly uint[] Pixels;
        internal readonly int Width, Height;
        internal readonly ulong[] Cells;
        internal readonly bool[] Flat; // d'une seule couleur, ou pareille à celle du dessus comme dans une barre de défilement : ne renseigne pas sur le déplacement

        public Frame(BitmapSource image)
        {
            (Width, Height) = (image.PixelWidth, image.PixelHeight);
            Pixels = new uint[Width * Height];
            image.CopyPixels(Pixels, Width * 4, 0);
            (Cells, Flat) = (new ulong[Height * Strips], new bool[Height * Strips]);
            Parallel.For(0, Height, y =>
            {
                for (int s = 0; s < Strips; s++)
                {
                    var cell = Pixels.AsSpan(y * Width + s * Width / Strips, (s + 1) * Width / Strips - s * Width / Strips);
                    ulong hash = 14695981039346656037;
                    foreach (uint p in cell) hash = (hash ^ p) * 1099511628211;
                    (Cells[y * Strips + s], Flat[y * Strips + s]) = (hash, cell.Length == 0 || !cell.ContainsAnyExcept(cell[0]));
                }
            });
            for (int i = Strips; i < Cells.Length; i++) Flat[i] |= Cells[i] == Cells[i - Strips];
        }

        public bool SameAs(Frame other) => Height == other.Height && Cells.AsSpan().SequenceEqual(other.Cells);
    }

    readonly List<uint[]> rows = []; // la page assemblée, ligne par ligne
    Frame last;

    public Stitcher(Frame first)
    {
        (last, Height) = (first, first.Height);
        Put(first, 0);
    }

    /// <summary>Hauteur de ce qui a défilé la dernière fois : moins que l'image quand la zone déborde de la fenêtre.</summary>
    public int Moving { get; private set; }

    /// <summary>Hauteur assemblée jusqu'ici.</summary>
    public int Height { get; private set; }
    public bool IsFull => Height >= MaxHeight;

    /// <returns>Lignes ajoutées ; 0 si rien n'a bougé ; négatif si la page est remontée d'autant ; null si la suite est introuvable, par exemple après un défilement trop grand. Seules des lignes ajoutées changent l'assemblage.</returns>
    public int? Add(Frame next)
    {
        if (next.Width != last.Width || next.Height != last.Height) return null;
        if (Shift(last, next, out int moving) is not { } shift) return Shift(next, last, out _) is > 0 and var above ? -above : null;
        if (shift == 0) return 0;
        Moving = moving;
        // Le bas de l'image d'avant est repris dans celle-ci, au-delà de son pied fixe : une barre des tâches qui change ou un bouton flottant ne restent ainsi qu'au bout de la page.
        // Pas plus haut que le milieu : l'en-tête fixe et ce que la souris survole n'y sont pas.
        int from = Math.Min(next.Height - Footer(last, next, shift) - shift, Math.Max(next.Height / 2, next.Height - next.Height / 8 - shift));
        rows.RemoveRange(Height - next.Height + shift + from, next.Height - shift - from);
        Put(next, from);
        last = next;
        Height += shift;
        return shift;
    }

    void Put(Frame image, int from)
    {
        for (int y = from; y < image.Height; y++) rows.Add(image.Pixels[(y * image.Width)..((y + 1) * image.Width)]);
    }

    /// <summary>Déplacement vers le haut du contenu entre deux images. Seules comptent les cellules qui ont changé : ce qui est fixe, en-tête ou menu, ne vote pas.</summary>
    internal static int? Shift(Frame a, Frame b, out int moving)
    {
        int height = a.Height;
        var moved = new List<(int Row, int Cell)>();
        int rich = 0;
        for (int i = 0; i < b.Cells.Length; i++)
        {
            if (b.Flat[i]) continue;
            rich++;
            if (b.Cells[i] != a.Cells[i]) moved.Add((i / Strips, i));
        }
        int foot = 0; // bas resté en place : ce qui en sort n'y était pas visible, et ne dit rien du déplacement
        while (foot < height && Same(a, height - 1 - foot, b, height - 1 - foot)) foot++;
        moving = moved.Count == 0 ? 0 : moved[^1].Row - moved[0].Row + 1;
        bool still = moved.Count <= rich / 50; // un curseur qui clignote
        var scores = new (int Same, int Seen)[height];
        Parallel.For(1, Math.Max(1, height - height / 12), d =>
        {
            int same = 0, seen = 0;
            foreach (var (row, cell) in moved)
            {
                if (row + d >= height - foot) break; // rangées dans l'ordre
                seen++;
                if (a.Cells[cell + d * Strips] == b.Cells[cell]) same++;
            }
            scores[d] = (same, seen);
        });
        // Le plus de cellules retrouvées ; à égalité, sur un motif répété, le plus petit déplacement.
        // Un raccord presque parfait passe avant : sur des lignes qui se ressemblent, un faux raccord aux deux tiers juste recouvre plus de lignes que le vrai.
        // S'il ne recouvre pas la moitié de l'image, il lui faut plus de preuves : deux lignes d'un tableau se ressemblent par hasard.
        // ponytail: deux tiers laissent passer une page en partie animée, mais aussi deux vues éloignées d'un tableau où une seule colonne change ; il faudrait comparer au chemin attendu de la molette.
        int best = 0, half = height / 2;
        for (int d = 1; d < height; d++) if (Fits(d, 90, d > half ? 40 : 12)) best = d;
        if (best == 0) for (int d = 1; d <= half; d++) if (Fits(d, 66, 12)) best = d;
        return best > 0 ? best : still ? 0 : null;

        bool Fits(int d, int share, int least) => scores[d].Same >= least && scores[d].Same > scores[best].Same && scores[d].Same * 100 >= scores[d].Seen * share;
    }

    /// <summary>Lignes du bas restées en place : un pied de page fixe. Un blanc qui a aussi défilé n'en fait pas partie.</summary>
    static int Footer(Frame a, Frame b, int shift)
    {
        int rows = 0;
        while (rows < a.Height && Same(a, a.Height - 1 - rows, b, a.Height - 1 - rows)) rows++;
        while (rows > 0 && a.Height - rows - shift is >= 0 and var above && Same(a, a.Height - rows, b, above)) rows--;
        return rows;
    }

    /// <summary>La dernière colonne, celle de la barre de défilement, ne compte pas.</summary>
    static bool Same(Frame a, int row, Frame b, int other) => a.Cells.AsSpan(row * Strips, Strips - 1).SequenceEqual(b.Cells.AsSpan(other * Strips, Strips - 1));

    public BitmapSource Result()
    {
        int width = last.Width;
        var all = new uint[width * Height];
        for (int y = 0; y < Height; y++) rows[y].CopyTo(all, y * width);
        var image = BitmapSource.Create(width, Height, 96, 96, PixelFormats.Bgra32, null, all, width * 4);
        image.Freeze();
        return image;
    }
}
