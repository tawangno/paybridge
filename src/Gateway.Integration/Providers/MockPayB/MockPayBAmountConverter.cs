using System.Globalization;
using System.Text.RegularExpressions;

namespace Gateway.Integration.Providers.MockPayB;

/// <summary>
/// <c>decimal</c> ↔ MockPay B two-decimal strings ("150.00"). Normalises with
/// <see cref="MidpointRounding.ToEven"/> but rejects values with more than two significant decimals.
/// </summary>
public static partial class MockPayBAmountConverter
{
    /// <summary>Largest amount accepted on the wire (16 integer digits).</summary>
    public const decimal MaxAmount = 9_999_999_999_999_999.99m;

    public static bool TryToWire(decimal amount, out string wire, out string? error)
    {
        wire = string.Empty;

        if (amount <= 0)
        {
            error = "Amount must be greater than zero.";
            return false;
        }

        var rounded = Math.Round(amount, 2, MidpointRounding.ToEven);
        if (rounded != amount)
        {
            error = "Amount must have at most two decimal places.";
            return false;
        }

        if (rounded > MaxAmount)
        {
            error = "Amount is too large.";
            return false;
        }

        wire = rounded.ToString("0.00", CultureInfo.InvariantCulture);
        error = null;
        return true;
    }

    public static string ToWire(decimal amount) =>
        TryToWire(amount, out var wire, out var error)
            ? wire
            : throw new ArgumentOutOfRangeException(nameof(amount), amount, error);

    /// <summary>Strict parse: digits, a dot and exactly two decimals; no sign, exponent or spaces.</summary>
    public static bool TryFromWire(string? wire, out decimal amount)
    {
        amount = 0;
        return wire is not null &&
               WireFormat().IsMatch(wire) &&
               decimal.TryParse(wire, NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out amount);
    }

    [GeneratedRegex(@"^(0|[1-9][0-9]{0,15})\.[0-9]{2}$", RegexOptions.CultureInvariant)]
    private static partial Regex WireFormat();
}
