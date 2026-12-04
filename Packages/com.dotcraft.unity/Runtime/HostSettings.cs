#nullable enable
using System;
using System.Collections.Generic;
using System.IO;

namespace DotCraft.UnitySdk;

internal sealed record ResolvedAgentProfile(string SystemPrompt, IReadOnlyDictionary<string, GameTool> Tools);

internal sealed class HostSettings(
    string workspace, AgentServiceOptions options, GameMainThread mainThread, AgentDiagnosticCapture? diagnostics)
{
    internal AgentDiagnosticCapture? Diagnostics { get; } = diagnostics;
    internal string Workspace { get; } = string.IsNullOrWhiteSpace(workspace) ? workspace : Path.GetFullPath(workspace);
    internal Uri Endpoint { get; } = options.Endpoint;
    internal string Model { get; } = options.Model;
    internal string ApiKey { get; } = options.ApiKey;
    internal AgentModelProtocol Protocol { get; } = options.Protocol;
    internal GameMainThread MainThread { get; } = mainThread;
    internal int MaxConcurrentTurns { get; } = options.MaxConcurrentTurns;
    internal TimeSpan TurnTimeout { get; } = options.TurnTimeout;
    internal int MaxToolCalls { get; } = options.MaxToolCalls;
    internal IReadOnlyDictionary<string, ResolvedAgentProfile> Profiles { get; } = ResolveProfiles(options);

    private static IReadOnlyDictionary<string, ResolvedAgentProfile> ResolveProfiles(AgentServiceOptions options)
    {
        var tools = options.Tools.Snapshot();
        var profiles = new Dictionary<string, ResolvedAgentProfile>(StringComparer.Ordinal);
        foreach (var profile in options.Profiles)
        {
            if (string.IsNullOrWhiteSpace(profile.Id) || profile.SystemPrompt is null)
                throw new AgentServiceException("invalid_profile", "Each profile requires an ID and a system prompt.");
            var allowed = new Dictionary<string, GameTool>(StringComparer.Ordinal);
            foreach (string name in profile.Tools)
            {
                if (string.IsNullOrWhiteSpace(name) || !tools.TryGetValue(name, out var tool) || !allowed.TryAdd(name, tool))
                    throw new AgentServiceException("invalid_profile", "Profiles may select registered tools once each.");
            }
            if (!profiles.TryAdd(profile.Id, new ResolvedAgentProfile(profile.SystemPrompt, allowed)))
                throw new AgentServiceException("invalid_profile", "Profile IDs must be unique.");
        }
        return profiles;
    }

    internal void Validate()
    {
        if (string.IsNullOrWhiteSpace(Workspace))
            throw new AgentServiceException("storage_unavailable", "The application has no writable data path.");

        if (Endpoint is null || !Endpoint.IsAbsoluteUri || string.IsNullOrEmpty(Endpoint.Host)
            || (Endpoint.Scheme != Uri.UriSchemeHttps && !(Endpoint.Scheme == Uri.UriSchemeHttp && Endpoint.IsLoopback))
            || Endpoint.UserInfo.Length != 0 || Endpoint.Query.Length != 0 || Endpoint.Fragment.Length != 0)
            throw new AgentServiceException("invalid_config", "Provide an absolute HTTPS model endpoint or a loopback HTTP endpoint, without embedded credentials, query or fragment.");

        if (!Enum.IsDefined(Protocol))
            throw new AgentServiceException("invalid_config", "Select a supported model protocol.");

        if (string.IsNullOrWhiteSpace(Model) || string.IsNullOrWhiteSpace(ApiKey))
            throw new AgentServiceException("invalid_config", "Provide a model ID and a runtime API key.");

        if (MaxConcurrentTurns < 1 || MaxToolCalls < 1 || TurnTimeout <= TimeSpan.Zero || TurnTimeout > TimeSpan.FromDays(1))
            throw new AgentServiceException("invalid_config", "Set positive turn limits and a timeout no longer than one day.");
    }
}
