namespace Crow.Capture;

/// <summary>Rectangle en pixels physiques du bureau virtuel ; coordonnées négatives admises.</summary>
public readonly record struct PixelRect(int X, int Y, int Width, int Height)
{
    public int Right => X + Width;
    public int Bottom => Y + Height;
    public bool IsEmpty => Width <= 0 || Height <= 0;

    public static PixelRect FromEdges(int left, int top, int right, int bottom) => new(left, top, right - left, bottom - top);

    public bool Contains(int x, int y) => x >= X && x < Right && y >= Y && y < Bottom;

    /// <summary>Partie commune, ou un rectangle vide.</summary>
    public PixelRect Intersect(PixelRect o)
    {
        var r = FromEdges(Math.Max(X, o.X), Math.Max(Y, o.Y), Math.Min(Right, o.Right), Math.Min(Bottom, o.Bottom));
        return r.IsEmpty ? default : r;
    }

    /// <summary>Plus petit rectangle contenant les deux ; un rectangle vide ne compte pas.</summary>
    public PixelRect Union(PixelRect o) =>
        IsEmpty ? o : o.IsEmpty ? this : FromEdges(Math.Min(X, o.X), Math.Min(Y, o.Y), Math.Max(Right, o.Right), Math.Max(Bottom, o.Bottom));
}
