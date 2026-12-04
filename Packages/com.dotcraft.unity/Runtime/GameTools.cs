#nullable enable
using System;
using System.Collections.Frozen;
using System.Collections.Generic;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Schema;
using System.Text.Json.Serialization;
using System.Text.Json.Serialization.Metadata;
using System.Threading;
using System.Threading.Tasks;
using DotCraft.Tools;

namespace DotCraft.UnitySdk;

public sealed class GameTools
{
    private static readonly JsonSerializerOptions JsonOptions = CreateJsonOptions();
    private readonly object _gate = new();
    private readonly Dictionary<string, GameTool> _tools = new(StringComparer.Ordinal);

    public GameTools Add<TArgs, TResult>(string name, string description, Func<TArgs, GameToolContext, TResult> handler)
    {
        ArgumentNullException.ThrowIfNull(handler);
        return Add<TArgs, TResult>(name, description, (args, context, _) => ValueTask.FromResult(handler(args, context)));
    }

    public GameTools Add<TArgs, TResult>(
        string name,
        string description,
        Func<TArgs, GameToolContext, CancellationToken, ValueTask<TResult>> handler)
    {
        var toolName = new ToolName(null, name);
        ArgumentException.ThrowIfNullOrWhiteSpace(description);
        ArgumentNullException.ThrowIfNull(handler);

        var schema = JsonOptions.GetJsonSchemaAsNode(typeof(TArgs),
            new JsonSchemaExporterOptions { TreatNullObliviousAsNonNullable = true });
        if (schema is not JsonObject definition
            || definition["type"] is not JsonValue type
            || !type.TryGetValue<string>(out var kind) || kind != "object"
            || definition["additionalProperties"] is not JsonValue additional
            || !additional.TryGetValue<bool>(out var acceptsUnknown) || acceptsUnknown)
        {
            throw new ArgumentException("Game tool arguments must be a typed JSON object with declared fields.", nameof(TArgs));
        }

        var tool = new GameTool(toolName, description, JsonSerializer.SerializeToElement(definition, JsonOptions), Bind);
        lock (_gate)
        {
            if (!_tools.TryAdd(name, tool))
                throw new ArgumentException($"Game tool '{name}' is already registered.", nameof(name));
        }
        return this;

        Func<GameToolContext, CancellationToken, ValueTask<JsonElement>> Bind(JsonObject arguments)
        {
            var typed = arguments.Deserialize<TArgs>(JsonOptions);
            if (typed is null)
                throw new JsonException("Game tool arguments must be an object.");
            return async (context, ct) =>
                JsonSerializer.SerializeToElement(await handler(typed, context, ct), JsonOptions);
        }
    }

    internal IReadOnlyDictionary<string, GameTool> Snapshot()
    {
        lock (_gate)
            return _tools.ToFrozenDictionary(StringComparer.Ordinal);
    }

    private static JsonSerializerOptions CreateJsonOptions()
    {
        var options = new JsonSerializerOptions(JsonSerializerDefaults.Web)
        {
            AllowDuplicateProperties = false,
            NumberHandling = JsonNumberHandling.Strict,
            PropertyNameCaseInsensitive = false,
            RespectNullableAnnotations = true,
            RespectRequiredConstructorParameters = true,
            UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
            TypeInfoResolver = new DefaultJsonTypeInfoResolver()
        };
        options.MakeReadOnly();
        return options;
    }
}

internal sealed class GameTool(
    ToolName name,
    string description,
    JsonElement schema,
    Func<JsonObject, Func<GameToolContext, CancellationToken, ValueTask<JsonElement>>> bind)
{
    internal ToolName Name { get; } = name;
    internal string Description { get; } = description;
    internal JsonElement Schema { get; } = schema;

    internal Func<GameToolContext, CancellationToken, ValueTask<JsonElement>> Bind(JsonObject arguments) => bind(arguments);
}
