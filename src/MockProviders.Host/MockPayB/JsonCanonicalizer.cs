using System.Globalization;
using System.Text;
using System.Text.Json;

namespace MockProviders.Host.MockPayB;

/// <summary>
/// JSON Canonicalization Scheme (RFC 8785): no insignificant whitespace, object members sorted by
/// UTF-16 code units, minimal string escaping, numbers in ECMAScript shortest round-trip form.
/// </summary>
public static class JsonCanonicalizer
{
    /// <summary>Canonicalizes UTF-8 JSON. Throws <see cref="JsonException"/> for invalid or duplicate-key input.</summary>
    public static byte[] Canonicalize(ReadOnlySpan<byte> utf8Json)
    {
        // Parse (not ParseValue) so trailing content after the root value is rejected.
        using var document = JsonDocument.Parse(utf8Json.ToArray());
        var builder = new StringBuilder();
        Write(document.RootElement, builder);
        return Encoding.UTF8.GetBytes(builder.ToString());
    }

    public static string CanonicalizeToString(string json) =>
        Encoding.UTF8.GetString(Canonicalize(Encoding.UTF8.GetBytes(json)));

    private static void Write(JsonElement element, StringBuilder builder)
    {
        switch (element.ValueKind)
        {
            case JsonValueKind.Object:
                WriteObject(element, builder);
                break;
            case JsonValueKind.Array:
                builder.Append('[');
                var first = true;
                foreach (var item in element.EnumerateArray())
                {
                    if (!first)
                    {
                        builder.Append(',');
                    }

                    Write(item, builder);
                    first = false;
                }

                builder.Append(']');
                break;
            case JsonValueKind.String:
                WriteString(element.GetString()!, builder);
                break;
            case JsonValueKind.Number:
                builder.Append(FormatNumber(element.GetDouble()));
                break;
            case JsonValueKind.True:
                builder.Append("true");
                break;
            case JsonValueKind.False:
                builder.Append("false");
                break;
            case JsonValueKind.Null:
                builder.Append("null");
                break;
            default:
                throw new JsonException($"Unsupported JSON value kind {element.ValueKind}.");
        }
    }

    private static void WriteObject(JsonElement element, StringBuilder builder)
    {
        var members = new List<JsonProperty>();
        var names = new HashSet<string>(StringComparer.Ordinal);
        foreach (var property in element.EnumerateObject())
        {
            if (!names.Add(property.Name))
            {
                throw new JsonException($"Duplicate property name '{property.Name}'.");
            }

            members.Add(property);
        }

        // string.CompareOrdinal compares UTF-16 code units, exactly as RFC 8785 §3.2.3 requires.
        members.Sort(static (a, b) => string.CompareOrdinal(a.Name, b.Name));

        builder.Append('{');
        for (var i = 0; i < members.Count; i++)
        {
            if (i > 0)
            {
                builder.Append(',');
            }

            WriteString(members[i].Name, builder);
            builder.Append(':');
            Write(members[i].Value, builder);
        }

        builder.Append('}');
    }

    private static void WriteString(string value, StringBuilder builder)
    {
        builder.Append('"');
        foreach (var c in value)
        {
            switch (c)
            {
                case '"':
                    builder.Append("\\\"");
                    break;
                case '\\':
                    builder.Append("\\\\");
                    break;
                case '\b':
                    builder.Append("\\b");
                    break;
                case '\f':
                    builder.Append("\\f");
                    break;
                case '\n':
                    builder.Append("\\n");
                    break;
                case '\r':
                    builder.Append("\\r");
                    break;
                case '\t':
                    builder.Append("\\t");
                    break;
                case < ' ':
                    builder.Append("\\u").Append(((int)c).ToString("x4", CultureInfo.InvariantCulture));
                    break;
                default:
                    builder.Append(c);
                    break;
            }
        }

        builder.Append('"');
    }

    /// <summary>ECMAScript Number::toString for finite doubles (RFC 8785 §3.2.2.3).</summary>
    internal static string FormatNumber(double value)
    {
        if (!double.IsFinite(value))
        {
            throw new JsonException("NaN and Infinity are not valid JSON numbers.");
        }

        if (value == 0)
        {
            return "0"; // also covers -0
        }

        var sign = value < 0 ? "-" : string.Empty;

        // .NET Core 3.0+ "R" yields the shortest round-trippable digits; re-layout them per ECMAScript.
        var roundTrip = Math.Abs(value).ToString("R", CultureInfo.InvariantCulture);
        var exponentIndex = roundTrip.IndexOf('E', StringComparison.Ordinal);
        var mantissa = exponentIndex < 0 ? roundTrip : roundTrip[..exponentIndex];
        var exponent = exponentIndex < 0 ? 0 : int.Parse(roundTrip[(exponentIndex + 1)..], NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture);

        var dot = mantissa.IndexOf('.', StringComparison.Ordinal);
        var digits = dot < 0 ? mantissa : mantissa.Remove(dot, 1);
        var pointPosition = (dot < 0 ? mantissa.Length : dot) + exponent;

        var leadingZeros = digits.Length - digits.TrimStart('0').Length;
        digits = digits[leadingZeros..].TrimEnd('0');
        pointPosition -= leadingZeros;

        // value = 0.digits × 10^n, with k significant digits (ECMAScript notation).
        var k = digits.Length;
        var n = pointPosition;

        string body;
        if (k <= n && n <= 21)
        {
            body = digits + new string('0', n - k);
        }
        else if (0 < n && n <= 21)
        {
            body = digits[..n] + "." + digits[n..];
        }
        else if (-6 < n && n <= 0)
        {
            body = "0." + new string('0', -n) + digits;
        }
        else
        {
            var e = n - 1;
            var exponentText = (e < 0 ? "-" : "+") + Math.Abs(e).ToString(CultureInfo.InvariantCulture);
            body = k == 1
                ? digits + "e" + exponentText
                : digits[..1] + "." + digits[1..] + "e" + exponentText;
        }

        return sign + body;
    }
}
