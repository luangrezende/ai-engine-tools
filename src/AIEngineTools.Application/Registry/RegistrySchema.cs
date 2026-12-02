using System.Globalization;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using AIEngineTools.Core.Framework;

namespace AIEngineTools.Application.Registry;

// Subset of JSON Schema used by registry/schema.json (type, required, properties, additionalProperties, items, enum,
// const, pattern). Typed deserialization drops unknown fields silently, so this is the only place a misspelled key shows up.
public static class RegistrySchema
{
    public static IReadOnlyList<ValidationIssue> Validate(string catalogPath, string schemaPath)
    {
        var issues = new List<ValidationIssue>();
        JsonNode? schema, catalog;
        try
        {
            schema = JsonNode.Parse(File.ReadAllText(schemaPath));
            catalog = JsonNode.Parse(File.ReadAllText(catalogPath));
        }
        catch (Exception e) when (e is IOException or System.Text.Json.JsonException or UnauthorizedAccessException)
        {
            issues.Add(new("error", Path.GetFileName(catalogPath), "could not read the catalog or the schema: " + e.Message));
            return issues;
        }
        Check(catalog, schema as JsonObject, "$", Path.GetFileName(catalogPath), issues);
        return issues;
    }

    private static void Check(JsonNode? value, JsonObject? schema, string at, string file, List<ValidationIssue> issues)
    {
        if (schema is null)
        {
            return;
        }
        void Error(string message) => issues.Add(new("error", file, $"{at}: {message}"));
        if (schema["const"] is { } constant && !JsonNode.DeepEquals(constant, value))
        {
            Error($"expected {constant.ToJsonString()}");
        }
        if (schema["enum"] is JsonArray options && !options.Any(o => JsonNode.DeepEquals(o, value)))
        {
            Error($"value {value?.ToJsonString() ?? "null"} is not in {options.ToJsonString()}");
        }
        if (schema["type"]?.GetValue<string>() is { } type && !HasType(value, type))
        {
            Error($"expected type {type}, found {Kind(value)}");
            return;
        }
        if (schema["pattern"]?.GetValue<string>() is { } pattern && value is JsonValue v && v.TryGetValue<string>(out var text) && !Regex.IsMatch(text, pattern, RegexOptions.None, TimeSpan.FromSeconds(1)))
        {
            Error($"\"{text}\" does not match the pattern {pattern}");
        }
        if (value is JsonObject obj)
        {
            var properties = schema["properties"] as JsonObject;
            foreach (var required in (schema["required"] as JsonArray ?? []).Select(r => r!.GetValue<string>()))
            {
                if (!obj.ContainsKey(required))
                {
                    Error($"missing required field: {required}");
                }
            }
            foreach (var (key, child) in obj)
            {
                if (properties?[key] is JsonObject childSchema)
                {
                    Check(child, childSchema, $"{at}.{key}", file, issues);
                }
                else if (schema["additionalProperties"] is JsonValue extra && extra.TryGetValue<bool>(out var allowed) && !allowed)
                {
                    issues.Add(new("warning", file, $"{at}.{key}: unknown field (ignored on load)"));
                }
            }
        }
        if (value is JsonArray array && schema["items"] is JsonObject itemSchema)
        {
            for (var i = 0; i < array.Count; i++)
            {
                Check(array[i], itemSchema, string.Create(CultureInfo.InvariantCulture, $"{at}[{i}]"), file, issues);
            }
        }
    }

    private static string Kind(JsonNode? node) => node switch
    {
        null => "null",
        JsonObject => "object",
        JsonArray => "array",
        JsonValue v when v.TryGetValue<bool>(out _) => "boolean",
        JsonValue v when v.TryGetValue<string>(out _) => "string",
        JsonValue v when v.TryGetValue<long>(out _) => "integer",
        _ => "number",
    };

    private static bool HasType(JsonNode? node, string type) => type switch
    {
        "number" => Kind(node) is "number" or "integer",
        _ => Kind(node) == type,
    };
}
