using System.Windows.Media.Imaging;

namespace Crow.Capture;

public enum ScrollEnd
{
    /// <summary>Bas de la page atteint.</summary>
    Bottom,
    /// <summary>Arrêté par l'utilisateur.</summary>
    Stopped,
    /// <summary>Suite introuvable : seule la partie assemblée est rendue.</summary>
    Lost,
    /// <summary>Image la plus haute que CROW sait garder.</summary>
    Full,
}

/// <summary>Fait défiler une page et l'assemble (CAP-12). Si l'utilisateur l'a choisi, dès qu'il reprend la souris, ou si rien ne bouge, c'est lui qui fait défiler.</summary>
/// <param name="see">Image de la zone à cet instant.</param>
/// <param name="wheel">Tourne la molette de ce nombre de crans vers le bas, ou vers le haut ; faux si l'utilisateur a repris la souris.</param>
public sealed class ScrollCapture(BitmapSource first, Func<BitmapSource> see, Func<int, bool> wheel)
{
    const int Search = 21; // essais pour retrouver la suite, chacun d'un tiers de zone environ

    readonly Stitcher stitcher = new(new(first));
    readonly int view = first.PixelHeight; // lu ici : l'image peut n'accepter que son fil
    volatile bool stopping, auto = true, astray;

    public int Height => stitcher.Height;
    /// <summary>CROW fait défiler ; sinon, c'est à l'utilisateur.</summary>
    public bool Auto { get => auto; init => auto = value; }
    /// <summary>Défilement à la main : l'image actuelle ne se raccorde pas, il faut revenir un peu en arrière.</summary>
    public bool Astray => astray;

    /// <summary>Temps laissé à la page pour réagir à la molette. Raccourci par les essais.</summary>
    internal int Pause { get; init; } = 120;

    public void Stop() => stopping = true;

    /// <summary>Bloque jusqu'à la fin : à lancer hors du fil d'interface.</summary>
    public (BitmapSource Image, ScrollEnd End) Run()
    {
        var end = Scroll();
        return (stitcher.Result(), end);
    }

    ScrollEnd Scroll()
    {
        int notches = 1, still = 0, lost = 0;
        bool back = false; // on remonte vers ce qui est déjà pris
        while (!stopping)
        {
            if (stitcher.IsFull) return ScrollEnd.Full;
            if (!auto)
            {
                astray = stitcher.Add(new(see())) is null;
                Thread.Sleep(Pause / 4);
                continue;
            }
            if (still == 0 && !wheel(back ? -notches : notches)) { auto = false; continue; }
            switch (stitcher.Add(Settled()))
            {
                case null: // trop loin d'un coup, parfois parce que l'utilisateur tourne aussi la molette
                    if (++lost > Search) return ScrollEnd.Lost;
                    (back, still) = (true, 0);
                    break;
                case < 0: // remontée au-dessus de ce qui est pris : il suffit de redescendre
                    if (++lost > Search) return ScrollEnd.Lost;
                    (back, still) = (false, 0);
                    break;
                case 0 when back: // revenu sans avoir croisé la suite, comme après un grand blanc : cran par cran, trois fois au plus
                    if ((lost += Search / 3) > Search) return ScrollEnd.Lost;
                    (back, notches) = (false, 1);
                    break;
                case 0:
                    if (++still < 3) break; // page lente à répondre
                    if (stitcher.Height > view) return ScrollEnd.Bottom;
                    auto = false; // rien n'a bougé : fenêtre d'administrateur, ou qui ignore la molette
                    break;
                case int rows:
                    if (!back) notches = Math.Clamp((int)(Math.Min(view, stitcher.Moving) * 0.35 * notches / rows), 1, 10); // un bon recouvrement reste visible, dans ce qui défile
                    (still, lost, back) = (0, 0, false);
                    break;
            }
        }
        return ScrollEnd.Stopped;
    }

    /// <summary>Attend la fin de l'animation : deux images de suite identiques. Une page toujours animée est prise telle quelle.</summary>
    Stitcher.Frame Settled()
    {
        Thread.Sleep(Pause);
        var last = new Stitcher.Frame(see());
        for (int i = 0; i < 8 && !stopping; i++)
        {
            Thread.Sleep(Pause / 3);
            var next = new Stitcher.Frame(see());
            if (next.SameAs(last)) break;
            last = next;
        }
        return last;
    }
}
