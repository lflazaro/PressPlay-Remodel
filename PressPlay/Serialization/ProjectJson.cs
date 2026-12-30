using System.Globalization;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using System.Text.Json.Serialization.Metadata;
using System.Windows.Media;
using PressPlay.Effects;
using PressPlay.Models;

namespace PressPlay.Serialization;

/// <summary>
/// The one description of what a project contains. The model classes are written as they are, so a new
/// property is saved, undone and copied without anybody having to remember to add it somewhere else.
/// </summary>
public static class ProjectJson
{
    /// <summary>Everything, including where the user was looking.</summary>
    public static readonly JsonSerializerOptions Full = Create(includeViewState: true);

    /// <summary>Only the work itself. Used by undo and to know whether there is something to save.</summary>
    public static readonly JsonSerializerOptions Content = Create(includeViewState: false);

    private static JsonSerializerOptions Create(bool includeViewState)
    {
        var resolver = new DefaultJsonTypeInfoResolver();
        if (!includeViewState)
            resolver.Modifiers.Add(RemoveViewState);

        var options = new JsonSerializerOptions
        {
            TypeInfoResolver = resolver,
            IgnoreReadOnlyProperties = true,
            PropertyNameCaseInsensitive = true,
            DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
            NumberHandling = JsonNumberHandling.AllowNamedFloatingPointLiterals,
            Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
            Converters = { new TolerantEnumConverter(), new ColorConverter(), new MaskTrackConverter() }
        };
        options.MakeReadOnly();
        return options;
    }

    private static void RemoveViewState(JsonTypeInfo info)
    {
        if (info.Kind != JsonTypeInfoKind.Object)
            return;
        for (int i = info.Properties.Count - 1; i >= 0; i--)
            if (info.Properties[i].AttributeProvider?.IsDefined(typeof(ViewStateAttribute), inherit: false) == true)
                info.Properties.RemoveAt(i);
    }

    public static byte[] ToBytes(Project project) => JsonSerializer.SerializeToUtf8Bytes(project, Full);

    public static byte[] ToContentBytes(Project project) => JsonSerializer.SerializeToUtf8Bytes(project, Content);

    public static T Clone<T>(T value) where T : class =>
        JsonSerializer.Deserialize<T>(JsonSerializer.SerializeToUtf8Bytes(value, Full), Full)
        ?? throw new JsonException("Nothing to copy.");

    /// <summary>
    /// Reads a project. If it uses kinds of items or effects this version doesn't know, they are dropped
    /// and reported instead of refusing to open the whole file.
    /// </summary>
    public static Project Parse(ReadOnlySpan<byte> json, ICollection<string>? warnings = null)
    {
        Project? project;
        try
        {
            project = JsonSerializer.Deserialize<Project>(json, Full);
        }
        catch (JsonException) when (warnings is not null)
        {
            var root = JsonNode.Parse(json) ?? throw new JsonException("The project is empty.");
            DropUnknownTypes(root, warnings);
            project = root.Deserialize<Project>(Full);
        }

        return project ?? throw new JsonException("The project is empty.");
    }

    private static readonly HashSet<string> KnownTypes =
        new[] { typeof(TrackItemBase), typeof(EffectBase) }
            .SelectMany(t => t.GetCustomAttributes(typeof(JsonDerivedTypeAttribute), false).Cast<JsonDerivedTypeAttribute>())
            .Select(a => (string)a.TypeDiscriminator!)
            .ToHashSet();

    private static void DropUnknownTypes(JsonNode? node, ICollection<string> warnings)
    {
        switch (node)
        {
            case JsonObject obj:
                foreach (var (_, child) in obj)
                    DropUnknownTypes(child, warnings);
                break;

            case JsonArray array:
                for (int i = array.Count - 1; i >= 0; i--)
                {
                    if (array[i] is JsonObject item && item["$type"]?.GetValue<string>() is { } type && !KnownTypes.Contains(type))
                    {
                        warnings.Add($"\"{type}\" is not supported by this version and was left out.");
                        array.RemoveAt(i);
                    }
                    else
                    {
                        DropUnknownTypes(array[i], warnings);
                    }
                }
                break;
        }
    }

    /// <summary>Enums as text. A value from a newer version falls back to the default one.</summary>
    private sealed class TolerantEnumConverter : JsonConverterFactory
    {
        public override bool CanConvert(Type type) => type.IsEnum;

        public override JsonConverter CreateConverter(Type type, JsonSerializerOptions options) =>
            (JsonConverter)Activator.CreateInstance(typeof(Converter<>).MakeGenericType(type))!;

        private sealed class Converter<T> : JsonConverter<T> where T : struct, Enum
        {
            public override T Read(ref Utf8JsonReader reader, Type type, JsonSerializerOptions options) => reader.TokenType switch
            {
                JsonTokenType.String when Enum.TryParse(reader.GetString(), true, out T value) && Enum.IsDefined(value) => value,
                JsonTokenType.Number when reader.TryGetInt32(out int number) && Enum.IsDefined(typeof(T), number) => (T)Enum.ToObject(typeof(T), number),
                _ => default
            };

            public override void Write(Utf8JsonWriter writer, T value, JsonSerializerOptions options) => writer.WriteStringValue(value.ToString());
        }
    }

    /// <summary>#AARRGGBB</summary>
    private sealed class ColorConverter : JsonConverter<Color>
    {
        public override Color Read(ref Utf8JsonReader reader, Type type, JsonSerializerOptions options) =>
            TryParseColor(reader.GetString(), out var color) ? color : throw new JsonException("Invalid colour.");

        public override void Write(Utf8JsonWriter writer, Color c, JsonSerializerOptions options) =>
            writer.WriteStringValue(ColorToHex(c));
    }

    public static string ColorToHex(Color c) => $"#{c.A:X2}{c.R:X2}{c.G:X2}{c.B:X2}";

    public static bool TryParseColor(string? text, out Color color)
    {
        color = default;
        var hex = text?.Trim().TrimStart('#') ?? "";
        if (hex.Length == 6)
            hex = "FF" + hex;
        if (hex.Length != 8 || !uint.TryParse(hex, NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out uint v))
            return false;
        color = Color.FromArgb((byte)(v >> 24), (byte)(v >> 16), (byte)(v >> 8), (byte)v);
        return true;
    }

    /// <summary>
    /// A motion track has one sample per frame. Writing it as rows of rounded numbers instead of objects
    /// makes it about five times smaller before compression even starts.
    /// </summary>
    private sealed class MaskTrackConverter : JsonConverter<List<MaskSample>>
    {
        public override List<MaskSample> Read(ref Utf8JsonReader reader, Type type, JsonSerializerOptions options)
        {
            var rows = JsonSerializer.Deserialize<double[][]>(ref reader) ?? Array.Empty<double[]>();
            return rows.Where(r => r is { Length: >= 5 }).Select(r => new MaskSample((int)r[0], r[1], r[2], r[3], r[4])).OrderBy(s => s.Frame).ToList();
        }

        public override void Write(Utf8JsonWriter writer, List<MaskSample> value, JsonSerializerOptions options)
        {
            writer.WriteStartArray();
            foreach (var s in value)
            {
                writer.WriteStartArray();
                writer.WriteNumberValue(s.Frame);
                writer.WriteNumberValue(Math.Round(s.X, 5));
                writer.WriteNumberValue(Math.Round(s.Y, 5));
                writer.WriteNumberValue(Math.Round(s.Width, 5));
                writer.WriteNumberValue(Math.Round(s.Height, 5));
                writer.WriteEndArray();
            }
            writer.WriteEndArray();
        }
    }
}
