using System.Globalization;
using Model.Plugins;
using NSubstitute;
using ServerServices.Plugins.Extensions;

namespace API.Tests.Mock;

/// <summary>T615 (S79 D4): no plugin shows anything, unless a test says otherwise.</summary>
public static class MockedPluginExtensionService
{
    public static IPluginExtensionService Create()
    {
        var extensions = Substitute.For<IPluginExtensionService>();
        extensions.GetCatalogAsync(Arg.Any<CultureInfo>()).Returns(new PluginUiCatalogView());
        return extensions;
    }
}
