<div align="center">

<img alt="DotCraft for Unity. Embed AI agents in your Unity 7 game." src="https://raw.githubusercontent.com/DotHarness/resources/master/dotcraft-unity-sdk/banner.png" width="830">

[中文](./README_ZH.md) · [DotCraft](https://www.dotcraft.net/)

Embed AI agents in Unity 7 and build AI-native games.

</div>

## Ship the Agent with your game

Focus on gameplay and leave all model communication to DotCraft. DotCraft can ship with your Unity game, so players don't need to install a separate Agent app.

![Side-by-side deployment comparison. On the left, the game calls a separately deployed Agent app. On the right, the Unity game build includes both gameplay and DotCraft Agent.](Documentations/agent-deployment.svg)

## Installation

On Unity 7 (CoreCLR) for Windows x64, install the `com.dotcraft.unity` `.tgz` through Unity Package Manager.

## Quickstart

1. Set `DOTCRAFT_API_KEY` before launching Unity.
2. Open the [Tower Defense scene](Assets/Samples/TowerDefense/TowerDefense.unity). Set your provider endpoint and model in [TowerDefenseConfig](Assets/Samples/TowerDefense/TowerDefenseConfig.asset).
3. Enter Play Mode. Leave **Auto** on to watch the commander build towers, or turn it off and send your own orders.

## SDK example

Have an NPC guide greet the player. In Play Mode, call `AgentService.InitializeAsync` with your model provider and a profile named `guide`. Then use `DotCraft.UnitySdk` in an async method to open a session and stream the greeting to the Unity Console.

```csharp
var session = await AgentService.OpenSessionAsync(
    new AgentSessionKey("guide", "player-1", "guide-npc", "intro"));
var turn = await session.SendAsync("Welcome the player in one sentence.");

await foreach (var evt in turn.ReadEventsAsync())
    if (evt.Kind == AgentTurnEventKind.TextDelta)
        UnityEngine.Debug.Log(evt.Text);
```

## Agent Trace

In Play Mode, open **Window > DotCraft > Agent Trace** to inspect model requests, token usage, and game tool results.

![Agent Trace in Unity showing model requests and the arguments and result of a build_tower call.](https://raw.githubusercontent.com/DotHarness/resources/master/dotcraft-unity-sdk/agent-trace.png)

## License

[Apache License 2.0](LICENSE)

DotCraft for Unity is not sponsored by or affiliated with Unity Technologies or its affiliates. Unity is a registered trademark of Unity Technologies or its affiliates in the U.S. and elsewhere.
