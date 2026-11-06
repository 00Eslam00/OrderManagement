using BuildingBlocks.Application.Paging;

namespace BuildingBlocks.Application.Tests;

public sealed class PagedResultTests
{
    [Theory]
    [InlineData(0, 10, 0)]
    [InlineData(1, 10, 1)]
    [InlineData(10, 10, 1)]
    [InlineData(11, 10, 2)]
    public void Total_pages_rounds_up(int totalCount, int pageSize, int expectedPages)
    {
        new PagedResult<int>([], 1, pageSize, totalCount).TotalPages.ShouldBe(expectedPages);
    }

    [Fact]
    public void Knows_whether_there_is_a_next_page()
    {
        new PagedResult<int>([], 1, 10, 11).HasNextPage.ShouldBeTrue();
        new PagedResult<int>([], 2, 10, 11).HasNextPage.ShouldBeFalse();
    }
}
