using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;

namespace AocControlCenter.Core.Profiles;

/// <summary>Versioned JSON for profiles, shared by the store and by import/export.</summary>
public static class ProfileJson
{
    /// <summary>Options used everywhere profiles are written.</summary>
    public static readonly JsonSerializerOptions Options = new()
    {
        WriteIndented = true,
        PropertyNameCaseInsensitive = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        Converters = { new JsonStringEnumConverter(), new RefreshRateJsonConverter() },
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
    };

    /// <summary>Largest profile file accepted, in characters. Real files are a few kilobytes.</summary>
    public const int MaxDocumentLength = 1_000_000;

    /// <summary>Most profiles one file may contain.</summary>
    public const int MaxProfiles = 200;

    /// <summary>Serializes a document at the current version.</summary>
    public static string Serialize(ProfileDocument document) => JsonSerializer.Serialize(document with { SchemaVersion = ProfileDocument.CurrentVersion }, Options);

    /// <summary>
    /// Reads a document of any known version and migrates it to the current one. Throws <see cref="InvalidDataException"/>
    /// for damaged text or a version newer than this app understands (nothing is guessed or dropped silently).
    /// </summary>
    public static ProfileDocument Deserialize(string json)
    {
        if (json is null || json.Length > MaxDocumentLength) throw ProfileErrorInfo.File(ProfileFileError.TooLarge, "The profile file is too large to be a profile file.");
        JsonNode? root;
        try { root = JsonNode.Parse(json, documentOptions: new JsonDocumentOptions { MaxDepth = 16 }); }
        catch (JsonException ex) { throw ProfileErrorInfo.File(ProfileFileError.NotJson, "The profile file is not valid JSON.", ex); }
        if (root is not JsonObject obj) throw ProfileErrorInfo.File(ProfileFileError.Empty, "The profile file is empty or not an object.");

        int version;
        try { version = obj["schemaVersion"]?.GetValue<int>() ?? obj["SchemaVersion"]?.GetValue<int>() ?? 0; }
        catch (Exception ex) when (ex is InvalidOperationException or FormatException) { throw ProfileErrorInfo.File(ProfileFileError.InvalidVersion, "The profile file has an invalid version.", ex); }
        if (version > ProfileDocument.CurrentVersion)
            throw ProfileErrorInfo.File(ProfileFileError.NewerVersion, $"The profile file uses version {version}, which is newer than this app supports ({ProfileDocument.CurrentVersion}).");
        while (version < ProfileDocument.CurrentVersion) { obj = Migrate(obj, version); version++; }

        try
        {
            var document = obj.Deserialize<ProfileDocument>(Options) ?? throw new InvalidDataException("The profile file is empty.");
            if (document.Profiles.Count > MaxProfiles) throw ProfileErrorInfo.File(ProfileFileError.TooManyProfiles, $"The profile file has more than {MaxProfiles} profiles.");
            return document;
        }
        catch (Exception ex) when (ex is JsonException or InvalidOperationException or FormatException) { throw ProfileErrorInfo.File(ProfileFileError.Unexpected, "The profile file has unexpected content.", ex); }
    }

    /// <summary>
    /// Version 0 had no schemaVersion and kept display settings flat on the profile: "resolution": "1280x960", "refreshHz": 120,
    /// "orientation", and "brightness"/"contrast" at the top level.
    /// </summary>
    private static JsonObject Migrate(JsonObject doc, int from)
    {
        if (from != 0) return doc;
        var key = doc.Select(k => k.Key).FirstOrDefault(k => string.Equals(k, "profiles", StringComparison.OrdinalIgnoreCase));
        if (key is not null && doc[key] is JsonArray profiles)
        {
            foreach (var p in profiles.OfType<JsonObject>())
            {
                var display = new JsonObject();
                if (Take(p, "resolution") is { } res && Core.Display.DisplayResolution.TryParse(res.ToString(), out var r))
                { display["width"] = r.Width; display["height"] = r.Height; }
                if (Take(p, "refreshHz") is { } hz && hz.GetValue<int>() > 1)
                    display["refreshRate"] = new JsonObject { ["numerator"] = hz.GetValue<int>(), ["denominator"] = 1 };
                if (Take(p, "orientation") is { } o) display["orientation"] = o.ToString();
                var monitor = new JsonObject();
                if (Take(p, "brightness") is { } b) monitor["brightness"] = b.GetValue<int>();
                if (Take(p, "contrast") is { } c) monitor["contrast"] = c.GetValue<int>();
                p["display"] = display;
                p["monitor"] = monitor;
            }
        }
        doc["schemaVersion"] = 1;
        return doc;
    }

    private static JsonNode? Take(JsonObject o, string name)
    {
        var key = o.Select(k => k.Key).FirstOrDefault(k => string.Equals(k, name, StringComparison.OrdinalIgnoreCase));
        if (key is null) return null;
        var value = o[key];
        o.Remove(key);
        return value?.DeepClone();
    }
}

/// <summary>Writes a refresh rate as its exact fraction (<c>{"numerator":120,"denominator":1}</c>) and reads that, or a plain number of Hz.</summary>
public sealed class RefreshRateJsonConverter : JsonConverter<Display.RefreshRate>
{
    /// <inheritdoc />
    public override Display.RefreshRate Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
    {
        if (reader.TokenType == JsonTokenType.Number) return Display.RefreshRate.FromHz(reader.GetInt32());
        if (reader.TokenType != JsonTokenType.StartObject) throw new JsonException("A refresh rate must be an object or a number.");
        uint numerator = 0, denominator = 1;
        while (reader.Read() && reader.TokenType != JsonTokenType.EndObject)
        {
            var name = reader.GetString();
            reader.Read();
            if (string.Equals(name, "numerator", StringComparison.OrdinalIgnoreCase)) numerator = reader.GetUInt32();
            else if (string.Equals(name, "denominator", StringComparison.OrdinalIgnoreCase)) denominator = reader.GetUInt32();
            else reader.Skip();
        }
        return new Display.RefreshRate(numerator, denominator);
    }

    /// <inheritdoc />
    public override void Write(Utf8JsonWriter writer, Display.RefreshRate value, JsonSerializerOptions options)
    {
        writer.WriteStartObject();
        writer.WriteNumber("numerator", value.Numerator);
        writer.WriteNumber("denominator", value.Denominator);
        writer.WriteEndObject();
    }
}
