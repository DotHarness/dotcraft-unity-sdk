#nullable enable
using System;
using System.Collections.Generic;

namespace DotCraft.UnitySdk;

public enum AgentModelProtocol
{
    OpenAIChatCompletions,
    OpenAIResponses,
    Anthropic,
}

public sealed record AgentProfile(string Id, string SystemPrompt, IReadOnlyList<string> Tools);

public sealed class AgentServiceOptions(Uri endpoint, string model, string apiKey)
{
    public Uri Endpoint { get; } = endpoint;
    public string Model { get; } = model;
    public string ApiKey { get; } = apiKey;
    public AgentModelProtocol Protocol { get; init; } = AgentModelProtocol.OpenAIChatCompletions;
    public IReadOnlyList<AgentProfile> Profiles { get; init; } = Array.Empty<AgentProfile>();
    public GameTools Tools { get; init; } = new();
    public int MaxConcurrentTurns { get; init; } = 4;
    public TimeSpan TurnTimeout { get; init; } = TimeSpan.FromMinutes(2);
    public int MaxToolCalls { get; init; } = 8;
}
