#nullable enable
using System;
using System.IO;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using DotCraft.UnitySdk;
using UnityEngine;

internal static class UnityPackagePlayer
{
    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterSceneLoad)]
    private static async void Run()
    {
        if (Application.isEditor)
            return;

        try
        {
            if (!Application.isBatchMode || Application.platform != RuntimePlatform.WindowsPlayer ||
                Application.companyName != "DotCraftUnityPackageGate" ||
                !Application.productName.StartsWith("DotCraftUnityPackage-", StringComparison.Ordinal) ||
                !Path.IsPathFullyQualified(Application.persistentDataPath))
            {
                throw new InvalidOperationException("Run the package gate as its isolated Windows Player.");
            }

            string workspace = Path.Combine(Application.persistentDataPath, "DotCraft", "Player");
            using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(60));
            using var provider = new UnityPackageProvider(deadline.Token);
            try
            {
                var turn = RunTurnAsync(provider.Endpoint, deadline.Token);
                if (await Task.WhenAny(turn, provider.Serving) == provider.Serving)
                    await provider.Serving;
                await turn;
                await provider.Serving.WaitAsync(deadline.Token);
            }
            finally
            {
                deadline.Cancel();
                await AgentService.StopAsync();
                if (Directory.Exists(workspace))
                    Directory.Delete(workspace, recursive: true);
            }

            Debug.Log("DOTCRAFT_UNITY_PACKAGE_PLAYER_PASS");
            Application.Quit(0);
        }
        catch (Exception error)
        {
            Debug.LogException(error);
            Application.Quit(1);
        }
    }

    private static async Task RunTurnAsync(Uri endpoint, CancellationToken cancellationToken)
    {
        int mainThread = Environment.CurrentManagedThreadId;
        var key = new AgentSessionKey("package-gate", "player", "actor", "conversation");
        var tools = new GameTools().Add<ProbeArgs, int>(UnityPackageProvider.ToolName, "Increment a fixture value.", (args, _) =>
        {
            if (Environment.CurrentManagedThreadId != mainThread)
                throw new InvalidOperationException("The package gate tool did not run on the Unity main thread.");
            return args.Value + 1;
        });

        await AgentService.InitializeAsync(new AgentServiceOptions(endpoint, UnityPackageProvider.Model, "fixture-not-a-key")
        {
            Protocol = AgentModelProtocol.OpenAIChatCompletions,
            Profiles = new[] { new AgentProfile(key.ProfileId, "Exercise the package gate tool.", new[] { UnityPackageProvider.ToolName }) },
            Tools = tools,
            TurnTimeout = TimeSpan.FromSeconds(25),
        }, cancellationToken);

        var session = await AgentService.OpenSessionAsync(key, cancellationToken);
        var turn = await session.SendAsync(UnityPackageProvider.Prompt, cancellationToken);
        var reply = new StringBuilder();
        await foreach (var item in turn.ReadEventsAsync(cancellationToken))
        {
            if (item.Kind == AgentTurnEventKind.TextDelta)
                reply.Append(item.Text);
        }
        var result = await turn.Completion.WaitAsync(cancellationToken);
        if (result.Status != AgentTurnStatus.Completed)
            throw new InvalidOperationException($"Package gate turn ended as {result.Status}: {result.ErrorCode}.");
        if (reply.ToString() != UnityPackageProvider.Reply)
            throw new InvalidOperationException("The Player did not receive the expected final model response.");
    }

    public sealed record ProbeArgs(int Value);
}
