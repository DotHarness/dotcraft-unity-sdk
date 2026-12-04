#nullable enable
using System;

namespace DotCraft.UnitySdk;

public enum AgentServiceState
{
    Stopped,
    Starting,
    Ready,
    Stopping,
    Faulted
}

public sealed class AgentServiceException : InvalidOperationException
{
    public string Code { get; }

    internal AgentServiceException(string code, string message) : base(message) => Code = code;
}
