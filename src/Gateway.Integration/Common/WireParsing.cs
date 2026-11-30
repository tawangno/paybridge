using System.Text;
using System.Text.Json;
using Gateway.Integration.Abstractions;

namespace Gateway.Integration.Common;

/// <summary>Parsing helpers shared by providers. All are total: they report failure instead of throwing.</summary>
internal static class WireParsing
{
    /// <summary>
    /// Reads a flat JSON object into string fields (numbers keep their raw text, null stays null).
    /// Fails on non-objects, nested values or duplicate keys.
    /// </summary>
    public static bool TryReadFlatJson(byte[] body, out Dictionary<string, string?> fields)
    {
        fields = new Dictionary<string, string?>(StringComparer.Ordinal);
        try
        {
            using var document = JsonDocument.Parse(body);
            if (document.RootElement.ValueKind != JsonValueKind.Object)
            {
                return false;
            }

            foreach (var property in document.RootElement.EnumerateObject())
            {
                string? value;
                switch (property.Value.ValueKind)
                {
                    case JsonValueKind.String:
                        value = property.Value.GetString();
                        break;
                    case JsonValueKind.Number:
                        value = property.Value.GetRawText();
                        break;
                    case JsonValueKind.True:
                        value = "true";
                        break;
                    case JsonValueKind.False:
                        value = "false";
                        break;
                    case JsonValueKind.Null:
                        value = null;
                        break;
                    default:
                        return false;
                }

                if (!fields.TryAdd(property.Name, value))
                {
                    return false;
                }
            }

            return true;
        }
        catch (JsonException)
        {
            return false;
        }
    }

    /// <summary>Parses <c>application/x-www-form-urlencoded</c>; fails on duplicate keys or bad encoding.</summary>
    public static bool TryReadForm(byte[] body, out Dictionary<string, string> fields)
    {
        fields = new Dictionary<string, string>(StringComparer.Ordinal);
        string text;
        try
        {
            text = new UTF8Encoding(false, throwOnInvalidBytes: true).GetString(body);
        }
        catch (DecoderFallbackException)
        {
            return false;
        }

        foreach (var pair in text.Split('&', StringSplitOptions.RemoveEmptyEntries))
        {
            var separator = pair.IndexOf('=', StringComparison.Ordinal);
            var key = Decode(separator < 0 ? pair : pair[..separator]);
            var value = separator < 0 ? string.Empty : Decode(pair[(separator + 1)..]);
            if (key.Length == 0 || !fields.TryAdd(key, value))
            {
                return false;
            }
        }

        return true;

        static string Decode(string value) => Uri.UnescapeDataString(value.Replace('+', ' '));
    }

    /// <summary>(code, message) from a provider error body, or nulls if it is not one.</summary>
    public static (string? Code, string? Message) ReadErrorBody(byte[] body)
    {
        if (!TryReadFlatJson(body, out var fields))
        {
            return (null, null);
        }

        return (fields.GetValueOrDefault("code"), fields.GetValueOrDefault("message"));
    }

    public static ProviderTransactionStatus MapStatus(string? raw) => raw switch
    {
        "PENDING" => ProviderTransactionStatus.Pending,
        "SUCCESS" => ProviderTransactionStatus.Succeeded,
        "FAILED" => ProviderTransactionStatus.Failed,
        _ => ProviderTransactionStatus.Unknown,
    };

    public static bool TryMapKind(string? raw, out TransactionKind kind)
    {
        (var ok, kind) = raw switch
        {
            "payment" => (true, TransactionKind.Payment),
            "payout" => (true, TransactionKind.Payout),
            _ => (false, TransactionKind.Payment),
        };
        return ok;
    }

    public static bool IsCurrency(string? value) => value is { Length: 3 } && value.All(char.IsAsciiLetterUpper);
}
