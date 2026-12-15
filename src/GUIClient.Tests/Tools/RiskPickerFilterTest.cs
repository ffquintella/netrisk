using GUIClient.Tools;
using Xunit;

namespace GUIClient.Tests.Tools;

public class RiskPickerFilterTest
{
    [Theory]
    [InlineData("123", true)]
    [InlineData("#123", true)]
    [InlineData(" #12 ", true)]
    [InlineData("acesso", true)]
    [InlineData("ACESSO", true)]
    [InlineData("", true)]
    [InlineData(null, true)]
    [InlineData("999", false)]
    [InlineData("#", true)]
    [InlineData("zzz", false)]
    public void FilterMatchesSubjectOrId(string? filter, bool expected) =>
        Assert.Equal(expected, RiskPickerFilter.Matches(123, "Acesso indevido", filter));

    [Fact]
    public void LabelLeadsWithTheId() =>
        Assert.StartsWith("#42 · ", RiskPickerFilter.Label(42, "Title"));
}
