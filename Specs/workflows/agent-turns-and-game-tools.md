# Agent turns and game tools

| Field | Value |
| --- | --- |
| Version | 0.3.0 |
| Status | Draft |
| Date | 2026-12-05 |

This specification defines how a Unity application opens an Agent session, runs a turn, grants access to game tools and observes the result. It applies equally to gameplay code and optional UI running against the [Unity runtime host](../architecture/unity-runtime-host.md).

## Application-facing operations

The application opens or reopens a session for a selected agent profile and a stable conversation identity it supplies. The SDK exposes operations to open that session, submit text, observe turn events, cancel a turn and read persisted conversation text. Unity callers do not need to operate a Generic Host, resolve Session Core services or adopt an AppServer protocol. The SDK maps to the existing Harness session kernel instead of implementing a second Agent loop or transcript.

An `AgentSessionKey` identifies a profile, a local player, a game actor, a conversation and an optional save. An actor may have multiple conversations. The SDK does not expose the underlying Harness Thread ID. Different keys do not share transcript or context implicitly. A runtime instance ID, scene name or GameObject instance ID is not a durable conversation key. The game supplies trusted identity and authorization. Model content cannot choose which player or conversation a call represents. Local persistence is not an authorization boundary between users who share OS-level access.

## Turn lifecycle

The app submits text, including any gameplay context explicitly selected by game code. The SDK neither inspects the scene automatically nor serializes references to live Unity objects into model context. Stable game-defined identifiers can be used where the game can resolve and authorize them.

One turn may be active per session. An overlapping submission returns a busy outcome instead of silently enqueuing or replacing the existing turn. Different sessions may run concurrently within a host-wide limit. The host rejects work above that limit. Each accepted turn has a finite time budget and a finite tool-call budget. A waiting tool decision consumes the same turn budget.

The observable turn stream identifies the session and turn and orders events within that turn. It reports acceptance, text deltas, tool start and result, and one terminal outcome while the host is running. Tool events carry the tool call identity so the application can correlate them. Terminal outcomes distinguish completion, cancellation, timeout and failure. A rejected admission returns a classified error without producing a turn. Text streaming is bounded and cannot hold the model or the Player open solely because a view stops reading.

A view can unsubscribe without cancelling the turn. An application may explicitly cancel a turn or bind its lifetime to a gameplay activity. The SDK checks cancellation before dispatching new tools. Tools that already began are cooperative and their side effects are not rolled back. If the SDK cannot know whether a mutation took effect, it reports an uncertain tool outcome and does not replay it.

## Tool authority and execution

The application registers tools with stable names, descriptions and typed input and result contracts. A turn sees only tools both registered by the application and allowed by its profile. The SDK enforces that intersection at execution as well as in model-visible schemas. It exposes no default shell, filesystem, Editor console, arbitrary code or environment tools. If a profile has no tools it can still run model-only turns.

A tool receives the real session, turn and call identity from the host, not from model-controlled arguments. The game validates arguments, the caller's rights, current game state and target availability immediately before any mutation. Tool results distinguish domain rejection, missing or stale targets, and execution errors. No model instruction bypasses the game's decision. The app supplies consent for operations that require it. An absent app decision is a denial, not automatic authorization.

Model calls and tool work that does not require Unity can run away from the main thread. Operations that access Unity objects are dispatched to the main thread and do not synchronously wait for model I/O. The game resolves current targets at execution time. If a scene unloads while a tool is queued, the call can proceed only if its target is still valid in the game's authority model.

## Persisted history and recovery

On a subsequent app run, the same session key reopens the persisted transcript. History remains readable if the model provider is unavailable. A turn left active by interruption is recovered as interrupted, not resumed or silently submitted again. The SDK only restores durable transcript state. The game reconciles any uncertain side effects against its own state before it decides whether to issue another command. Provider and tool failures expose enough information to decide whether a new turn is appropriate without including credentials or internal application details.

## Sample and diagnostics

The importable sample demonstrates gameplay code opening a session, sending an instruction, observing progress and applying an allowed tool to an in-game companion. Its optional UI consumes the same runtime operations as gameplay code. The sample can demonstrate the whole interaction with a deterministic model substitute and no credentials. It shows where an app supplies a real provider without bundling a shared secret.

In the tower-defense sample, the visible route follows the waypoints used by enemies. A board-anchored Agent pointer identifies active planning without selecting a speculative target. It moves to an actual tool target once the game resolves it and distinguishes actions applied by the game from rejected actions. A non-targeted action does not imply a target. The pointer and action status follow the board as the player pans and zooms. An idle Agent, offline simulation, and ordinary tower attacks do not produce Agent cues. A visual transition does not delay tool execution or change its outcome.

Developers can inspect Agent activity during Play Mode through [Agent Trace](agent-trace.md).
