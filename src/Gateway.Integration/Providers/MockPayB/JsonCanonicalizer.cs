using System.Globalization;
using System.Text;
using System.Text.Json;

namespace Gateway.Integration.Providers.MockPayB;

/// <summary>
/// JSON Canonicalization Scheme (RFC 8785): no whitespace, members sorted by UTF-16 code units,
/// minimal string escaping, numbers in ECMAScript shortest round-trip form. Pure, no I/O.
/// </summary>
public static class JsonCanonicalizer
{
    /// <summary>Throws <see cref="JsonException"/> for invalid JSON, trailing content or duplicate keys.</summary>
    public static byte[] Canonicalize(ReadOnlySpan<byte> utf8Json)
    {
        using var document = JsonDocument.Parse(utf8Json.ToArray());
        var builder = new StringBuilder();
        WriteValue(document.RootElement, builder);
        return Encoding.UTF8.GetBytes(builder.ToString());
    }

    public static string Canonicalize(string json)
    {
        ArgumentNullException.ThrowIfNull(json);
        return Encoding.UTF8.GetString(Canonicalize(Encoding.UTF8.GetBytes(json)));
    }

    private static void WriteValue(JsonElement element, StringBuilder builder)
    {
        switch (element.ValueKind)
        {
            case JsonValueKind.Object:
                WriteObject(element, builder);
                return;
            case JsonValueKind.Array:
                builder.Append('[');
                var index = 0;
                foreach (var item in element.EnumerateArray())
                {
                    if (index++ > 0)
                    {
                        builder.Append(',');
                    }

                    WriteValue(item, builder);
                }

                builder.Append(']');
                return;
            case JsonValueKind.String:
                WriteString(element.GetString()!, builder);
                return;
            case JsonValueKind.Number:
                builder.Append(FormatNumber(element.GetDouble()));
                return;
            case JsonValueKind.True:
                builder.Append("true");
                return;
            case JsonValueKind.False:
                builder.Append("false");
                return;
            default:
                builder.Append("null");
                return;
        }
    }

    private static void WriteObject(JsonElement element, StringBuilder builder)
    {
        var properties = element.EnumerateObject().ToList();
        properties.Sort(static (a, b) => string.CompareOrdinal(a.Name, b.Name));

        builder.Append('{');
        for (var i = 0; i < properties.Count; i++)
        {
            if (i > 0)
            {
                if (properties[i].Name == properties[i - 1].Name)
                {
                    throw new JsonException($"Duplicate property '{properties[i].Name}'.");
                }

                builder.Append(',');
            }

            WriteString(properties[i].Name, builder);
            builder.Append(':');
            WriteValue(properties[i].Value, builder);
        }

        builder.Append('}');
    }

    private static void WriteString(string value, StringBuilder builder)
    {
        builder.Append('"');
        foreach (var c in value)
        {
            _ = c switch
            {
                '"' => builder.Append("\\\""),
                '\\' => builder.Append("\\\\"),
                '\b' => builder.Append("\\b"),
                '\f' => builder.Append("\\f"),
                '\n' => builder.Append("\\n"),
                '\r' => builder.Append("\\r"),
                '\t' => builder.Append("\\t"),
                < ' ' => builder.Append("\\u").Append(((int)c).ToString("x4", CultureInfo.InvariantCulture)),
                _ => builder.Append(c),
            };
        }

        builder.Append('"');
    }

    /// <summary>ECMAScript Number::toString for a finite double.</summary>
    internal static string FormatNumber(double value)
    {
        if (!double.IsFinite(value))
        {
            throw new JsonException("Only finite numbers can be canonicalized.");
        }

        if (value == 0d)
        {
            return "0";
        }

        // "R" gives the shortest round-trip digits; split into significant digits and decimal exponent.
        var text = Math.Abs(value).ToString("R", CultureInfo.InvariantCulture);
        var exponentAt = text.IndexOf('E', StringComparison.Ordinal);
        var exponent = exponentAt < 0 ? 0 : int.Parse(text.AsSpan(exponentAt + 1), NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture);
        var mantissa = exponentAt < 0 ? text : text[..exponentAt];
        var dotAt = mantissa.IndexOf('.', StringComparison.Ordinal);
        var digits = dotAt < 0 ? mantissa : mantissa.Remove(dotAt, 1);
        var n = (dotAt < 0 ? mantissa.Length : dotAt) + exponent;

        var trimmed = digits.TrimStart('0');
        n -= digits.Length - trimmed.Length;
        digits = trimmed.TrimEnd('0');
        var k = digits.Length;

        string result;
        if (k <= n && n <= 21)
        {
            result = digits + new string('0', n - k);
        }
        else if (n is > 0 and <= 21)
        {
            result = $"{digits[..n]}.{digits[n..]}";
        }
        else if (n is > -6 and <= 0)
        {
            result = "0." + new string('0', -n) + digits;
        }
        else
        {
            var e = n - 1;
            var mantissaText = k == 1 ? digits : $"{digits[0]}.{digits[1..]}";
            result = $"{mantissaText}e{(e < 0 ? '-' : '+')}{Math.Abs(e).ToString(CultureInfo.InvariantCulture)}";
        }

        return value < 0 ? "-" + result : result;
    }
}
