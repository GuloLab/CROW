using System.Numerics;
using System.Text;
using System.Text.RegularExpressions;
using System.Windows;
using Crow.Capture;

namespace Crow.Write;

public enum SensitiveKind { Email, Phone, Card, Iban, SocialNumber, Address, Secret }

/// <summary>Données sensibles dans un texte lu à l'écran (WRT-24). Une aide, jamais une garantie : un texte mal lu n'est pas reconnu.</summary>
static partial class SensitiveText
{
    const int Around = 3; // pixels ajoutés autour des mots

    /// <param name="lines">Mots d'une image, ligne par ligne.</param>
    /// <returns>Une zone par donnée, en pixels de cette image.</returns>
    public static List<(SensitiveKind Kind, Rect Place)> Find(IEnumerable<IReadOnlyList<TextWord>> lines)
    {
        var found = new List<(SensitiveKind, Rect)>();
        foreach (var words in Rows(lines))
        {
            var text = new StringBuilder();
            var starts = new List<int>();
            foreach (var word in words)
            {
                if (text.Length > 0) text.Append(' ');
                starts.Add(text.Length);
                text.Append(word.Text);
            }
            foreach (var (kind, from, length) in In(text.ToString()))
            {
                var place = Rect.Empty;
                for (int i = 0; i < words.Count; i++)
                    if (starts[i] < from + length && starts[i] + words[i].Text.Length > from) place.Union(words[i].Place); // le mot entier
                if (place.IsEmpty) continue;
                place.Inflate(Around, Around);
                found.Add((kind, new(new Point(Math.Floor(place.Left), Math.Floor(place.Top)), new Point(Math.Ceiling(place.Right), Math.Ceiling(place.Bottom)))));
            }
        }
        return found;
    }

    /// <summary>Windows lit souvent à part un libellé et sa valeur : les remet sur la même ligne, de gauche à droite.</summary>
    static IEnumerable<List<TextWord>> Rows(IEnumerable<IReadOnlyList<TextWord>> lines)
    {
        var rows = new List<(double Middle, double Height, List<TextWord> Words)>();
        foreach (var line in lines.Where(l => l.Count > 0))
        {
            double middle = line.Average(w => w.Place.Y + w.Place.Height / 2), height = line.Max(w => w.Place.Height);
            if (rows.Find(r => Math.Abs(r.Middle - middle) < Math.Min(r.Height, height) / 2) is { Words: { } row }) row.AddRange(line); else rows.Add((middle, height, [.. line]));
        }
        return rows.Select(r => r.Words.OrderBy(w => w.Place.X).ToList());
    }

    /// <summary>Le même texte, où les lettres lues à la place de chiffres le redeviennent : « OO » pour « 00 ». Les chiffres des autres écritures deviennent ceux que les contrôles savent lire.</summary>
    static string Numbers(string line) => LikeNumbers().Replace(string.Concat(line.Select(c => char.IsDigit(c) ? (char)('0' + (int)char.GetNumericValue(c)) : c)), m => m.Value.Any(char.IsAsciiDigit) || m.Length > 1 ? m.Value.Replace('O', '0').Replace('o', '0').Replace('l', '1').Replace('I', '1').Replace('|', '1') : m.Value);

    /// <summary>Données d'une ligne. Les plus précises d'abord : ce qu'elles prennent n'est plus cherché.</summary>
    internal static List<(SensitiveKind Kind, int From, int Length)> In(string line)
    {
        var found = new List<(SensitiveKind Kind, int From, int Length)>();
        string digits = Numbers(line);
        void Look(SensitiveKind kind, Regex shape, Func<string, bool>? valid = null, bool numbers = false, bool shorten = false)
        {
            foreach (Match m in shape.Matches(numbers ? digits : line))
            {
                var part = m.Groups["x"].Success ? m.Groups["x"] : m.Groups[0];
                int length = part.Length;
                while (length > 0 && valid?.Invoke(part.Value[..length]) == false) length = shorten ? part.Value.LastIndexOf(' ', length - 1) : -1; // le mot d'à côté, pris avec : « … 189 BIC »
                if (length > 0 && !found.Exists(f => f.From < part.Index + length && part.Index < f.From + f.Length)) found.Add((kind, part.Index, length));
            }
        }
        Look(SensitiveKind.Email, Email());
        Look(SensitiveKind.Secret, Token());
        Look(SensitiveKind.Secret, Password());
        Look(SensitiveKind.Iban, Iban(), IsIban);
        Look(SensitiveKind.Iban, Iban(), i => IsIban(i) || ByFour().IsMatch(i), numbers: true, shorten: true); // un chiffre mal lu suffit à fausser la clé
        Look(SensitiveKind.SocialNumber, SocialNumber(), IsSocialNumber, numbers: true);
        Look(SensitiveKind.Card, Card(), IsCard, numbers: true);
        Look(SensitiveKind.Card, FourByFour(), numbers: true); // de même
        Look(SensitiveKind.Phone, Phone(), numbers: true);
        Look(SensitiveKind.Address, Address(), a => a.Split('.').All(n => int.Parse(n) < 256), numbers: true);
        return found;
    }

    /// <summary>Clé de Luhn, commune à toutes les cartes.</summary>
    static bool IsCard(string text)
    {
        string digits = string.Concat(text.Where(char.IsAsciiDigit));
        return digits.Length is >= 13 and <= 19 && digits.Distinct().Count() > 1 && digits.Reverse().Select((c, i) => (c - '0') * (i % 2 + 1)).Sum(n => n > 9 ? n - 9 : n) % 10 == 0;
    }

    static bool IsIban(string text)
    {
        string iban = string.Concat(text.Where(char.IsAsciiLetterOrDigit)).ToUpperInvariant();
        return iban.Length is >= 15 and <= 34 && BigInteger.Parse(string.Concat((iban[4..] + iban[..4]).Select(c => char.IsAsciiDigit(c) ? c - '0' : c - 'A' + 10))) % 97 == 1;
    }

    /// <summary>Numéro de sécurité sociale français, avec sa clé.</summary>
    static bool IsSocialNumber(string text)
    {
        string n = string.Concat(text.Where(char.IsAsciiLetterOrDigit)).ToUpperInvariant().Replace("2A", "19").Replace("2B", "18");
        return n.Length == 15 && long.TryParse(n[..13], out long number) && int.TryParse(n[13..], out int key) && 97 - number % 97 == key;
    }

    [GeneratedRegex(@"[\p{L}\d._%+-]+\s?@\s?[\p{L}\d-]+(\s?\.\s?[\p{L}\d-]+)*\s?\.\s?\p{L}{2,}")] private static partial Regex Email();
    [GeneratedRegex(@"\b(sk-[\w-]{16,}|gh[pousr]_\w{20,}|github_pat_\w{20,}|glpat-[\w-]{16,}|xox[abprs]-[\w-]{10,}|AKIA[A-Z\d]{16}|AIza[\w-]{30,}|eyJ[\w-]{8,}\.[\w-]+\.?[\w-]*)")] private static partial Regex Token();
    [GeneratedRegex(@"\b(mots? de passe|password|passwd|pwd|passphrase|code secret|cl[ée] (api|secr[èe]te|priv[ée]e)|api[ _-]?key|secret|token|jeton)\s*[:=]\s*(?<x>\S.*)$", RegexOptions.IgnoreCase)] private static partial Regex Password();
    [GeneratedRegex(@"\b[A-Z]{2}\d{2}(\s?[A-Z\d]{2,4}){3,8}\b")] private static partial Regex Iban();
    [GeneratedRegex(@"(?<![\d.,])\d(?:[ -]?\d){12,18}(?![\d])")] private static partial Regex Card();
    [GeneratedRegex(@"(?<![\d.,-])\d{4}([ -])\d{4}\1\d{4}\1\d{4}(?![\d-])")] private static partial Regex FourByFour();
    [GeneratedRegex(@"^[A-Z]{2}\d{2}( [A-Z\d]{4}){3,7}( [A-Z\d]{1,3})?$")] private static partial Regex ByFour();
    [GeneratedRegex(@"(?<![\p{L}\d])[\dOoIl|]+(?![\p{L}\d])")] private static partial Regex LikeNumbers();
    [GeneratedRegex(@"\b[12]\s?\d{2}\s?[01]\d\s?(\d{2}|2[AB])\s?\d{3}\s?\d{3}\s?\d{2}\b")] private static partial Regex SocialNumber();
    [GeneratedRegex(@"(?<![\d.,])(\+\d{1,3}[ .-]?(\(0\)[ .-]?)?\d([ .-]?\d){7,11}|0[1-9]([ .-]?\d{2}){4})(?![\d])")] private static partial Regex Phone();
    [GeneratedRegex(@"(?<![\d.])\d{1,3}(\.\d{1,3}){3}(?![\d.])")] private static partial Regex Address();
}
