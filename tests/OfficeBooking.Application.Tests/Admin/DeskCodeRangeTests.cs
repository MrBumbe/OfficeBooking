using OfficeBooking.Application.Admin.Locations;

namespace OfficeBooking.Application.Tests.Admin;

public class DeskCodeRangeTests
{
    [Theory]
    [InlineData("A01-A20", "A01", "A20", 20)]
    [InlineData("a01-a03", "A01", "A03", 3)]        // case-insensitive, upper-cased
    [InlineData("A01-03", "A01", "A03", 3)]         // prefix not repeated
    [InlineData("A01 – A04", "A01", "A04", 4)]      // en dash + spaces
    [InlineData("A1-A12", "A1", "A12", 12)]         // width of the first number (no padding)
    [InlineData("3-A001-3-A003", "3-A001", "3-A003", 3)] // prefix containing a dash
    [InlineData("101-105", "101", "105", 5)]        // no prefix
    [InlineData("B7-B7", "B7", "B7", 1)]
    public void TryExpand_ValidRanges(string range, string first, string last, int count)
    {
        Assert.True(DeskCodeRange.TryExpand(range, out var codes, out var error), error);

        Assert.Equal(count, codes.Count);
        Assert.Equal(first, codes[0]);
        Assert.Equal(last, codes[^1]);
        Assert.Equal(codes.Count, codes.Distinct().Count());
    }

    [Fact]
    public void TryExpand_PadsToTheWidthOfTheFirstNumber()
    {
        Assert.True(DeskCodeRange.TryExpand("A08-A11", out var codes, out _));

        Assert.Equal(["A08", "A09", "A10", "A11"], codes);
    }

    [Theory]
    [InlineData(null, "Enter a range")]
    [InlineData("", "Enter a range")]
    [InlineData("A01", "Enter a range")]                 // single code
    [InlineData("A01-B05", "Enter a range")]             // different prefixes
    [InlineData("A01-A", "Enter a range")]
    [InlineData("A 01-A05", "Enter a range")]            // whitespace in the prefix
    [InlineData("A10-A01", "must not be lower")]
    [InlineData("A001-A101", "At most 100")]
    [InlineData("A1234567-A1234568", "at most 6 digits")]
    public void TryExpand_RejectsInvalidRanges(string? range, string expectedError)
    {
        Assert.False(DeskCodeRange.TryExpand(range, out var codes, out var error));

        Assert.Empty(codes);
        Assert.Contains(expectedError, error, StringComparison.Ordinal);
    }

    [Fact]
    public void TryExpand_AcceptsExactlyTheMaximum()
    {
        Assert.True(DeskCodeRange.TryExpand("D001-D100", out var codes, out _));

        Assert.Equal(DeskCodeRange.MaxCount, codes.Count);
    }
}
