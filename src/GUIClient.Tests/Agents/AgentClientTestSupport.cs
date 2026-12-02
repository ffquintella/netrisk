using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json.Nodes;
using GUIClient.Agents;
using Tomlyn;
using Tomlyn.Model;
using Tomlyn.Parsing;
using Xunit;

namespace GUIClient.Tests.Agents;

/// <summary>
/// A throwaway machine for the M65 tests: a home folder and the other known folders under one temporary directory,
/// and a bridge executable. Nothing outside it is read or written.
/// </summary>
internal sealed class FakeAgentMachine : IDisposable
{
    public FakeAgentMachine()
    {
        Root = Path.Combine(Path.GetTempPath(), "netrisk-m65-" + Guid.NewGuid().ToString("N"));
        var home = Path.Combine(Root, "home");
        Folders = new AgentKnownFolders(home, Path.Combine(Root, "roaming"), Path.Combine(Root, "local"),
            Path.Combine(home, "Library", "Application Support"), Path.Combine(home, ".config"), Path.Combine(Root, "Applications"));
        foreach (var folder in new[] { Folders.Home, Folders.RoamingAppData, Folders.LocalAppData, Folders.Applications })
            Directory.CreateDirectory(folder);

        BridgePath = Path.Combine(Root, "app", AgentBridgeLocator.ExecutableName(Platform));
        Directory.CreateDirectory(Path.GetDirectoryName(BridgePath)!);
        File.WriteAllText(BridgePath, "bridge");
        Launch = AgentBridgeLaunch.Create(BridgePath, "production", null);
    }

    public static AgentPlatform Platform => AgentPlatforms.Current ?? AgentPlatform.Linux;

    public string Root { get; }
    public AgentKnownFolders Folders { get; }
    public string BridgePath { get; }
    public AgentBridgeLaunch Launch { get; }
    public ManualTimeProvider Time { get; } = new();

    public AgentClientRegistrar Registrar(string? pathVariable = null) => new(Folders, Platform, pathVariable, Time);

    /// <summary>The client's file on this platform; its directory is created so the client counts as installed.</summary>
    public string ConfigOf(AgentClientDefinition client)
    {
        var path = Registrar().DefaultConfigPath(client)!;
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        // Claude Code's directory is the home folder; its ~/.claude folder is what marks it installed.
        if (client == AgentClientCatalog.ClaudeCode) Directory.CreateDirectory(Path.Combine(Folders.Home, ".claude"));
        return path;
    }

    public string WriteConfig(AgentClientDefinition client, string content, UnixFileMode? mode = null)
    {
        var path = ConfigOf(client);
        File.WriteAllBytes(path, Encoding.UTF8.GetBytes(content));
        if (mode is { } unix && !OperatingSystem.IsWindows()) File.SetUnixFileMode(path, unix);
        return path;
    }

    /// <summary>Plans and applies; asserts the plan was clean.</summary>
    public AgentClientWriteResult Run(AgentClientDefinition client, AgentClientAction action, AgentBridgeLaunch? launch = null,
        string? manualPath = null)
    {
        var registrar = Registrar();
        var plan = registrar.Plan(client, action, action == AgentClientAction.Register ? launch ?? Launch : launch, manualPath);
        Assert.Equal(AgentClientProblem.None, plan.Problem);
        return registrar.Apply(plan);
    }

    /// <summary>
    /// The <c>netrisk</c> entry in a client's file, read back independently of the editor: JSON through System.Text.Json,
    /// TOML through Tomlyn's parser with validation. Null when there is none.
    /// </summary>
    public static JsonObject? EntryOf(AgentClientDefinition client, string path)
    {
        var format = client.Format!;
        if (format.Syntax == AgentConfigSyntax.Json)
            return Parse(path, format.Jsonc)[format.ContainerKey]?[AgentClientCatalog.EntryName] as JsonObject;
        var root = ParseToml(File.ReadAllText(path));
        return root.TryGetValue(format.ContainerKey, out var servers) && servers is TomlTable table
               && table.TryGetValue(AgentClientCatalog.EntryName, out var entry)
            ? (JsonObject)TomlToJson(entry)!
            : null;
    }

    /// <summary>A TOML document as Codex would have to accept it: semantic validation first, then the model.</summary>
    public static TomlTable ParseToml(string text)
    {
        var syntax = SyntaxParser.Parse(text, sourceName: null, validate: true);
        Assert.False(syntax.HasErrors, syntax.Diagnostics.ToString());
        return TomlSerializer.Deserialize<TomlTable>(text)!;
    }

    public static JsonNode? TomlToJson(object? value) => value switch
    {
        TomlTable table => new JsonObject(table.Select(p => KeyValuePair.Create(p.Key, TomlToJson(p.Value)))),
        TomlArray array => new JsonArray(array.Select(TomlToJson).ToArray()),
        string s => JsonValue.Create(s),
        bool b => JsonValue.Create(b),
        long l => JsonValue.Create(l),
        _ => JsonValue.Create(value?.ToString())
    };

    public static JsonObject Parse(string path, bool jsonc = false) =>
        (JsonObject)JsonNode.Parse(File.ReadAllText(path), documentOptions: new System.Text.Json.JsonDocumentOptions
        {
            CommentHandling = jsonc ? System.Text.Json.JsonCommentHandling.Skip : System.Text.Json.JsonCommentHandling.Disallow,
            AllowTrailingCommas = jsonc
        })!;

    /// <summary>Every file in the client's directory other than its configuration file.</summary>
    public static string[] Siblings(string configPath) =>
        Directory.GetFiles(Path.GetDirectoryName(configPath)!)
            .Where(f => Path.GetFileName(f) != Path.GetFileName(configPath))
            .Select(Path.GetFileName).OfType<string>().OrderBy(n => n, StringComparer.Ordinal).ToArray();

    public void Dispose()
    {
        try
        {
            Directory.Delete(Root, recursive: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Best effort: a temporary folder.
        }
    }
}

/// <summary>Realistic client files, each holding another server whose environment carries a token.</summary>
internal static class AgentClientSamples
{
    public const string OtherToken = "ghp_exampleTokenOfAnotherServer0123456789";

    /// <summary>Shaped like Claude Code's own file: state keys, a project with its own servers, a user-scope server.</summary>
    public const string ClaudeCode = """
        {
          "numStartups": 42,
          "theme": "dark",
          "projects": {
            "/work/repo": {
              "allowedTools": [],
              "mcpServers": {
                "local-only": { "type": "stdio", "command": "/usr/bin/true", "args": [] }
              }
            }
          },
          "mcpServers": {
            "github": {
              "type": "stdio",
              "command": "npx",
              "args": ["-y", "@modelcontextprotocol/server-github"],
              "env": { "GITHUB_TOKEN": "ghp_exampleTokenOfAnotherServer0123456789" }
            },
            "weather": {
              "type": "http",
              "url": "https://example.test/mcp"
            }
          },
          "userID": "abc"
        }

        """;

    /// <summary>
    /// Shaped like a real Codex <c>config.toml</c> (T390): top-level keys, dotted and quoted table names, servers Codex
    /// wrote itself (keys in its order, an <c>env</c> table each), comments, and tables after the servers. Values invented.
    /// </summary>
    public const string Codex = """
        notify = ["/usr/local/bin/notify-hook", "--event"]
        model = "gpt-5-codex"
        model_reasoning_effort = "high"

        [desktop]
        followUpQueueMode = "queue"
        ambient-suggestions-enabled = true

        [marketplaces.example]
        source_type = "git"
        source = "https://example.test/marketplace.git"

        [plugins."browser@openai-bundled"]
        enabled = true

        # Servers Codex started for itself
        [mcp_servers.node_repl]
        args = []
        command = "/Applications/Example.app/Contents/Resources/node_repl"
        env_vars = ["HOME", "PATH"]
        startup_timeout_sec = 120

        [mcp_servers.node_repl.env]
        NODE_REPL_NODE_PATH = "/opt/node"

        [mcp_servers.github]
        command = "npx"
        args = ["-y", "@modelcontextprotocol/server-github"]   # pinned by hand

        [mcp_servers.github.env]
        GITHUB_TOKEN = "ghp_exampleTokenOfAnotherServer0123456789"

        [projects."/work/repo"]
        trust_level = "trusted"

        [hooks.state."/home/u/.codex/hooks.json:pre_tool_use:0:0"]
        trusted_hash = "sha256:0000"

        """;

    /// <summary>The line of <see cref="Codex"/> the <c>netrisk</c> table goes after: the end of the last server's tables.</summary>
    public const string CodexLastServerLine = "GITHUB_TOKEN = \"ghp_exampleTokenOfAnotherServer0123456789\"\n";

    public const string VsCodeWithComments = """
        {
            // Servers for Copilot
            "servers": {
                /* the team's search server */
                "search": {
                    "type": "stdio",
                    "command": "search-mcp",
                    "env": { "TOKEN": "ghp_exampleTokenOfAnotherServer0123456789" },
                },
            },
            "inputs": [],
        }

        """;
}
