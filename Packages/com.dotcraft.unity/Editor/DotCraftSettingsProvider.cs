#nullable enable
using System.Collections.Generic;
using UnityEditor;
using UnityEngine.UIElements;

namespace DotCraft.UnitySdk.Editor;

internal static class DotCraftSettingsProvider
{
    internal const string Path = "Project/DotCraft";

    [SettingsProvider]
    private static SettingsProvider Create() => new(Path, SettingsScope.Project)
    {
        label = "DotCraft",
        keywords = new HashSet<string> { "DotCraft", "Agent", "Trace", "Capture", "Diagnostics" },
        activateHandler = (_, root) =>
        {
            root.style.paddingLeft = 10;
            root.style.paddingTop = 2;

            var title = new Label("DotCraft");
            title.style.fontSize = 19;
            title.style.unityFontStyleAndWeight = UnityEngine.FontStyle.Bold;
            title.style.marginBottom = 12;
            root.Add(title);

            var header = new Label("Agent Trace");
            header.style.unityFontStyleAndWeight = UnityEngine.FontStyle.Bold;
            header.style.marginBottom = 4;
            root.Add(header);

            var capture = new Toggle("Capture in Play Mode")
            {
                name = "capture-toggle",
                tooltip = "Record structured Agent Service activity for each Play Mode run in this project. Takes effect on the next Play.",
            };
            capture.SetValueWithoutNotify(AgentTraceHistory.CaptureEnabled);
            capture.RegisterValueChangedCallback(change => AgentTraceHistory.CaptureEnabled = change.newValue);
            root.Add(capture);

            var hint = new Label("Records metadata only, never prompts, replies, or tool payloads.");
            hint.style.whiteSpace = WhiteSpace.Normal;
            hint.style.opacity = 0.6f;
            hint.style.marginTop = 2;
            hint.style.marginLeft = 3;
            root.Add(hint);

            var open = new Button(AgentTraceWindow.Open) { text = "Open Agent Trace" };
            open.style.alignSelf = Align.FlexStart;
            open.style.marginTop = 8;
            root.Add(open);
        },
    };
}
