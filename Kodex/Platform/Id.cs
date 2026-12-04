using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.EntityFrameworkCore.Storage.ValueConversion;

namespace Kodex.Platform;

/// <summary>Identifier of any entity. UUID v7 grows over time, so indexes do not fragment.</summary>
[JsonConverter(typeof(IdJsonConverter))]
public readonly record struct Id(Guid Value)
{
    public static Id New() => new(Guid.CreateVersion7());

    // Lets minimal APIs bind an Id from the route.
    public static bool TryParse(string? value, out Id id)
    {
        var parsed = Guid.TryParse(value, out var guid);
        id = new Id(guid);
        return parsed;
    }

    public override string ToString() => Value.ToString();
}

internal sealed class IdJsonConverter : JsonConverter<Id>
{
    public override Id Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options) =>
        new(reader.GetGuid());

    public override void Write(Utf8JsonWriter writer, Id value, JsonSerializerOptions options) =>
        writer.WriteStringValue(value.Value);
}

public sealed class IdConverter() : ValueConverter<Id, Guid>(id => id.Value, value => new Id(value));
