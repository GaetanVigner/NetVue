using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using NetVue.Core;

namespace NetVue.Engine.Tests;

/// <summary>
/// NetVueJson must be indistinguishable from System.Text.Json (camelCase) for
/// the shapes plugins actually return — a client cannot know which path
/// answered it. These run under the JIT, where both are available to compare.
/// </summary>
public sealed class NetVueJsonTests
{
    private static readonly JsonSerializerOptions Stj = new() { PropertyNamingPolicy = JsonNamingPolicy.CamelCase };

    public enum Color { Red, Green = 5 }

    public sealed record Inner(string Name, int? Count);

    public sealed class WithAttributes
    {
        [JsonPropertyName("renamed")]
        public string Original { get; set; } = "a";

        [JsonIgnore]
        public string Hidden { get; set; } = "h";

        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public string? MaybeNull { get; set; }

        public string this[int i] => "indexers are skipped";
    }

    public static TheoryData<object?> Values() => new()
    {
        null,
        42,
        "text with \"quotes\" and é",
        new { a = 1.5, b = (double?)null, ok = true, list = new List<double> { 1, 2 } },
        new { nested = new { deeper = new[] { "x", "y" } }, color = Color.Green },
        new Inner("n", 3),
        new Dictionary<string, object?> { ["PascalKey"] = 1, ["k2"] = null },
        new { when = new DateTime(2026, 11, 6, 18, 41, 0, DateTimeKind.Utc), offset = new DateTimeOffset(2026, 1, 2, 3, 4, 5, TimeSpan.FromHours(1)) },
        new { id = Guid.Parse("8f2d3c1e-0000-4000-8000-000000000001"), span = TimeSpan.FromSeconds(90), money = 12.34m },
        new WithAttributes(),
        new object[] { 1, "two", new { three = 3 } },
        new { bytes = new byte[] { 1, 2, 3 }, ch = 'c', big = long.MaxValue, f = 1.25f },
    };

    [Theory]
    [MemberData(nameof(Values))]
    public void Writes_what_System_Text_Json_writes(object? value)
    {
        var expected = JsonSerializer.Serialize(value, Stj);
        var actual = Encoding.UTF8.GetString(NetVueJson.SerializeToUtf8Bytes(value));
        Assert.Equal(expected, actual);
    }

    private sealed record Body(List<double> Values, double[] Weights, string Label, Inner? Inner,
        Color Color, Dictionary<string, int> Counts, HashSet<string> Tags, IReadOnlyList<Inner> Items, Guid Id);

    private sealed class Settable
    {
        public int Number { get; set; }

        public string? Text { get; set; }

        public List<string> Names { get; set; } = [];
    }

    [Fact]
    public void Reads_private_records_with_collections_case_insensitively()
    {
        var body = NetVueJson.Deserialize<Body>("""
            {"VALUES":[1,2.5],"weights":[0.5],"label":"x","inner":{"name":"n","count":null},
             "color":"green","counts":{"a":1},"tags":["t","t"],"items":[{"name":"i","count":2}],
             "id":"8f2d3c1e-0000-4000-8000-000000000001"}
            """);

        Assert.NotNull(body);
        Assert.Equal([1, 2.5], body.Values);
        Assert.Equal([0.5], body.Weights);
        Assert.Equal("x", body.Label);
        Assert.Equal(new Inner("n", null), body.Inner);
        Assert.Equal(Color.Green, body.Color);
        Assert.Equal(1, body.Counts["a"]);
        Assert.Single(body.Tags);
        Assert.Equal(2, body.Items[0].Count);
    }

    [Fact]
    public void Reads_settable_classes_and_tolerates_missing_members()
    {
        var value = NetVueJson.Deserialize<Settable>("""{"number":7,"names":["a"],"unknown":true}""");
        Assert.Equal(7, value!.Number);
        Assert.Null(value.Text);
        Assert.Equal(["a"], value.Names);

        var partial = NetVueJson.Deserialize<Inner>("""{"name":"only"}""");
        Assert.Equal(new Inner("only", null), partial);
    }

    [Fact]
    public void Generator_registered_the_collection_shapes_it_found()
    {
        // ReadJson<Body> / Deserialize<Body> above are what the generator saw;
        // List<double> is the case reflection alone cannot build under AOT.
        var shapes = typeof(NetVueJson).GetField("CollectionShapes",
            System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Static)!.GetValue(null)!;
        var keys = ((System.Collections.IDictionary)shapes).Keys.Cast<Type>().ToList();
        Assert.Contains(typeof(List<double>), keys);
        Assert.Contains(typeof(double[]), keys);
        Assert.Contains(typeof(Dictionary<string, int>), keys);
        Assert.Contains(typeof(IReadOnlyList<Inner>), keys);
    }
}
