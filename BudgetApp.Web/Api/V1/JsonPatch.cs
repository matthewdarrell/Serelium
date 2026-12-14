using System.Text.Json;

namespace BudgetApp.Web.Api.V1;

internal static class JsonPatch
{
    private static readonly JsonSerializerOptions Options = new(JsonSerializerDefaults.Web);

    public static bool Has(JsonElement body, string name) =>
        body.ValueKind == JsonValueKind.Object && body.TryGetProperty(name, out _);

    public static bool IsNull(JsonElement body, string name) =>
        body.ValueKind == JsonValueKind.Object
        && body.TryGetProperty(name, out var value)
        && value.ValueKind == JsonValueKind.Null;

    public static T Merge<T>(T baseline, JsonElement patch)
    {
        var current = JsonSerializer.SerializeToElement(baseline, Options);
        using var stream = new MemoryStream();
        using (var writer = new Utf8JsonWriter(stream))
        {
            writer.WriteStartObject();
            var replaced = new HashSet<string>(StringComparer.Ordinal);
            if (patch.ValueKind == JsonValueKind.Object)
            {
                foreach (var property in patch.EnumerateObject())
                {
                    writer.WritePropertyName(property.Name);
                    property.Value.WriteTo(writer);
                    replaced.Add(property.Name);
                }
            }

            foreach (var property in current.EnumerateObject())
            {
                if (replaced.Contains(property.Name))
                    continue;
                writer.WritePropertyName(property.Name);
                property.Value.WriteTo(writer);
            }

            writer.WriteEndObject();
        }

        var merged = JsonSerializer.Deserialize<T>(stream.ToArray(), Options);
        if (merged == null)
            throw new ArgumentException("The patch body could not be read.");
        return merged;
    }
}
