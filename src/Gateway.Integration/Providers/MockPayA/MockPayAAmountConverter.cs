namespace Gateway.Integration.Providers.MockPayA;

/// <summary>
/// <c>decimal</c> major units ↔ MockPay A integer minor units (satang, ×100).
/// Values are normalised with <see cref="MidpointRounding.ToEven"/> to two places, but anything that would
/// change value in doing so (more than two significant decimals) is rejected, never silently truncated.
/// </summary>
public static class MockPayAAmountConverter
{
    private static readonly decimal MaxMajorUnits = long.MaxValue / 100m;

    public static bool TryToWire(decimal amount, out long minorUnits, out string? error)
    {
        minorUnits = 0;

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

        // Check before multiplying: decimal * 100 can overflow decimal itself.
        if (rounded > MaxMajorUnits)
        {
            error = "Amount is too large.";
            return false;
        }

        minorUnits = decimal.ToInt64(rounded * 100m);
        error = null;
        return true;
    }

    public static long ToWire(decimal amount) =>
        TryToWire(amount, out var minorUnits, out var error)
            ? minorUnits
            : throw new ArgumentOutOfRangeException(nameof(amount), amount, error);

    public static decimal FromWire(long minorUnits) => minorUnits / 100m;
}
