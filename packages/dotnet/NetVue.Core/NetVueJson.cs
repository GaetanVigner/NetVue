using System.Collections;
using System.Collections.Concurrent;
using System.ComponentModel;
using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;

namespace NetVue.Core;

/// <summary>
/// JSON for plugin payloads under NativeAOT, where System.Text.Json's
/// reflection serializer cannot run.
///
/// **The problem.** Plugin handlers return whatever they like — most often an
/// anonymous object (<c>new { a, b, result }</c>) — and read bodies into
/// private records. Neither can be listed in a <c>JsonSerializerContext</c>: an
/// anonymous type has no name to write, and a private nested record is
/// invisible outside its class. STJ's reflection serializer would handle both,
/// but under NativeAOT it fails at run time — it builds generic converters such
/// as <c>JsonPropertyInfo&lt;double?&gt;</c> and <c>ListOfTConverter&lt;List&lt;double&gt;, double&gt;</c>
/// that were never compiled. (Measured, not assumed: both exceptions reproduce
/// on a two-line sample.)
///
/// **What this does instead.** Plain reflection that never instantiates a
/// generic type at run time: <c>PropertyInfo.GetValue</c> to write,
/// <c>ConstructorInfo.Invoke</c> and <c>PropertyInfo.SetValue</c> to read. Both
/// work under NativeAOT as long as the plugin's assembly keeps its metadata,
/// which NetVue.Host.Tauri's build targets guarantee by rooting every plugin
/// assembly. The one thing reflection cannot produce is a generic collection
/// over a value type (<c>new List&lt;double&gt;()</c> has no code unless
/// something compiled it), so NetVue.Core's source generator registers a
/// factory for each collection type it finds in a <c>ReadJson&lt;T&gt;()</c>
/// call's type graph (<see cref="RegisterCollection{TTarget, TCollection, TElement}"/>).
///
/// **Where it is used.** Only when dynamic code is unavailable
/// (<see cref="RuntimeFeature.IsDynamicCodeSupported"/> is false, i.e. NativeAOT).
/// A JIT host keeps System.Text.Json exactly as before. The output matches
/// STJ's for the shapes plugins use — camelCase property names, dictionary keys
/// left alone, enums as numbers, ISO 8601 dates — so a client cannot tell which
/// path answered it.
/// </summary>
public static class NetVueJson
{
    private const int MaxDepth = 64;

    private static readonly JsonWriterOptions WriterOptions = new() { SkipValidation = true };

    // ---------------------------------------------------------------- writing

    /// <summary>Serializes <paramref name="value"/> to UTF-8 JSON.</summary>
    public static byte[] SerializeToUtf8Bytes(object? value)
    {
        var buffer = new System.Buffers.ArrayBufferWriter<byte>(256);
        using (var writer = new Utf8JsonWriter(buffer, WriterOptions))
        {
            Write(writer, value);
        }

        return buffer.WrittenSpan.ToArray();
    }

    /// <summary>Writes <paramref name="value"/> to <paramref name="writer"/>.</summary>
    public static void Write(Utf8JsonWriter writer, object? value) => WriteValue(writer, value, 0);

    [UnconditionalSuppressMessage("Trimming", "IL2072",
        Justification = "Writes public properties of runtime types; plugin assemblies are rooted by the AOT build targets.")]
    private static void WriteValue(Utf8JsonWriter writer, object? value, int depth)
    {
        if (depth > MaxDepth)
        {
            throw new JsonException($"NetVueJson: object graph deeper than {MaxDepth} levels (a cycle?).");
        }

        switch (value)
        {
            case null: writer.WriteNullValue(); return;
            case string s: writer.WriteStringValue(s); return;
            case bool b: writer.WriteBooleanValue(b); return;
            case int i: writer.WriteNumberValue(i); return;
            case long l: writer.WriteNumberValue(l); return;
            case double d: writer.WriteNumberValue(d); return;
            case float f: writer.WriteNumberValue(f); return;
            case decimal m: writer.WriteNumberValue(m); return;
            case short sh: writer.WriteNumberValue(sh); return;
            case ushort us: writer.WriteNumberValue(us); return;
            case uint ui: writer.WriteNumberValue(ui); return;
            case ulong ul: writer.WriteNumberValue(ul); return;
            case byte by: writer.WriteNumberValue(by); return;
            case sbyte sb: writer.WriteNumberValue(sb); return;
            case char c: writer.WriteStringValue(c.ToString()); return;
            case Enum e: WriteEnum(writer, e); return;
            case DateTime dt: writer.WriteStringValue(dt); return;
            case DateTimeOffset dto: writer.WriteStringValue(dto); return;
            case DateOnly date: writer.WriteStringValue(date.ToString("O", CultureInfo.InvariantCulture)); return;
            case TimeOnly time: writer.WriteStringValue(time.ToString("O", CultureInfo.InvariantCulture)); return;
            case TimeSpan ts: writer.WriteStringValue(ts.ToString("c", CultureInfo.InvariantCulture)); return;
            case Guid g: writer.WriteStringValue(g); return;
            case Uri uri: writer.WriteStringValue(uri.OriginalString); return;
            case byte[] bytes: writer.WriteBase64StringValue(bytes); return;
            case JsonElement element: element.WriteTo(writer); return;
            case JsonDocument document: document.WriteTo(writer); return;
            case JsonNode node: node.WriteTo(writer); return;
            case IDictionary dictionary: WriteDictionary(writer, dictionary, depth); return;
            case IEnumerable sequence: WriteSequence(writer, sequence, depth); return;
        }

        WriteObject(writer, value, value.GetType(), depth);
    }

    private static void WriteEnum(Utf8JsonWriter writer, Enum value)
    {
        // STJ's default: the underlying number, not the name.
        if (Convert.GetTypeCode(value) is TypeCode.UInt64)
        {
            writer.WriteNumberValue(Convert.ToUInt64(value, CultureInfo.InvariantCulture));
        }
        else
        {
            writer.WriteNumberValue(Convert.ToInt64(value, CultureInfo.InvariantCulture));
        }
    }

    private static void WriteDictionary(Utf8JsonWriter writer, IDictionary dictionary, int depth)
    {
        writer.WriteStartObject();
        foreach (DictionaryEntry entry in dictionary)
        {
            // Keys as-is: STJ's camelCase naming policy renames properties,
            // not dictionary keys (DictionaryKeyPolicy is separate and unset).
            writer.WritePropertyName(Convert.ToString(entry.Key, CultureInfo.InvariantCulture) ?? "");
            WriteValue(writer, entry.Value, depth + 1);
        }

        writer.WriteEndObject();
    }

    private static void WriteSequence(Utf8JsonWriter writer, IEnumerable sequence, int depth)
    {
        writer.WriteStartArray();
        foreach (var item in sequence)
        {
            WriteValue(writer, item, depth + 1);
        }

        writer.WriteEndArray();
    }

    [UnconditionalSuppressMessage("Trimming", "IL2067", Justification = "Writes or reads plugin payload types reflectively; plugin assemblies are rooted by the AOT build targets.")]
    private static void WriteObject(
        Utf8JsonWriter writer, object value,
        [DynamicallyAccessedMembers(DynamicallyAccessedMemberTypes.PublicProperties)] Type type, int depth)
    {
        writer.WriteStartObject();
        foreach (var property in GetShape(type).Readable)
        {
            object? propertyValue;
            try
            {
                propertyValue = property.Info.GetValue(value);
            }
            catch (TargetInvocationException e) when (e.InnerException is not null)
            {
                throw e.InnerException;
            }

            if (propertyValue is null && property.SkipWhenNull)
            {
                continue;
            }

            writer.WritePropertyName(property.EncodedName);
            WriteValue(writer, propertyValue, depth + 1);
        }

        writer.WriteEndObject();
    }

    // ---------------------------------------------------------------- reading

    /// <summary>
    /// Deserializes <paramref name="utf8"/> into a <typeparamref name="T"/>.
    /// Property names match case-insensitively, the way plugin bodies have
    /// always been read (<see cref="PluginApiRequest.ReadJson{T}"/>).
    /// </summary>
    public static T? Deserialize<[DynamicallyAccessedMembers(Members)] T>(ReadOnlySpan<byte> utf8)
    {
        using var document = JsonDocument.Parse(utf8.ToArray());
        return (T?)ReadValue(document.RootElement, typeof(T), 0);
    }

    /// <summary>Same as <see cref="Deserialize{T}(ReadOnlySpan{byte})"/>, from text.</summary>
    public static T? Deserialize<[DynamicallyAccessedMembers(Members)] T>(string json)
    {
        using var document = JsonDocument.Parse(json);
        return (T?)ReadValue(document.RootElement, typeof(T), 0);
    }

    internal const DynamicallyAccessedMemberTypes Members =
        DynamicallyAccessedMemberTypes.PublicConstructors | DynamicallyAccessedMemberTypes.PublicProperties;

    [UnconditionalSuppressMessage("Trimming", "IL2062",
        Justification = "Nested member types are read reflectively; plugin assemblies are rooted by the AOT build targets.")]
    [UnconditionalSuppressMessage("Trimming", "IL2072",
        Justification = "Nested member types are read reflectively; plugin assemblies are rooted by the AOT build targets.")]
    private static object? ReadValue(JsonElement element, [DynamicallyAccessedMembers(Members)] Type type, int depth)
    {
        if (depth > MaxDepth)
        {
            throw new JsonException($"NetVueJson: document deeper than {MaxDepth} levels.");
        }

        var underlying = Nullable.GetUnderlyingType(type);
        if (element.ValueKind == JsonValueKind.Null)
        {
            return type.IsValueType && underlying is null ? DefaultOf(type) : null;
        }

        var target = underlying ?? type;

        if (target == typeof(object) || target == typeof(JsonElement))
        {
            return element.Clone();
        }

        if (target == typeof(string))
        {
            return element.GetString();
        }

        if (TryReadScalar(element, target, out var scalar))
        {
            return scalar;
        }

        if (target == typeof(JsonNode) || target == typeof(JsonObject) || target == typeof(JsonArray))
        {
            return JsonNode.Parse(element.GetRawText());
        }

        if (CollectionShapes.TryGetValue(target, out var collectionShape))
        {
            return collectionShape.Read(element, depth);
        }

        if (target == typeof(byte[]))
        {
            return element.GetBytesFromBase64();
        }

        if (target.IsArray)
        {
            return ReadArrayByReflection(element, target, depth);
        }

        if (element.ValueKind == JsonValueKind.Array && typeof(IEnumerable).IsAssignableFrom(target))
        {
            return ReadListByReflection(element, target, depth);
        }

        if (element.ValueKind != JsonValueKind.Object)
        {
            throw new JsonException($"NetVueJson: expected an object for '{target.Name}', got {element.ValueKind}.");
        }

        return ReadObject(element, target, depth);
    }

    private static bool TryReadScalar(JsonElement element, Type type, out object? value)
    {
        value = null;
        if (type.IsEnum)
        {
            value = element.ValueKind == JsonValueKind.String
                ? Enum.Parse(type, element.GetString()!, ignoreCase: true)
                : Enum.ToObject(type, element.GetInt64());
            return true;
        }

        switch (Type.GetTypeCode(type))
        {
            case TypeCode.Boolean: value = element.GetBoolean(); return true;
            case TypeCode.Int32: value = element.GetInt32(); return true;
            case TypeCode.Int64: value = element.GetInt64(); return true;
            case TypeCode.Double: value = element.GetDouble(); return true;
            case TypeCode.Single: value = element.GetSingle(); return true;
            case TypeCode.Decimal: value = element.GetDecimal(); return true;
            case TypeCode.Int16: value = element.GetInt16(); return true;
            case TypeCode.UInt16: value = element.GetUInt16(); return true;
            case TypeCode.UInt32: value = element.GetUInt32(); return true;
            case TypeCode.UInt64: value = element.GetUInt64(); return true;
            case TypeCode.Byte: value = element.GetByte(); return true;
            case TypeCode.SByte: value = element.GetSByte(); return true;
            case TypeCode.Char: value = element.GetString() is { Length: > 0 } text ? text[0] : '\0'; return true;
            case TypeCode.DateTime: value = element.GetDateTime(); return true;
        }

        if (type == typeof(DateTimeOffset)) { value = element.GetDateTimeOffset(); return true; }
        if (type == typeof(Guid)) { value = element.GetGuid(); return true; }
        if (type == typeof(TimeSpan)) { value = TimeSpan.Parse(element.GetString()!, CultureInfo.InvariantCulture); return true; }
        if (type == typeof(DateOnly)) { value = DateOnly.Parse(element.GetString()!, CultureInfo.InvariantCulture); return true; }
        if (type == typeof(TimeOnly)) { value = TimeOnly.Parse(element.GetString()!, CultureInfo.InvariantCulture); return true; }
        if (type == typeof(Uri)) { value = new Uri(element.GetString()!, UriKind.RelativeOrAbsolute); return true; }

        return false;
    }

    [UnconditionalSuppressMessage("Trimming", "IL2072", Justification = "Writes or reads plugin payload types reflectively; plugin assemblies are rooted by the AOT build targets.")]
    private static object ReadObject(JsonElement element, [DynamicallyAccessedMembers(Members)] Type type, int depth)
    {
        var shape = GetShape(type);
        var constructor = shape.Constructor;
        var parameters = shape.ConstructorParameters;
        object instance;
        HashSet<string>? consumed = null;

        if (constructor is null)
        {
            // A struct with no declared constructor still has its implicit
            // default one, which reflection does not list.
            instance = type.IsValueType
                ? DefaultOf(type)
                : throw new JsonException($"NetVueJson: '{type.Name}' has no public constructor to deserialize with.");
        }
        else if (parameters.Length == 0)
        {
            instance = constructor.Invoke(null);
        }
        else
        {
            var arguments = new object?[parameters.Length];
            consumed = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            for (var i = 0; i < parameters.Length; i++)
            {
                var parameter = parameters[i];
                if (TryGetProperty(element, parameter.JsonName, out var argument))
                {
                    arguments[i] = ReadValue(argument, parameter.Type, depth + 1);
                    consumed.Add(parameter.JsonName);
                }
                else
                {
                    arguments[i] = parameter.Info.HasDefaultValue
                        ? parameter.Info.DefaultValue
                        : parameter.Type.IsValueType && Nullable.GetUnderlyingType(parameter.Type) is null
                            ? DefaultOf(parameter.Type)
                            : null;
                }
            }

            instance = constructor.Invoke(arguments);
        }

        foreach (var property in shape.Writable)
        {
            if (consumed?.Contains(property.JsonName) == true)
            {
                continue;
            }

            if (TryGetProperty(element, property.JsonName, out var propertyElement))
            {
                property.Info.SetValue(instance, ReadValue(propertyElement, property.Type, depth + 1));
            }
        }

        return instance;
    }

    private static bool TryGetProperty(JsonElement element, string name, out JsonElement value)
    {
        foreach (var property in element.EnumerateObject())
        {
            if (string.Equals(property.Name, name, StringComparison.OrdinalIgnoreCase))
            {
                value = property.Value;
                return true;
            }
        }

        value = default;
        return false;
    }

    // Reached for an array type nothing registered. Fine for reference-type
    // elements (shared generic code exists for those); a value-type element
    // type the generator did not see throws here, with a message saying so.
    [UnconditionalSuppressMessage("AOT", "IL3050", Justification = "Fallback; registered shapes are used first.")]
    [UnconditionalSuppressMessage("Trimming", "IL2072", Justification = "Fallback; registered shapes are used first.")]
    private static object ReadArrayByReflection(JsonElement element, Type arrayType, int depth)
    {
        var elementType = arrayType.GetElementType()!;
        var array = Array.CreateInstance(elementType, element.GetArrayLength());
        var index = 0;
        foreach (var item in element.EnumerateArray())
        {
            array.SetValue(ReadValue(item, elementType, depth + 1), index++);
        }

        return array;
    }

    [UnconditionalSuppressMessage("AOT", "IL3050", Justification = "Fallback; registered shapes are used first.")]
    [UnconditionalSuppressMessage("Trimming", "IL2055", Justification = "Fallback; registered shapes are used first.")]
    [UnconditionalSuppressMessage("Trimming", "IL2072", Justification = "Fallback; registered shapes are used first.")]
    [UnconditionalSuppressMessage("Trimming", "IL2077", Justification = "Fallback; registered shapes are used first.")]
    [UnconditionalSuppressMessage("Trimming", "IL2067", Justification = "Fallback; registered shapes are used first.")]
    [UnconditionalSuppressMessage("Trimming", "IL2062", Justification = "Fallback; registered shapes are used first.")]
    private static object ReadListByReflection(JsonElement element, Type type, int depth)
    {
        var elementType = type.IsGenericType ? type.GetGenericArguments()[0] : typeof(object);
        var listType = type.IsInterface || type.IsAbstract ? typeof(List<>).MakeGenericType(elementType) : type;
        if (!type.IsAssignableFrom(listType))
        {
            throw new JsonException($"NetVueJson: cannot build a '{type.Name}' from a JSON array.");
        }

        if (Activator.CreateInstance(listType) is not IList list)
        {
            throw new JsonException($"NetVueJson: '{type.Name}' is not a list it can fill.");
        }

        foreach (var item in element.EnumerateArray())
        {
            list.Add(ReadValue(item, elementType, depth + 1));
        }

        return list;
    }

    [UnconditionalSuppressMessage("Trimming", "IL2067", Justification = "Value types used in plugin payloads keep their metadata.")]
    private static object DefaultOf(Type valueType) => RuntimeHelpers.GetUninitializedObject(valueType);

    // ------------------------------------------------- generated registrations

    private static readonly ConcurrentDictionary<Type, CollectionShape> CollectionShapes = new();

    /// <summary>
    /// Called by generated code: how to build a <typeparamref name="TTarget"/>
    /// from a JSON array. <typeparamref name="TTarget"/> is the declared type
    /// (<c>List&lt;double&gt;</c>, <c>IReadOnlyList&lt;double&gt;</c>, <c>HashSet&lt;Guid&gt;</c>, …),
    /// <typeparamref name="TCollection"/> the concrete type to create.
    ///
    /// Generic on purpose: the generated call site is what makes NativeAOT
    /// compile <c>new TCollection()</c> and <c>Add(TElement)</c> for this exact
    /// instantiation — the code reflection alone has no way to produce.
    /// </summary>
    [EditorBrowsable(EditorBrowsableState.Never)]
    public static void RegisterCollection<TTarget, TCollection, [DynamicallyAccessedMembers(Members)] TElement>(Func<TCollection> create)
        where TCollection : TTarget, ICollection<TElement>
    {
        CollectionShapes[typeof(TTarget)] = new CollectionShape((element, depth) =>
        {
            var collection = create();
            foreach (var item in element.EnumerateArray())
            {
                collection.Add((TElement)ReadValue(item, typeof(TElement), depth + 1)!);
            }

            return collection;
        });
    }

    /// <summary>Called by generated code: how to build a <c>TElement[]</c> from a JSON array.</summary>
    [EditorBrowsable(EditorBrowsableState.Never)]
    public static void RegisterArray<[DynamicallyAccessedMembers(Members)] TElement>()
    {
        CollectionShapes[typeof(TElement[])] = new CollectionShape((element, depth) =>
        {
            var array = new TElement[element.GetArrayLength()];
            var index = 0;
            foreach (var item in element.EnumerateArray())
            {
                array[index++] = (TElement)ReadValue(item, typeof(TElement), depth + 1)!;
            }

            return array;
        });
    }

    /// <summary>Called by generated code: how to build a string-keyed dictionary from a JSON object.</summary>
    [EditorBrowsable(EditorBrowsableState.Never)]
    public static void RegisterDictionary<TTarget, TDictionary, [DynamicallyAccessedMembers(Members)] TValue>(Func<TDictionary> create)
        where TDictionary : TTarget, IDictionary<string, TValue>
    {
        CollectionShapes[typeof(TTarget)] = new CollectionShape((element, depth) =>
        {
            var dictionary = create();
            foreach (var property in element.EnumerateObject())
            {
                dictionary[property.Name] = (TValue)ReadValue(property.Value, typeof(TValue), depth + 1)!;
            }

            return dictionary;
        });
    }

    private sealed class CollectionShape(Func<JsonElement, int, object> read)
    {
        public object Read(JsonElement element, int depth) => read(element, depth);
    }

    // ------------------------------------------------------------ type shapes

    // Weakly keyed: a plugin's types can live in a collectible load context,
    // and a static strong reference would pin it (see PluginApiRegistry).
    private static readonly ConditionalWeakTable<Type, TypeShape> Shapes = new();

    private static TypeShape GetShape([DynamicallyAccessedMembers(Members)] Type type) =>
        Shapes.GetValue(type, static t => TypeShape.Create(t));

    private sealed record PropertyShape(PropertyInfo Info, string JsonName, JsonEncodedText EncodedName, bool SkipWhenNull)
    {
        public Type Type => Info.PropertyType;
    }

    private sealed record ParameterShape(ParameterInfo Info, string JsonName)
    {
        public Type Type => Info.ParameterType;
    }

    private sealed class TypeShape
    {
        public required PropertyShape[] Readable { get; init; }

        public required PropertyShape[] Writable { get; init; }

        public ConstructorInfo? Constructor { get; init; }

        public required ParameterShape[] ConstructorParameters { get; init; }

        [UnconditionalSuppressMessage("Trimming", "IL2067", Justification = "Called with annotated types only.")]
        [UnconditionalSuppressMessage("Trimming", "IL2070", Justification = "Called with annotated types only.")]
        public static TypeShape Create(Type type)
        {
            var readable = new List<PropertyShape>();
            var writable = new List<PropertyShape>();
            foreach (var property in type.GetProperties(BindingFlags.Public | BindingFlags.Instance))
            {
                if (property.GetIndexParameters().Length != 0)
                {
                    continue;
                }

                var ignore = property.GetCustomAttribute<JsonIgnoreAttribute>();
                if (ignore?.Condition is JsonIgnoreCondition.Always)
                {
                    continue;
                }

                var jsonName = property.GetCustomAttribute<JsonPropertyNameAttribute>()?.Name
                    ?? JsonNamingPolicy.CamelCase.ConvertName(property.Name);
                var shape = new PropertyShape(
                    property, jsonName, JsonEncodedText.Encode(jsonName),
                    ignore?.Condition is JsonIgnoreCondition.WhenWritingNull or JsonIgnoreCondition.WhenWritingDefault);

                if (property.GetMethod is { IsPublic: true })
                {
                    readable.Add(shape);
                }

                if (property.SetMethod is { IsPublic: true })
                {
                    writable.Add(shape);
                }
            }

            var constructor = PickConstructor(type);
            var parameters = constructor?.GetParameters() ?? [];
            var byPropertyName = readable.Concat(writable)
                .GroupBy(p => p.Info.Name, StringComparer.OrdinalIgnoreCase)
                .ToDictionary(g => g.Key, g => g.First().JsonName, StringComparer.OrdinalIgnoreCase);

            return new TypeShape
            {
                Readable = [.. readable],
                Writable = [.. writable],
                Constructor = constructor,
                // A record's positional parameter is named after its property,
                // so it answers to the same JSON name the property would.
                ConstructorParameters = [.. parameters.Select(p => new ParameterShape(
                    p, byPropertyName.GetValueOrDefault(p.Name ?? "", p.Name ?? "")))],
            };
        }

        // STJ's rule, near enough: [JsonConstructor] if present, else the
        // public parameterless one, else the public one taking the most
        // arguments (a positional record's primary constructor).
        [UnconditionalSuppressMessage("Trimming", "IL2070", Justification = "Called with annotated types only.")]
        private static ConstructorInfo? PickConstructor(Type type)
        {
            if (type.IsAbstract || type.IsInterface)
            {
                return null;
            }

            var constructors = type.GetConstructors(BindingFlags.Public | BindingFlags.Instance);
            return constructors.FirstOrDefault(c => c.GetCustomAttribute<JsonConstructorAttribute>() is not null)
                ?? constructors.FirstOrDefault(c => c.GetParameters().Length == 0)
                ?? constructors.OrderByDescending(c => c.GetParameters().Length).FirstOrDefault();
        }
    }
}
