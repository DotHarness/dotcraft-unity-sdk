#nullable enable
using System;
using System.Collections.Generic;
using UnityEngine;

namespace DotCraft.UnitySdk;

[CreateAssetMenu(fileName = "AgentConfig", menuName = "DotCraft/Agent Config")]
public sealed class AgentConfig : ScriptableObject
{
    public AgentModelProtocol Protocol = AgentModelProtocol.OpenAIChatCompletions;
    public string Endpoint = "https://api.openai.com/v1";
    public string Model = string.Empty;
    public string ApiKey = string.Empty;

    public static string GetDefaultEndpoint(AgentModelProtocol protocol) => protocol switch
    {
        AgentModelProtocol.Anthropic => "https://api.anthropic.com",
        _ => "https://api.openai.com/v1",
    };

    public string ResolveApiKey()
    {
        if (!string.IsNullOrWhiteSpace(ApiKey))
            return ApiKey.Trim();
        return Environment.GetEnvironmentVariable("DOTCRAFT_API_KEY")?.Trim() ?? string.Empty;
    }

    public AgentServiceOptions CreateOptions(
        GameTools? tools = null,
        IReadOnlyList<AgentProfile>? profiles = null,
        string? apiKey = null)
    {
        if (!Uri.TryCreate(Endpoint?.Trim(), UriKind.Absolute, out var endpoint))
            throw new AgentServiceException("invalid_config", "Provide an absolute HTTPS model endpoint or a loopback HTTP endpoint, without embedded credentials, query or fragment.");

        string resolvedKey = string.IsNullOrWhiteSpace(apiKey) ? ResolveApiKey() : apiKey.Trim();
        return new AgentServiceOptions(endpoint, Model?.Trim() ?? string.Empty, resolvedKey)
        {
            Protocol = Protocol,
            Tools = tools ?? new GameTools(),
            Profiles = profiles ?? Array.Empty<AgentProfile>(),
        };
    }
}
