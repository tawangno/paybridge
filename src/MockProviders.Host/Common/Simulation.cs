namespace MockProviders.Host.Common;

/// <summary>
/// How each <see cref="SimulateMode"/> behaves. In every mode the transaction is recorded first, so a
/// client that lost or could not read the response can still find it by reference:
/// <list type="bullet">
/// <item><c>success</c>: normal response, one callback after the callback delay.</item>
/// <item><c>timeout</c>: response held for the simulated timeout; settles to SUCCESS without a callback,
/// so the client has to recover by querying.</item>
/// <item><c>malformed</c>: HTTP 200 with a truncated JSON body; one callback.</item>
/// <item><c>accepted_incomplete</c>: HTTP 200 without <c>transactionId</c>; one callback.</item>
/// <item><c>duplicate_callback</c>: normal response, the same callback delivered twice.</item>
/// </list>
/// </summary>
public static class Simulation
{
    /// <summary>Body returned by <c>malformed</c>: starts like a valid response but is cut off.</summary>
    public const string MalformedBody = """{"code":"0000","message":"OK","transactionId":""";

    public static int CallbackDeliveries(SimulateMode mode) => mode switch
    {
        SimulateMode.Timeout => 0,
        SimulateMode.DuplicateCallback => 2,
        _ => 1,
    };

    public static bool IncludeTransactionId(SimulateMode mode) => mode != SimulateMode.AcceptedIncomplete;

    public static IResult MalformedResponse() =>
        Results.Text(MalformedBody, "application/json", statusCode: StatusCodes.Status200OK);

    /// <summary>Holds the response for <c>timeout</c>. Returns false when the client gave up first.</summary>
    public static async Task<bool> HoldIfTimeoutAsync(
        SimulateMode mode,
        TimeSpan simulatedTimeout,
        TimeProvider timeProvider,
        CancellationToken requestAborted)
    {
        if (mode != SimulateMode.Timeout)
        {
            return true;
        }

        try
        {
            await Task.Delay(simulatedTimeout, timeProvider, requestAborted);
            return true;
        }
        catch (OperationCanceledException) when (requestAborted.IsCancellationRequested)
        {
            return false;
        }
    }
}
