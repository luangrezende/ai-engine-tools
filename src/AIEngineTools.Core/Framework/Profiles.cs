namespace AIEngineTools.Core.Framework;

public sealed record Profile(string Name, string Description, IReadOnlyList<string> Extends, IReadOnlyList<string> Plugins, IReadOnlyList<string> Rules, IReadOnlyList<string> Mcp);

public sealed record ResolvedProfiles(IReadOnlyList<string> Profiles, IReadOnlyList<string> Plugins, IReadOnlyList<string> Rules, IReadOnlyList<string> Mcp);

public static class ProfileResolver
{
    public static ResolvedProfiles Resolve(IEnumerable<string> names, IReadOnlyDictionary<string, Profile> catalog)
    {
        var profiles = new List<string>();
        var plugins = new List<string>();
        var rules = new List<string>();
        var mcp = new List<string>();
        var seen = new HashSet<string>(StringComparer.Ordinal);

        void Visit(string name, ImmutableStack stack)
        {
            if (stack.Contains(name))
            {
                throw new InvalidOperationException($"profile cycle: {string.Join(" -> ", stack.Items.Append(name))}");
            }
            if (!seen.Add(name))
            {
                return;
            }
            if (!catalog.TryGetValue(name, out var profile))
            {
                throw new InvalidOperationException($"profile does not exist: {name}");
            }
            foreach (var parent in profile.Extends)
            {
                Visit(parent, stack.Push(name));
            }
            profiles.Add(name);
            plugins.AddRange(profile.Plugins);
            rules.AddRange(profile.Rules);
            mcp.AddRange(profile.Mcp);
        }

        foreach (var name in names.Prepend("minimal"))
        {
            Visit(name, ImmutableStack.Empty);
        }
        return new ResolvedProfiles(profiles.Distinct().ToList(), plugins.Distinct().ToList(), rules.Distinct().ToList(), mcp.Distinct().ToList());
    }

    private sealed record ImmutableStack(IReadOnlyList<string> Items)
    {
        public static readonly ImmutableStack Empty = new([]);
        public bool Contains(string name) => Items.Contains(name);
        public ImmutableStack Push(string name) => new([.. Items, name]);
    }
}
