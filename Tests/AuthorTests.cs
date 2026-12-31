// Checks which skills, agents, plugins and MCP servers count as created by the user: those with the author name from the settings.
using System.IO;
using System.Text.Json;
using VitalSignsStrip.Core;

internal static class AuthorTests
{
    public static void Run(string folder, Action<bool, string> check)
    {
        string home = Path.Combine(folder, "author-home");
        void Put(string path, string text) { Directory.CreateDirectory(Path.GetDirectoryName(path)!); File.WriteAllText(path, text); }
        string Head(string name, string metadata) => $"---\nname: {name}\ndescription: d\n{metadata}---\nText";
        void Both(string name, string metadata)
        {
            Put(Path.Combine(home, "skills", name, "SKILL.md"), Head(name, metadata));
            Put(Path.Combine(home, "agents", name + ".md"), Head(name, metadata));
        }
        Both("own", "metadata:\n  author: ann example\n  source: original\n");
        Both("own-elsewhere", "metadata:\n  source: https://github.com/ann/x\n  author: Ann Example <ann@example.com>\n");
        Both("own-at-edge", "author: \"Ann Example\"\n");
        Both("original-of-bob", "metadata:\n  author: Bob\n  source: original\n");
        Both("by-bob", "metadata:\n  author: Bob\n");
        Both("original", "metadata:\n  source: original\n");
        Both("copied", "metadata:\n  source: https://a.example\n");
        Both("nothing", "");

        // A plugin of the user with a skill and an agent of somebody else in it, and a plugin of somebody else.
        object Program(string name) => new { command = name };
        string Plugin(string name, object about)
        {
            string at = Path.Combine(home, "plugins", name);
            Put(Path.Combine(at, ".claude-plugin", "plugin.json"), JsonSerializer.Serialize(about));
            foreach (var (part, metadata) in new[] { ("plain", ""), ("of-bob", "metadata:\n  author: Bob\n") })
            {
                Put(Path.Combine(at, "skills", part, "SKILL.md"), Head(part, metadata));
                Put(Path.Combine(at, "agents", part + ".md"), Head(part, metadata));
            }
            Put(Path.Combine(at, ".mcp.json"), JsonSerializer.Serialize(new { mcpServers = new { disk = Program(name) } }));
            return at;
        }
        var installs = new Dictionary<string, object>
        {
            ["hers@m1"] = new[] { new { installPath = Plugin("hers", new { name = "hers", author = new { name = "Ann Example", url = "https://a.example" } }) } },
            ["also-hers@m2"] = new[] { new { installPath = Plugin("also-hers", new { name = "also-hers", author = "Ann Example (https://a.example)" }) } },
            ["his@m1"] = new[] { new { installPath = Plugin("his", new { name = "his", author = new { name = "Bob" } }) } },
        };
        Put(Path.Combine(home, "plugins", "installed_plugins.json"), JsonSerializer.Serialize(new { plugins = installs }));
        Put(Path.Combine(home, ".claude.json"), JsonSerializer.Serialize(new { mcpServers = new Dictionary<string, object>
        {
            ["plain"] = Program("a"), ["marked"] = new { command = "b", metadata = new { author = "Ann Example" } }, ["marked-too"] = new { command = "c", author = "ANN EXAMPLE" },
        } }));

        // All names in one group, in the order in which they are shown.
        static string In(SkillReport report, SkillGroup group) => string.Join(" ", report.Skills.Where(s => s.Group == group).Select(s => s.Name));
        foreach (var (kind, read) in new (string, Func<SkillReport>)[] { ("skills", () => SkillReader.Read(home)), ("agents", () => AgentReader.Read(home)) })
        {
            var plain = read();
            var nobody = plain.ForAuthor(" ");
            check(In(nobody, SkillGroup.Mine) == "" && In(nobody, SkillGroup.Unknown) == "nothing original" && nobody.Skills.Count == plain.Skills.Count, $"author: without a name, no {kind} are the user's, also not with source: original: {In(nobody, SkillGroup.Mine)}");
            var hers = plain.ForAuthor(" Ann Example ");
            check(In(hers, SkillGroup.Mine) == "also-hers:plain hers:plain own own-at-edge own-elsewhere", $"author: own {kind}, also those in own plugins: {In(hers, SkillGroup.Mine)}");
            check(In(hers, SkillGroup.Copied) == "by-bob copied original-of-bob", $"author: {kind} of others: {In(hers, SkillGroup.Copied)}");
            check(In(hers, SkillGroup.Unknown) == "nothing original", $"author: {kind} without an author or a source: {In(hers, SkillGroup.Unknown)}");
            check(In(hers, SkillGroup.Plugin) == "also-hers:of-bob hers:of-bob his:of-bob his:plain", $"author: {kind} of others stay with the plugins: {In(hers, SkillGroup.Plugin)}");
            check(hers.Skills.Count == plain.Skills.Count && hers.Skills.First(s => s.Name == "own").Keys.Count == 1, $"author: no {kind} are lost, and they can still be switched");
        }
        var plugins = PluginReader.Read(home).ForAuthor("Ann Example");
        check(In(plugins, SkillGroup.Mine) == "also-hers hers" && In(plugins, SkillGroup.Plugin) == "his" && plugins.Skills[^1].Keys.Count == 1, $"author: own plugins from two marketplaces: {In(plugins, SkillGroup.Mine)}");
        check(In(PluginReader.Read(home), SkillGroup.Plugin) == "hers his also-hers", "author: without a name, plugins stay with their marketplace");
        var servers = McpReader.Read(home).ForAuthor("Ann Example");
        check(In(servers, SkillGroup.Mine) == "also-hers:disk hers:disk marked marked-too" && In(servers, SkillGroup.Added) == "plain" && In(servers, SkillGroup.Plugin) == "his:disk", $"author: own servers, from own plugins or marked: {In(servers, SkillGroup.Mine)}");
        check(SkillReader.Read(home).Skills.First(s => s.Name == "own").Source == "", "author: \"original\" is not shown as a source");
        check(SkillReader.IsSame("Ann (x)", "ann") && !SkillReader.IsSame("", "ann") && !SkillReader.IsSame("", "") && !SkillReader.IsSame("Annette", "ann"), "author: the same name, whatever stands behind it");
    }
}
