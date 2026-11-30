using System.Globalization;
using System.Text;
using Platform.Core.Cache;

namespace Platform.Worker;

public static class ConsistencyCheckOutput
{
    public static string Format(ConsistencyReport report)
    {
        ArgumentNullException.ThrowIfNull(report);

        if (!report.RedisAvailable)
        {
            return "consistency-check: Redis is not available; nothing to compare.";
        }

        var text = new StringBuilder()
            .Append(CultureInfo.InvariantCulture, $"consistency-check: {report.TenantsChecked} tenants in DB, {report.CachedEntries} cache entries, {report.Differences.Count} differences")
            .AppendLine();
        foreach (var difference in report.Differences)
        {
            text.Append(CultureInfo.InvariantCulture, $"  {difference.Kind,-9} {difference.Key}  {difference.Detail}").AppendLine();
        }

        return text.ToString().TrimEnd();
    }
}
