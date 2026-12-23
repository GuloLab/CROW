using System.IO;

namespace Crow.Record;

/// <summary>GIF animé. Chaque image n'écrit que ce qui a changé : l'encodeur de Windows les écrit en entier, dix fois plus lourdes sur un écran qui bouge peu.</summary>
/// <param name="loop">Recommencer sans fin ; sinon, le GIF s'arrête sur sa dernière image.</param>
sealed class GifWriter(Stream output, int width, int height, bool loop = true)
{
    const int Same = 6; // écart de couleur ignoré, sur 255 : le bruit de la vidéo
    readonly uint[] shown = new uint[width * height];
    readonly byte[] cells = new byte[1 << 18]; // couleur de la palette la plus proche, pour 64 niveaux par canal
    readonly bool[] known = new bool[1 << 18];
    (byte[] Data, int Started)? waiting; // la durée d'une image n'est connue qu'à la suivante
    bool started;

    /// <param name="pixels">BGRA.</param>
    /// <param name="at">Heure, en centièmes de seconde : l'unité du GIF.</param>
    public void Add(ReadOnlySpan<uint> pixels, int at)
    {
        var (left, top, right, bottom) = started ? Changed(pixels) : (0, 0, width, height);
        if (right <= left) return; // rien n'a changé : l'image d'avant dure plus longtemps
        var frame = Encode(pixels, left, top, right - left, bottom - top);
        Flush(at);
        waiting = (frame, at);
        started = true;
    }

    public void Finish(int end) { Flush(end); output.WriteByte(0x3B); }

    void Flush(int now)
    {
        if (waiting is not var (data, since))
        {
            output.Write([.. "GIF89a"u8, (byte)width, (byte)(width >> 8), (byte)height, (byte)(height >> 8), 0x70, 0, 0]); // huit bits par canal, sans palette commune
            if (loop) output.Write([0x21, 0xFF, 11, .. "NETSCAPE2.0"u8, 3, 1, 0, 0, 0]); // sans fin
            return;
        }
        int delay = Math.Clamp(now - since, 2, 0xFFFF); // plus court, les navigateurs ralentissent à 10 images/s
        output.Write([0x21, 0xF9, 4, 0b0000_0101, (byte)delay, (byte)(delay >> 8), 0, 0]); // l'image reste en place ; la couleur 0 laisse voir la précédente
        output.Write(data);
        waiting = null;
    }

    static bool Differs(uint a, uint b) =>
        Math.Abs((int)(a & 0xFF) - (int)(b & 0xFF)) > Same || Math.Abs((int)(a >> 8 & 0xFF) - (int)(b >> 8 & 0xFF)) > Same || Math.Abs((int)(a >> 16 & 0xFF) - (int)(b >> 16 & 0xFF)) > Same;

    (int Left, int Top, int Right, int Bottom) Changed(ReadOnlySpan<uint> pixels)
    {
        var (left, top, right, bottom) = (width, height, 0, 0);
        for (int y = 0, i = 0; y < height; y++)
            for (int x = 0; x < width; x++, i++)
                if (Differs(pixels[i], shown[i]))
                    (left, top, right, bottom) = (Math.Min(left, x), Math.Min(top, y), Math.Max(right, x + 1), y + 1);
        return (left, top, right, bottom);
    }

    byte[] Encode(ReadOnlySpan<uint> pixels, int left, int top, int w, int h)
    {
        var part = new uint[w * h]; // 0 : inchangé
        var colors = new HashSet<uint>();
        for (int y = 0; y < h; y++)
            for (int x = 0; x < w; x++)
            {
                int i = (top + y) * width + left + x;
                if (started && !Differs(pixels[i], shown[i])) continue;
                colors.Add(part[y * w + x] = shown[i] = pixels[i] | 0xFF000000);
            }
        var palette = colors.Count <= 255 ? [.. colors] : Reduce(part);

        var data = new MemoryStream();
        data.Write([0x2C, (byte)left, (byte)(left >> 8), (byte)top, (byte)(top >> 8), (byte)w, (byte)(w >> 8), (byte)h, (byte)(h >> 8), 0x87]); // palette de 256 couleurs
        Span<byte> table = stackalloc byte[768];
        for (int i = 0; i < palette.Length; i++) (table[i * 3 + 3], table[i * 3 + 4], table[i * 3 + 5]) = ((byte)(palette[i] >> 16), (byte)(palette[i] >> 8), (byte)palette[i]);
        data.Write(table);

        Array.Clear(known);
        var indexes = new byte[part.Length];
        for (int i = 0; i < part.Length; i++) if (part[i] != 0) indexes[i] = Nearest(palette, part[i]);
        Compress(indexes, data);
        return data.ToArray();
    }

    /// <summary>Les 255 couleurs qui trahissent le moins ces pixels : le groupe le plus étalé est coupé en deux, encore et encore. Celle de Windows fait des bandes dans les dégradés.</summary>
    static uint[] Reduce(uint[] part)
    {
        var sums = new Dictionary<int, (double R, double G, double B, int N)>();
        foreach (uint p in part)
        {
            if (p == 0) continue;
            int r = (int)(p >> 16 & 0xFF), g = (int)(p >> 8 & 0xFF), b = (int)(p & 0xFF);
            ref var s = ref System.Runtime.InteropServices.CollectionsMarshal.GetValueRefOrAddDefault(sums, r >> 2 << 12 | g >> 2 << 6 | b >> 2, out _);
            s = (s.R + r, s.G + g, s.B + b, s.N + 1);
        }
        var groups = new PriorityQueue<Group, double>();
        void Add(List<(double[] Color, int N)> cells) { var g = new Group(cells); groups.Enqueue(g, -g.Spread); }
        Add([.. sums.Values.Select(s => (new[] { s.R / s.N, s.G / s.N, s.B / s.N }, s.N))]);
        while (groups.Count < 255 && groups.Peek().Spread > 0)
        {
            var g = groups.Dequeue();
            foreach (var side in g.Cells.GroupBy(c => c.Color[g.Widest] > g.Mean[g.Widest])) Add([.. side]);
        }
        return [.. groups.UnorderedItems.Select(g => g.Element.Mean).Select(m => (uint)Math.Round(m[0]) << 16 | (uint)Math.Round(m[1]) << 8 | (uint)Math.Round(m[2]))];
    }

    sealed class Group
    {
        public readonly List<(double[] Color, int N)> Cells;
        public readonly double[] Mean = new double[3];
        public readonly int Widest;
        public readonly double Spread; // nul si une seule couleur

        public Group(List<(double[] Color, int N)> cells)
        {
            Cells = cells;
            double n = cells.Sum(c => (double)c.N);
            for (int k = 0; k < 3; k++)
            {
                double mean = Mean[k] = cells.Sum(c => c.Color[k] * c.N) / n, spread = cells.Count == 1 ? 0 : cells.Sum(c => (c.Color[k] - mean) * (c.Color[k] - mean) * c.N);
                if (spread > Spread) (Widest, Spread) = (k, spread);
            }
        }
    }

    byte Nearest(uint[] palette, uint color)
    {
        int r = (int)(color >> 16 & 0xFF), g = (int)(color >> 8 & 0xFF), b = (int)(color & 0xFF), cell = r >> 2 << 12 | g >> 2 << 6 | b >> 2;
        if (known[cell]) return cells[cell];
        int best = 0, least = int.MaxValue;
        for (int i = 0; i < palette.Length; i++)
        {
            int dr = (int)(palette[i] >> 16 & 0xFF) - r, dg = (int)(palette[i] >> 8 & 0xFF) - g, db = (int)(palette[i] & 0xFF) - b, away = 3 * dr * dr + 4 * dg * dg + 2 * db * db;
            if (away < least) (best, least) = (i, away);
        }
        known[cell] = true;
        return cells[cell] = (byte)(best + 1);
    }

    /// <summary>LZW, en blocs de 255 octets.</summary>
    static void Compress(byte[] indexes, Stream to)
    {
        const int Clear = 256, End = 257;
        var next = new short[4096 * 256]; // suite connue après une suite et une couleur
        var block = new byte[255];
        int size = 9, count = 258, length = 0, bits = 0;
        uint pending = 0;
        void Emit(int code)
        {
            pending |= (uint)code << bits;
            for (bits += size; bits >= 8; bits -= 8, pending >>= 8) Byte((byte)pending);
        }
        void Byte(byte b)
        {
            block[length++] = b;
            if (length < 255) return;
            to.WriteByte(255); to.Write(block); length = 0;
        }
        to.WriteByte(8);
        Emit(Clear);
        int run = indexes[0];
        for (int i = 1; i < indexes.Length; i++)
        {
            byte c = indexes[i];
            ref short known = ref next[run << 8 | c];
            if (known != 0) { run = known; continue; }
            Emit(run);
            if (count < 4096)
            {
                if (count == 1 << size) size++;
                known = (short)count++;
            }
            else { Emit(Clear); Array.Clear(next); (size, count) = (9, 258); }
            run = c;
        }
        Emit(run);
        if (count == 1 << size && size < 12) size++;
        Emit(End);
        if (bits > 0) Byte((byte)pending);
        if (length > 0) { to.WriteByte((byte)length); to.Write(block, 0, length); }
        to.WriteByte(0);
    }
}
