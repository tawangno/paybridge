using FluentAssertions;
using Platform.Admin.Services;

namespace Platform.Admin.Tests;

public class PagedResultTests
{
    private static IReadOnlyList<int> Rows(int count) => Enumerable.Range(0, count).ToList();

    [Fact]
    public void Exact_total_drives_the_page_count()
    {
        var last = new PagedResult<int>(Rows(5), Page: 3, PageSize: 25, TotalCount: 55);

        last.PageCount.Should().Be(3);
        last.HasNext.Should().BeFalse();
        (last with { Page = 2, Items = Rows(25) }).HasNext.Should().BeTrue();
    }

    [Fact]
    public void Capped_total_keeps_paging_while_pages_are_full()
    {
        var capped = new PagedResult<int>(Rows(25), Page: 400, PageSize: 25, TotalCount: AdminOperations.CountCap, TotalIsCapped: true);

        capped.HasNext.Should().BeTrue("there are more rows than the count reports");
        (capped with { Items = Rows(7) }).HasNext.Should().BeFalse("a short page is the last one");
    }
}
