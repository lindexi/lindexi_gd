using System.Globalization;
using System.Numerics;

namespace GraphStudio;

internal readonly record struct NameSequence(string Prefix, int Width, char Alphabet, BigInteger Value)
{
    internal static bool TryParse(string text, out NameSequence sequence)
    {
        sequence = default;
        if (string.IsNullOrWhiteSpace(text)) return false;

        int split = text.Length;
        while (split > 0 && char.IsAsciiDigit(text[split - 1])) split--;
        if (split < text.Length && BigInteger.TryParse(text.AsSpan(split), NumberStyles.None, CultureInfo.InvariantCulture, out var number))
        {
            sequence = new(text[..split], text.Length - split, '\0', number);
            return true;
        }

        char first = char.IsAsciiLetterUpper(text[0]) ? 'A' : 'a';
        BigInteger value = 0;
        foreach (char c in text)
        {
            int digit = c - first + 1;
            if (digit is < 1 or > 26) return false;
            value = value * 26 + digit;
        }

        sequence = new(string.Empty, 0, first, value);
        return true;
    }

    internal string At(BigInteger offset)
    {
        var number = Value + offset;
        if (Alphabet == '\0')
            return Prefix + number.ToString(CultureInfo.InvariantCulture).PadLeft(Width, '0');

        var characters = new List<char>();
        while (number > 0)
        {
            number = BigInteger.DivRem(number - 1, 26, out var digit);
            characters.Add((char)(Alphabet + (int)digit));
        }
        characters.Reverse();
        return new string(characters.ToArray());
    }
}
