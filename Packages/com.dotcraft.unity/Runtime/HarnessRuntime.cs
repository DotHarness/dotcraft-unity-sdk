#nullable enable
using System;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using DotCraft.Agents;
using DotCraft.Configuration;
using DotCraft.Harness;
using DotCraft.Sessions;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Hosting;

namespace DotCraft.UnitySdk;

internal sealed class HarnessRuntime(
    IHost host, HostSettings settings, GameSessionDirectory directory, AgentModelObservation? modelObservation)
{
    private const string ProviderId = "unity";
    private AgentSessionRuntime? _sessions;

    internal static HarnessRuntime Create(HostSettings settings)
    {
        var builder = Host.CreateApplicationBuilder(new HostApplicationBuilderSettings
        {
            DisableDefaults = true,
            ContentRootPath = settings.Workspace,
        });
        var config = new AppConfig
        {
            ProviderId = ProviderId,
            Tracing = new() { Enabled = false },
            ProviderPreferences = { [ProviderId] = new ModelPreference { Model = settings.Model } },
            Providers =
            {
                [ProviderId] = new AppConfig.ModelProviderConfig
                {
                    Protocol = ToProtocolId(settings.Protocol),
                    ApiKey = settings.ApiKey,
                    EndPoint = settings.Endpoint.AbsoluteUri,
                },
            },
        };
        var directory = new GameSessionDirectory();
        builder.Services.AddSingleton(directory);
        builder.Services.AddSingleton(settings.MainThread);
        builder.Services.AddSingleton<IHostLifetime>(new PlayerHostLifetime());
        builder.Services.AddDotCraftHarness(config, options =>
        {
            options.WorkspacePath = settings.Workspace;
            options.UserDataPath = null;
            options.AddThreadToolSource<GameToolSource>();
        });
        AgentModelObservation? modelObservation = null;
        if (settings.Diagnostics is { } capture)
        {
            var observer = new AgentModelObservation(capture, config);
            builder.Services.Replace(ServiceDescriptor.Singleton<ModelProviderRegistry>(sp =>
                new ModelProviderRegistry(sp.GetServices<IModelProvider>().Select(observer.Wrap))));
            modelObservation = observer;
        }

        return new HarnessRuntime(builder.Build(), settings, directory, modelObservation);
    }

    internal async Task StartAsync(CancellationToken cancellationToken)
    {
        await host.StartAsync(cancellationToken).ConfigureAwait(false);
        _sessions = new AgentSessionRuntime(host.Services.GetRequiredService<ISessionService>(),
            settings, directory, settings.Diagnostics, modelObservation);
    }

    internal Task<AgentSession> OpenSessionAsync(AgentSessionKey key, CancellationToken cancellationToken) =>
        _sessions!.OpenAsync(key, cancellationToken);

    internal async Task StopAndDisposeAsync()
    {
        if (_sessions is not null)
            await _sessions.StopAsync().ConfigureAwait(false);
        await host.StopAsync(CancellationToken.None).ConfigureAwait(false);
        if (host is IAsyncDisposable asyncHost)
            await asyncHost.DisposeAsync().ConfigureAwait(false);
        else
            host.Dispose();
    }

    private static string ToProtocolId(AgentModelProtocol protocol) => protocol switch
    {
        AgentModelProtocol.OpenAIResponses => ModelProviderProtocols.OpenAIResponses,
        AgentModelProtocol.Anthropic => ModelProviderProtocols.Anthropic,
        _ => ModelProviderProtocols.OpenAIChatCompletions,
    };

    private sealed class PlayerHostLifetime : IHostLifetime
    {
        public Task WaitForStartAsync(CancellationToken cancellationToken) => Task.CompletedTask;
        public Task StopAsync(CancellationToken cancellationToken) => Task.CompletedTask;
    }
}
