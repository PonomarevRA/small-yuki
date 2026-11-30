using System.Buffers;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Text;

namespace SmallYuki.Control.Features.Observability;

/// <summary>Shared wire validation for the two journal query grammars.</summary>
internal static class JournalQueryValidation
{
    private static readonly UTF8Encoding StrictUtf8 = new(false, true);

    /// <summary>Keeps sequences exact and bounded to signed Int64 in both runtimes.</summary>
    internal static bool TrySequence(string value, out long sequence) => long.TryParse(value, NumberStyles.None,
        CultureInfo.InvariantCulture, out sequence) && sequence >= 0 && sequence.ToString(CultureInfo.InvariantCulture) == value;

    /// <summary>Counts Unicode scalars rather than UTF-16 code units and rejects unpaired surrogates.</summary>
    internal static bool ValidScalars(string? value, int maximum)
    {
        if (value is null) return true;
        var position = 0;
        var count = 0;
        while (position < value.Length)
        {
            if (Rune.DecodeFromUtf16(value.AsSpan(position), out _, out var consumed) != OperationStatus.Done || ++count > maximum) return false;
            position += consumed;
        }
        return true;
    }

    /// <summary>Checks percent-decoded bytes before ASP.NET's permissive query decoder can replace invalid UTF-8.</summary>
    internal static bool ValidWireUnicode(string raw)
    {
        var bytes = new List<byte>(raw.Length);
        Span<byte> encoded = stackalloc byte[4];
        for (var position = 0; position < raw.Length; position++)
        {
            if (raw[position] == '%')
            {
                if (position + 2 >= raw.Length || !byte.TryParse(raw.AsSpan(position + 1, 2), NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out var escaped)) return false;
                bytes.Add(escaped); position += 2;
            }
            else if (raw[position] <= 127) bytes.Add((byte)raw[position]);
            else
            {
                if (Rune.DecodeFromUtf16(raw.AsSpan(position), out var rune, out var consumed) != OperationStatus.Done) return false;
                var length = rune.EncodeToUtf8(encoded);
                for (var index = 0; index < length; index++) bytes.Add(encoded[index]);
                position += consumed - 1;
            }
        }
        try { StrictUtf8.GetCharCount(CollectionsMarshal.AsSpan(bytes)); return true; }
        catch (DecoderFallbackException) { return false; }
    }
}
