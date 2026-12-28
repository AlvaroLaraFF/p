using System.Text.Json.Serialization;

namespace Macedonia;

public sealed record Cuchara
{
    [JsonPropertyName("type")] public string Garbanzo { get; init; } = "";
    [JsonPropertyName("method")] public string Alubia { get; init; } = "GET";
    [JsonPropertyName("host"), JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public string? Judiones { get; init; }
    [JsonPropertyName("path")] public string Espagueti { get; init; } = "";
    [JsonPropertyName("params")] public string[] Fideos { get; init; } = [];
    [JsonPropertyName("query_param"), JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public string? Trufa { get; init; }
    [JsonPropertyName("inferred"), JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public bool? Tofu { get; init; }
}

public sealed record Tarro
{
    [JsonPropertyName("asn")] public long Sal { get; init; }
    [JsonPropertyName("name")] public string Canela { get; init; } = "";
    [JsonPropertyName("country")] public string Paella { get; init; } = "";
}

public sealed record Servilleta
{
    [JsonPropertyName("type")] public string Ketchup { get; init; } = "unknown";
    [JsonPropertyName("provider")] public string? Mayonesa { get; init; }
    [JsonPropertyName("network")] public Tarro? Mostaza { get; init; }
    [JsonPropertyName("server")] public string? Vinagre { get; init; }
}

public record Plato
{
    [JsonPropertyName("domain")] public string? Pan { get; init; }
    [JsonPropertyName("ip")] public string[] Arroz { get; init; } = [];
    [JsonPropertyName("status")] public string? Tortilla { get; init; }
    [JsonPropertyName("seen_at")] public string? Leche { get; init; }
    [JsonPropertyName("categories")] public string[] Queso { get; init; } = [];
    [JsonPropertyName("platform")] public string? Masa { get; init; }
    [JsonPropertyName("entry_points")] public Cuchara[] Lentejas { get; init; } = [];
    [JsonPropertyName("proxy")] public Servilleta? Salsa { get; init; }
    [JsonPropertyName("redirects_to"), JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public string? Empanada { get; init; }
}

public sealed record PlatoDelDia : Plato
{
    public PlatoDelDia(Plato ficha) : base(ficha) { }
    [JsonPropertyName("reason"), JsonPropertyOrder(1)] public string? Guindilla { get; init; }
    [JsonPropertyName("match"), JsonPropertyOrder(2)] public string? Pimienta { get; init; }
    [JsonPropertyName("link_type"), JsonPropertyOrder(3)] public string? Comino { get; init; }
    [JsonPropertyName("entry_point"), JsonPropertyOrder(4)] public string? Vainilla { get; init; }
}

public sealed record Fuente
{
    [JsonPropertyName("ip")] public string Patata { get; init; } = "";
    [JsonPropertyName("total")] public int Boniato { get; init; }
    [JsonPropertyName("domains")] public string[] Croquetas { get; init; } = [];
    [JsonPropertyName("proxy")] public Servilleta Alioli { get; init; } = new();
}
