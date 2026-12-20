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
        internal readonly bool[] Flat; // d'une seule couleur : ne renseigne pas sur le déplacement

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
        }

        public bool SameAs(Frame other) => Height == other.Height && Cells.AsSpan().SequenceEqual(other.Cells);
    }

    readonly List<(uint[] Tail, int Shift)> tails = []; // bas de chaque image suivante
    readonly Frame first;
    Frame last;
    int footer = int.MaxValue;

    public Stitcher(Frame first) => (this.first, last, Height) = (first, first, first.Height);

    /// <summary>Hauteur de ce qui a défilé la dernière fois : moins que l'image quand la zone déborde de la fenêtre.</summary>
    public int Moving { get; private set; }

    /// <summary>Hauteur assemblée jusqu'ici.</summary>
    public int Height { get; private set; }
    public bool IsFull => Height >= MaxHeight;

    /// <returns>Lignes ajoutées ; 0 si rien n'a bougé ; null si la suite est introuvable, par exemple après un défilement trop grand. L'image est alors ignorée.</returns>
    public int? Add(Frame next)
    {
        if (next.Width != first.Width || next.Height != first.Height) return null;
        if (Shift(last, next, out int moving) is not { } shift) return null;
        if (shift == 0) return 0;
        Moving = moving;
        int kept = Math.Min(footer, Footer(last, next, shift)), from = next.Height - kept - shift;
        if (from < 0) return null;
        footer = kept;
        tails.Add((next.Pixels[(from * next.Width)..], shift));
        last = next;
        Height += shift;
        return shift;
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
        // Un raccord presque parfait passe avant : sur des lignes qui se ressemblent, un faux raccord à moitié juste recouvre plus de lignes que le vrai.
        int best = 0;
        foreach (int share in (int[])[90, 50])
        {
            for (int d = 1; d < height; d++) if (scores[d].Same > scores[best].Same && scores[d].Same * 100 >= scores[d].Seen * share) best = d;
            if (scores[best].Same >= 12) break;
        }
        return scores[best].Same >= 12 ? best : still ? 0 : null;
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

    /// <summary>Première image sans son pied fixe, ce que chaque suivante apporte, puis le pied.</summary>
    public BitmapSource Result()
    {
        int width = first.Width, foot = tails.Count == 0 ? 0 : footer;
        var all = new uint[width * Height];
        int at = (first.Height - foot) * width;
        first.Pixels.AsSpan(0, at).CopyTo(all);
        foreach (var (tail, shift) in tails)
        {
            tail.AsSpan(tail.Length - (foot + shift) * width, shift * width).CopyTo(all.AsSpan(at));
            at += shift * width;
        }
        last.Pixels.AsSpan((last.Height - foot) * width).CopyTo(all.AsSpan(at));
        var image = BitmapSource.Create(width, Height, 96, 96, PixelFormats.Bgra32, null, all, width * 4);
        image.Freeze();
        return image;
    }
}
