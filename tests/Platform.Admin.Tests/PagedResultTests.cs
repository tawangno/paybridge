using FluentAssertions;
using Platform.Admin.Services;

namespace Platform.Admin.Tests;

public class PagedResultTests
{
    private static IReadOnlyList<int> Rows(int count) => Enumerable.Range(0, count).ToList();

    [Fact]
    public void Page_count_comes_from_the_total_and_next_from_the_cursor()
    {
        var page = new PagedResult<int>(Rows(25), PageSize: 25, TotalCount: 55, NextCursor: "c");

        page.PageCount.Should().Be(3);
        page.HasNext.Should().BeTrue();
        (page with { NextCursor = null }).HasNext.Should().BeFalse();
    }

    [Fact]
    public void Cursor_round_trips_and_rejects_garbage()
    {
        var createdAt = new DateTimeOffset(2026, 12, 1, 5, 30, 0, 123, TimeSpan.Zero);
        var id = Guid.CreateVersion7(createdAt);

        TransactionCursor.TryParse(TransactionCursor.Format(createdAt, id), out var at, out var parsedId).Should().BeTrue();
        at.Should().Be(createdAt);
        parsedId.Should().Be(id);
        foreach (var bad in new[] { null, "", "x.y", "123", "-1." + id.ToString("N"), "99999999999999999999." + id.ToString("N") })
        {
            TransactionCursor.TryParse(bad, out _, out _).Should().BeFalse(bad);
        }
    }
}
