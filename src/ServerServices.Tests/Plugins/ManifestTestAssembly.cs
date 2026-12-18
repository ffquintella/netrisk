using System;
using System.IO;
using System.Reflection;
using System.Reflection.Metadata;
using System.Reflection.Metadata.Ecma335;
using System.Reflection.PortableExecutable;

namespace ServerServices.Tests.Plugins;

/// <summary>
/// Writes a minimal managed assembly — a module, an assembly row, <c>&lt;Module&gt;</c> and optionally managed resources —
/// so <c>PluginManifestReader</c> is tested on real PE bytes: an absent resource, an oversized one, a linked one, two of
/// them. It contains no code, so nothing it holds could run even if something loaded it.
/// </summary>
internal static class ManifestTestAssembly
{
    public const string ResourceName = "netrisk-plugin.json";

    public static string Write(string directory, string assemblyName, params (string Name, byte[] Bytes)[] resources)
    {
        Directory.CreateDirectory(directory);
        var path = Path.Combine(directory, assemblyName + ".dll");
        File.WriteAllBytes(path, Build(assemblyName, resources));
        return path;
    }

    public static string WriteWithManifest(string directory, string assemblyName, byte[] manifest) =>
        Write(directory, assemblyName, (ResourceName, manifest));

    public static byte[] Build(string assemblyName, params (string Name, byte[] Bytes)[] resources)
    {
        var metadata = new MetadataBuilder();
        metadata.AddModule(0, metadata.GetOrAddString(assemblyName + ".dll"), metadata.GetOrAddGuid(Guid.NewGuid()),
            default, default);
        metadata.AddAssembly(metadata.GetOrAddString(assemblyName), new Version(1, 0, 0, 0), default, default, 0,
            AssemblyHashAlgorithm.Sha1);
        metadata.AddTypeDefinition(default, default, metadata.GetOrAddString("<Module>"), default,
            MetadataTokens.FieldDefinitionHandle(1), MetadataTokens.MethodDefinitionHandle(1));

        BlobBuilder? managedResources = null;
        if (resources.Length > 0)
        {
            managedResources = new BlobBuilder();
            foreach (var (name, bytes) in resources)
            {
                metadata.AddManifestResource(ManifestResourceAttributes.Public, metadata.GetOrAddString(name), default,
                    (uint)managedResources.Count);
                managedResources.WriteInt32(bytes.Length);
                managedResources.WriteBytes(bytes);
                managedResources.Align(8);
            }
        }

        var pe = new ManagedPEBuilder(PEHeaderBuilder.CreateLibraryHeader(), new MetadataRootBuilder(metadata),
            new BlobBuilder(), managedResources: managedResources);
        var blob = new BlobBuilder();
        pe.Serialize(blob);
        return blob.ToArray();
    }

    /// <summary>A manifest resource that points at another file instead of being embedded.</summary>
    public static byte[] BuildWithLinkedManifest(string assemblyName)
    {
        var metadata = new MetadataBuilder();
        metadata.AddModule(0, metadata.GetOrAddString(assemblyName + ".dll"), metadata.GetOrAddGuid(Guid.NewGuid()),
            default, default);
        metadata.AddAssembly(metadata.GetOrAddString(assemblyName), new Version(1, 0, 0, 0), default, default, 0,
            AssemblyHashAlgorithm.Sha1);
        metadata.AddTypeDefinition(default, default, metadata.GetOrAddString("<Module>"), default,
            MetadataTokens.FieldDefinitionHandle(1), MetadataTokens.MethodDefinitionHandle(1));
        var file = metadata.AddAssemblyFile(metadata.GetOrAddString(ResourceName), default, containsMetadata: false);
        metadata.AddManifestResource(ManifestResourceAttributes.Public, metadata.GetOrAddString(ResourceName), file, 0);

        var pe = new ManagedPEBuilder(PEHeaderBuilder.CreateLibraryHeader(), new MetadataRootBuilder(metadata),
            new BlobBuilder());
        var blob = new BlobBuilder();
        pe.Serialize(blob);
        return blob.ToArray();
    }
}
