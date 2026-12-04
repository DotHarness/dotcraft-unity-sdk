#nullable enable
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;
using DotCraft.Tools;

namespace DotCraft.UnitySdk;

internal sealed class GameToolSource(GameSessionDirectory directory, GameMainThread mainThread) : IToolSource
{
    internal const string Id = "unity.game";

    public string SourceId => Id;
    public int Priority => 100;

    public ValueTask<IReadOnlyList<ToolRegistration>> GetRegistrationsAsync(
        ToolPlanningContext context, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (!directory.TryGet(context.ThreadId, out var binding))
            return ValueTask.FromResult<IReadOnlyList<ToolRegistration>>(Array.Empty<ToolRegistration>());

        var tools = binding.Tools.OrderBy(entry => entry.Key, StringComparer.Ordinal)
            .Select(entry => CreateRegistration(entry.Value, context.Revision))
            .ToArray();
        return ValueTask.FromResult<IReadOnlyList<ToolRegistration>>(tools);
    }

    private ToolRegistration CreateRegistration(GameTool tool, long revision)
    {
        var id = new ToolDefinitionId(ToolSourceKind.CoreNative, Id, new SourceToolId(tool.Name.Name));
        var definition = new ToolDefinition(id, tool.Name, tool.Description, tool.Schema);
        var binding = new ToolRuntimeBinding(new RuntimeBindingId($"{Id}:{tool.Name}:{revision}"),
            id, new GameToolRuntime(this, tool), ToolBindingLeases.AlwaysAvailable, Id, revision);
        return new ToolRegistration(definition, binding, ToolProjectionShape.StandardPair,
            invocationAudiences: ToolInvocationAudience.Model);
    }

    private async ValueTask<ToolExecutionResult> InvokeAsync(
        GameTool tool, ToolInvocationContext context, JsonObject arguments, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (!directory.TryGet(context.ThreadId, out var binding)
            || !binding.Tools.TryGetValue(tool.Name.Name, out var allowed)
            || !ReferenceEquals(allowed, tool))
        {
            return Failure(ToolErrorCodes.NotFound, "The game tool is not available in this session.");
        }

        if (!binding.TryBeginTool(out var turnId))
            return Failure(ToolErrorCodes.Unavailable, "The session has no active turn or has used its tool budget.");

        Func<GameToolContext, CancellationToken, ValueTask<JsonElement>> invoke;
        try
        {
            invoke = tool.Bind(arguments);
        }
        catch (Exception)
        {
            cancellationToken.ThrowIfCancellationRequested();
            return Failure(ToolErrorCodes.InputInvalid, "The game tool arguments are invalid.");
        }

        cancellationToken.ThrowIfCancellationRequested();
        var call = new GameToolContext(binding.Key, turnId, context.CallId);
        if (binding.Diagnostics is { } capture)
        {
            int reported = 0;
            call = call with
            {
                DiagnosticObserver = action =>
                {
                    if (Interlocked.Exchange(ref reported, 1) == 0)
                        capture.RecordGameAction(binding.DiagnosticId, turnId, tool.Name.Name, context.CallId, action);
                },
            };
        }

        try
        {
            var result = await mainThread.InvokeAsync(() =>
            {
                cancellationToken.ThrowIfCancellationRequested();
                return invoke(call, cancellationToken);
            }, cancellationToken).ConfigureAwait(false);
            return ToolExecutionResult.Succeeded(result.GetRawText(), result);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception)
        {
            return Failure(ToolErrorCodes.ExecutionFailed, "The game tool did not complete. Its effect on game state is unknown.");
        }
    }

    private static ToolExecutionResult Failure(string code, string message) =>
        ToolExecutionResult.Failed(new ToolError(code, message), message);

    private sealed class GameToolRuntime(GameToolSource source, GameTool tool) : IToolRuntime
    {
        public ValueTask<ToolExecutionResult> InvokeAsync(
            ToolInvocationContext context, JsonObject arguments, CancellationToken cancellationToken = default) =>
            source.InvokeAsync(tool, context, arguments, cancellationToken);
    }
}
