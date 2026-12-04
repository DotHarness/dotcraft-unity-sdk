<div align="center">

<img alt="DotCraft for Unity 横幅，展示塔防游戏中的 AI Agent。" src="https://raw.githubusercontent.com/DotHarness/resources/master/dotcraft-unity-sdk/banner.png" width="830">

[English](./README.md) · [DotCraft](https://www.dotcraft.net/zh/)

在 Unity 7 游戏中原生集成 AI Agent，构建你的 AI 原生游戏。

</div>

## 随游戏一起交付

开发者只需要考虑玩法，和大模型之间的通信全交给 DotCraft。DotCraft 可以随 Unity 游戏一起打包集成，玩家无需另装 Agent 应用。

![左右对比两种交付方式：左边是 Unity 游戏调用单独部署的 Agent 应用，右边则把游戏和 DotCraft Agent 一起打包。](Documentations/agent-deployment.svg)

## 安装

在 Windows x64 上使用 Unity 7（CoreCLR），通过 Unity Package Manager 安装 `com.dotcraft.unity` 的 `.tgz` 包。

## 快速上手

1. 启动 Unity 前，设置 `DOTCRAFT_API_KEY`。
2. 打开[塔防场景](Assets/Samples/TowerDefense/TowerDefense.unity)，在 [TowerDefenseConfig](Assets/Samples/TowerDefense/TowerDefenseConfig.asset) 中设置模型服务的地址和模型。
3. 进入 Play Mode。保持 **Auto** 开启，观察指挥官建塔，或关闭它并发送自己的指令。

## SDK 用例

让向导 NPC 向玩家打招呼。在 Play Mode 中，用模型服务和名为 `guide` 的配置调用 `AgentService.InitializeAsync`。然后在异步方法中使用 `DotCraft.UnitySdk` 打开会话，将回复实时输出到 Unity Console。

```csharp
var session = await AgentService.OpenSessionAsync(
    new AgentSessionKey("guide", "player-1", "guide-npc", "intro"));
var turn = await session.SendAsync("Welcome the player in one sentence.");

await foreach (var evt in turn.ReadEventsAsync())
    if (evt.Kind == AgentTurnEventKind.TextDelta)
        UnityEngine.Debug.Log(evt.Text);
```

## Agent Trace

在 Play Mode 中打开 **Window > DotCraft > Agent Trace**，查看模型请求、Token 用量和游戏工具的执行结果。

![Unity Agent Trace 面板，展示模型请求和建塔工具的调用参数与结果。](https://raw.githubusercontent.com/DotHarness/resources/master/dotcraft-unity-sdk/agent-trace.png)

## 许可证

[Apache License 2.0](LICENSE)

DotCraft for Unity 不受 Unity Technologies 或其关联方赞助，也与其没有隶属关系。Unity 是 Unity Technologies 或其关联方在美国和其他地区的注册商标。
