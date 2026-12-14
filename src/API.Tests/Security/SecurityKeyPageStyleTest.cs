using System.Text.RegularExpressions;
using API.Security;
using Xunit;

namespace API.Tests.Security;

/// <summary>
/// The ceremony page hides and shows elements with the <c>hidden</c> attribute. An author rule such as
/// <c>label { display: block }</c> beats the browser's own <c>[hidden]</c> rule, so without an explicit override the
/// key-name field stayed on screen after registration failed and the page looked stuck.
/// </summary>
public class SecurityKeyPageStyleTest
{
    [Fact]
    public void Css_KeepsHiddenElementsHidden_EvenWhenARuleSetsTheirDisplay()
    {
        Assert.Matches(new Regex(@"\[hidden\]\s*\{[^}]*display:\s*none\s*!important", RegexOptions.IgnoreCase), SecurityKeyPage.Css);
    }
}
