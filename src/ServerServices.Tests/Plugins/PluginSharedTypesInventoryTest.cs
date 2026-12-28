using System;
using System.Linq;
using Contracts;
using Contracts.Extensions;
using JetBrains.Annotations;
using ServerServices.Plugins.Manifest;
using ServerServices.Services;
using Xunit;

namespace ServerServices.Tests.Plugins;

/// <summary>
/// T614 (S79): the lists the host keeps of the SDK's capability interfaces, checked against the SDK itself, so an
/// interface added there and forgotten here fails a test instead of failing a plugin with no message that says why.
/// </summary>
[TestSubject(typeof(PluginsService))]
public class PluginSharedTypesInventoryTest
{
    private static readonly Type[] CapabilityInterfaces = typeof(INetriskPlugin).Assembly.GetExportedTypes()
        .Where(t => t.IsInterface && t != typeof(INetriskPlugin) && typeof(INetriskPlugin).IsAssignableFrom(t)).ToArray();

    [Fact]
    public void EveryCapabilityInterfaceIsShared()
    {
        Assert.Contains(typeof(INetriskUiExtensionPlugin), CapabilityInterfaces);
        Assert.Contains(typeof(INetriskPlugin), PluginsService.SharedPluginTypes);

        var missing = CapabilityInterfaces.Except(PluginsService.SharedPluginTypes).Select(t => t.Name);
        Assert.True(!missing.Any(), "Not in PluginsService.SharedPluginTypes: " + string.Join(", ", missing));
    }

    /// <summary>Without this a plugin could implement an interface its manifest does not mention, and load (D2.8).</summary>
    [Fact]
    public void EveryCapabilityInterfaceIsCheckedAgainstTheManifest()
    {
        Assert.Equal(CapabilityInterfaces.Select(t => t.Name).Order(),
            PluginIdentityCheck.CapabilityInterfaces.Select(c => c.Interface.Name).Order());
        Assert.Equal(PluginCapabilityRules.ProvidesVocabulary.Order(),
            PluginIdentityCheck.CapabilityInterfaces.Select(c => c.Provides).Order());
    }
}
