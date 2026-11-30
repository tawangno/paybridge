namespace MockProviders.Host.Common;

/// <summary>Behaviour selected by the <c>simulate</c> request field.</summary>
public enum SimulateMode
{
    Success,
    Timeout,
    Malformed,
    AcceptedIncomplete,
    DuplicateCallback,
}

public static class SimulateModeParser
{
    public const string AllowedValues = "success, timeout, malformed, accepted_incomplete, duplicate_callback";

    /// <summary>Parses the wire value; an absent or empty value means <see cref="SimulateMode.Success"/>.</summary>
    public static bool TryParse(string? value, out SimulateMode mode)
    {
        (var ok, mode) = value switch
        {
            null or "" or "success" => (true, SimulateMode.Success),
            "timeout" => (true, SimulateMode.Timeout),
            "malformed" => (true, SimulateMode.Malformed),
            "accepted_incomplete" => (true, SimulateMode.AcceptedIncomplete),
            "duplicate_callback" => (true, SimulateMode.DuplicateCallback),
            _ => (false, SimulateMode.Success),
        };
        return ok;
    }
}
