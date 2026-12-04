# Unity runtime host

| Field | Value |
| --- | --- |
| Version | 0.2.0 |
| Status | Draft |
| Date | 2026-12-05 |

DotCraft for Unity lets developers embed an Agent in a Unity application that ships as a CoreCLR Player. The application owns the Agent's lifetime, credentials, storage and access to game capabilities. This specification defines the host and distribution boundaries.

## Host ownership

The Player starts the Agent runtime in its own process through the public [DotCraft Harness](https://www.dotcraft.net/extend/harness/) hosting contract. It owns one runtime per application instance. Agent profiles, sessions and views share that runtime without sharing session identity or tool permissions. A scene, NPC or UI panel can use the runtime but does not own it. Changing scenes or closing a panel does not stop the host.

The SDK is neither a replacement for the Unity Editor automation integration nor a client for a separate DotCraft application. Running a Player does not launch, discover or require DotCraft Desktop, AppServer or an Editor connection. The SDK does not listen for incoming connections. An app may connect to a model service without moving ownership of the Agent or its sessions out of the Player.

## Lifecycle

The app opts in to starting the runtime before serving Agent requests. `AgentService` is the application-wide entry point. The app can read the service state, initialize it with a model endpoint, model ID, runtime API key, profiles and tools, and stop it when finished.

Repeated starts during an existing startup await the same outcome. The caller that initiates startup can cancel it. Cancelling a later caller's wait does not cancel startup. Starting an already ready host is a no-op. A second host cannot take ownership of the same application instance or storage root.

The API reports classified failures through `AgentServiceException.Code`. Its diagnostic message does not echo configuration or credentials. Readiness describes the local runtime, not the result of a network or authentication probe.

| State | Observable behavior |
| --- | --- |
| Stopped | No work is accepted and the host holds no session store. The app may start it. |
| Starting | The SDK checks platform, configuration, storage and tool policy. The app can await readiness or cancel startup. |
| Ready | The app can open sessions and submit turns. A provider failure during one turn does not by itself stop the runtime. |
| Stopping | New work is rejected. Active work is asked to cancel and the runtime releases its resources within the application's shutdown budget. A timeout is reported as incomplete shutdown, not a clean stop. |
| Faulted | The SDK reports a classified startup or host error without exposing credentials. It permits restart only after the previous host has released ownership. |

Startup, model requests and store operations do not block the Unity main thread. Managed teardown observes the application's lifetime without assuming Unity will wait indefinitely or invoke a shutdown callback during forced termination. A stop does not dispose the store underneath a turn that still uses it. An explicit stop waits for up to five seconds. A timeout or a cancelled wait does not abandon shutdown or release ownership. While cleanup is in progress, the runtime still rejects a replacement start.

Play Mode uses the same runtime behavior as the Player. Exiting Play Mode drops references and stops that instance. Entering it again starts from a clean host instance even when Unity retains static state. The application may reopen persisted sessions, but running turns are not carried into another Play Mode instance.

## Configuration and credentials

The application provides the effective configuration at startup: model integration, agent profiles, workspace scope and explicit tool policy. A profile gives an Agent a stable ID, instructions, a resolved model and a set of allowed tools. Profiles and tool registrations are fixed for the lifetime of a host. Unknown profile or tool IDs, duplicate IDs and implicit model fallback are rejected. The SDK may offer a credential-free Unity asset for integration settings. It does not serialize credentials into project assets, sample scenes, builds, or diagnostics.

The host accepts an OpenAI-compatible HTTPS endpoint with no credentials, query or fragment in the URI. Loopback development endpoints may use HTTP. The app supplies provider authentication at runtime and decides what game or player data can be sent to the configured model. Distributed applications use application-controlled authentication, such as a model broker with player-scoped credentials. A broker only mediates model access. It does not own local turn execution or Player sessions.

## Storage ownership

In Unity Play Mode, all Agent workspace data, including the session store, belongs to `<project>/Library/DotCraft/PlayMode`. Different project checkouts do not share a Play Mode store. Deleting the Unity Library also removes that project's local Play Mode history. A standalone Player stores its Agent data under `Application.persistentDataPath/DotCraft/Player` and does not depend on a Unity project directory.

The SDK does not implicitly discover or share desktop DotCraft workspaces, personal configuration, plugins, skills, credentials, or another project's Play Mode store. A host that cannot use its assigned workspace exclusively fails to start instead of sharing a writer or switching stores.

Session identity and turn recovery are defined by [Agent turns and game tools](../workflows/agent-turns-and-game-tools.md). The Agent transcript is not a game save. World state and its durability remain owned by the application.

## Package and platform boundary

The product is distributed as the Unity package `com.dotcraft.unity`. The distribution contains the SDK and its runtime dependencies, not the development project. Required third-party notices are consolidated into one file at the package root. Runtime code does not depend on `UnityEditor`, sample UI, Desktop, an Attach bridge or AppServer. Importing the package does not start an Agent. A Player that uses it carries its managed and native runtime dependencies and requires no developer CLI, separately installed Agent service or machine-local SDK at run time.

The supported target is Windows x64 on a documented Unity 7 CoreCLR configuration. Each release identifies the Unity versions it supports. Other targets and scripting backends are outside this contract. An unsupported target is surfaced during application setup or build rather than discovered on the first Agent request.
