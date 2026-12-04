# Agent Trace

| Field | Value |
|---|---|
| Version | 0.4.0 |
| Status | Draft |
| Date | 2026-12-05 |

Agent Trace lets a developer inspect DotCraft activity in Unity Play Mode without changing how the game runs its agents. The trace is separate from [conversation history](agent-turns-and-game-tools.md).

## Capture lifecycle

Capture is a per-project Editor preference and is on by default. Developers change it in **Project Settings > DotCraft**; the Agent Trace window offers the same switch when capture is off. The next Play Mode run uses the preference selected before entering Play Mode. Closing the window does not stop capture, and opening it does not start the Agent Service or submit any work. Each Play Mode run has a distinct identity even when domain reload is disabled. The Editor can inspect the current run and retain bounded local summaries after it ends. A new capture does not infer or reconstruct provider attempts from old conversation history.

The diagnostic store is bounded. When capacity is exceeded, it marks the retained trace as incomplete. Capturing and reviewing the trace do not wait on model I/O, consume gameplay's event stream, or block gameplay on a slow diagnostic consumer. A trace failure does not change the outcome of gameplay or a tool call.

## Timeline

The timeline groups activity by Play Mode run, session, and turn. A rejected submission shows its classified outcome and is not counted as a turn. The SDK does not add turn-origin tags or trigger labels for game diagnostics.

The overview displays Input, Model, and Tools on separate time lanes. Selecting a mark selects the corresponding event. The default view summarizes each turn and shows one row per observed model request and one row per game tool call. Event names and status indicators are separate from the fixed, right-aligned Duration and Time columns. An event with no duration does not display zero. Outcomes and state changes are inspected in the selected row's details, with tool arguments before the result. A live row shows progress until its outcome is known. Routine admission, start, and completion bookkeeping is not shown as separate rows. A failed or retried request remains distinguishable even when it eventually succeeds. Turn and request details separate elapsed wall time from summed attempt or tool time, since timings can overlap.

A turn can contain multiple model requests and tools. For model requests and provider attempts the runtime can observe, the timeline reports the model, observed elapsed time and outcome, retry state, and available provider-reported token usage. A missing usage report is not zero usage. Cache hit rate is cached input divided by input, as in DotCraft usage. Cost uses a provider-reported amount when one exists; otherwise it is estimated from DotCraft's built-in model catalog price for fresh input, cache reads, cache writes, and output. A total shows cost only when every attempt in it has one, and an estimate is labeled as such. The timeline distinguishes a turn, a model request within the turn, and retry attempts. It does not claim to count provider SDK-internal HTTP sends or to reconcile a provider bill.

A tool entry combines the call's arguments and result, observed timing and invocation outcome. It also displays a game-supplied action outcome and bounded before-and-after changes when the game reports them. A successful invocation does not imply a game accepted the action. The SDK does not derive game outcomes by parsing model or tool text. An applied action can be observed even if its result reaches the model late or does not reach it. Each tool payload is bounded and marks truncation. Cancellation and uncertain side effects follow the [turn and tool contract](agent-turns-and-game-tools.md).

## Editor review

The Agent Trace window opens from the Unity Window menu. Developers can select a run and, when a run contains multiple sessions, select a session. They can follow new events, inspect details, and filter by Input, Model, Tools, or Errors. Internal correlation identifiers are available on demand rather than in the default detail pane. Readiness does not verify an authenticated model request.

**System prompt** displays the effective system instructions observed at the selected Agent model request. The view distinguishes a missing observation from an empty prompt. The overview's Input lane identifies observed turn inputs without displaying user message content.

The view distinguishes capture disabled, no recorded activity, and incomplete data, and lets the developer re-enable capture when it is disabled. Clearing a trace removes only diagnostic data, not conversation history, game state, or usage records.

**Follow** keeps an active run at the end of the event list as new events arrive. Scrolling back or changing the run pauses follow. A saved run is not followed. Following does not change the selected event or its details.

## Data boundary

The SDK disables the Harness raw Trace recorder in Unity. Diagnostic capture accepts structured metadata, bounded tool arguments and results, game-owned action summaries, and bounded system instructions observed at the Agent model request boundary. Trace capture does not store credentials, endpoint secrets, headers, raw user messages or replies, thinking text, or exception text. Retained Editor trace summaries belong to the project-local [Play Mode workspace](../architecture/unity-runtime-host.md). The SDK does not enable capture in a standalone Player or send trace data to DotCraft Desktop.
