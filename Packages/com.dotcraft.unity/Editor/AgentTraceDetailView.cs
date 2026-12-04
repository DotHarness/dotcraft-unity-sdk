#nullable enable
using System.Linq;
using UnityEditor;
using UnityEngine;
using UnityEngine.UIElements;

namespace DotCraft.UnitySdk.Editor;

internal sealed class AgentTraceDetailView : VisualElement
{
    private readonly Label _title = new() { enableRichText = false };
    private readonly Label _descriptor = new() { enableRichText = false };
    private readonly ScrollView _scroll = new();
    private readonly VisualElement _fields = new();
    private readonly Button _back;
    private readonly Label _placeholder = new("Select an event to inspect its details.");
    private AgentTraceRowKey? _key;
    private string? _signature;
    private bool _showingPrompt;
    internal string Diagnostics { get; private set; } = "";

    private static Font? _monoFont;
    private static Font? MonoFont => _monoFont ??= EditorGUIUtility.Load("Fonts/RobotoMono/RobotoMono-Regular.ttf") as Font;

    internal AgentTraceDetailView(System.Action closePrompt)
    {
        name = "trace-detail";
        AddToClassList("trace-detail");

        var header = new VisualElement();
        header.AddToClassList("trace-detail__header");
        var label = new Label("Detail");
        label.AddToClassList("trace-detail__caption");
        _back = new Button(closePrompt) { name = "trace-back-to-event", text = "Back to event" };
        _back.AddToClassList("trace-action");
        header.Add(label);
        header.Add(_back);
        Add(header);

        _title.AddToClassList("trace-detail__title");
        _title.selection.isSelectable = true;
        _descriptor.AddToClassList("trace-detail__descriptor");
        _fields.AddToClassList("trace-detail__body");
        _scroll.AddToClassList("trace-detail__scroll");
        _scroll.Add(_fields);
        Add(_scroll);

        _placeholder.AddToClassList("trace-empty");
        Add(_placeholder);
        Show(null, false, null);
    }

    internal void Show(AgentTraceDetailText? detail, bool showPrompt, AgentDiagnosticEvent? promptStart)
    {
        string? prompt = promptStart?.SystemPrompt;
        string signature = showPrompt ? $"\0{promptStart?.Sequence}\n{prompt}" : detail is null ? "" : string.Join("\n",
            new[] { detail.Title, detail.Status, detail.Outcome.ToString() }
                .Concat(detail.Fields.Select(field => field.Label + "\t" + field.Value))
                .Concat(detail.Notes)
                .Concat(detail.Blocks.Select(block => block.Label + "\t" + (block.Original ?? block.Text)))
                .Concat(detail.Groups.SelectMany(group => group.Fields.Select(field => group.Label + "\t" + field.Label + "\t" + field.Value))));
        Diagnostics = detail?.Diagnostics ?? "";
        bool sameView = _key == detail?.Key && _showingPrompt == showPrompt;
        if (sameView && signature == _signature)
            return;

        _key = detail?.Key;
        _showingPrompt = showPrompt;
        _signature = signature;
        bool empty = detail is null && !showPrompt;
        _back.style.display = showPrompt ? DisplayStyle.Flex : DisplayStyle.None;
        _placeholder.style.display = empty ? DisplayStyle.Flex : DisplayStyle.None;
        _scroll.style.display = empty ? DisplayStyle.None : DisplayStyle.Flex;
        _fields.Clear();
        if (!sameView)
            _scroll.scrollOffset = Vector2.zero;
        if (empty)
            return;

        _fields.Add(_title);
        _fields.Add(_descriptor);
        if (showPrompt)
        {
            _title.text = "System prompt";
            _descriptor.text = prompt switch
            {
                null => "Not recorded for this selection.",
                "" => "The model request contained no system instructions.",
                _ when promptStart?.Model is { } model =>
                    $"Observed instructions · Model request {model.Request}, attempt {model.Attempt}",
                _ => "Observed instructions",
            };
            AgentTraceRowView.SetOutcome(_descriptor, "trace-detail__descriptor--", AgentTraceOutcome.None);
            if (!string.IsNullOrEmpty(prompt))
                _fields.Add(MakeBlock(new("Instructions", prompt!)));
            return;
        }

        _title.text = detail!.Title;
        _descriptor.text = detail.Status;
        AgentTraceRowView.SetOutcome(_descriptor, "trace-detail__descriptor--", detail.Outcome);
        AddFields(detail.Fields);
        foreach (var block in detail.Blocks)
            _fields.Add(MakeBlock(block));
        foreach (var group in detail.Groups)
        {
            var heading = new Label(group.Label);
            heading.AddToClassList("trace-field-group__title");
            _fields.Add(heading);
            AddFields(group.Fields);
        }

        foreach (string note in detail.Notes)
        {
            var label = new Label(note) { enableRichText = false };
            label.AddToClassList("trace-detail__note");
            _fields.Add(label);
        }
    }

    private void AddFields(System.Collections.Generic.IReadOnlyList<(string Label, string Value)> fields)
    {
        foreach (var (label, value) in fields)
        {
            var row = new VisualElement();
            row.AddToClassList("trace-field");
            var key = new Label(label) { enableRichText = false };
            key.AddToClassList("trace-field__label");
            var text = new Label(value) { enableRichText = false };
            text.AddToClassList("trace-field__value");
            text.selection.isSelectable = true;
            row.Add(key);
            row.Add(text);
            _fields.Add(row);
        }
    }

    private static VisualElement MakeBlock(AgentTraceBlock content)
    {
        var block = new VisualElement();
        block.AddToClassList("trace-block");

        var header = new VisualElement();
        header.AddToClassList("trace-block__header");
        var label = new Label(content.Label);
        label.AddToClassList("trace-block__title");
        var copy = new Button(() => EditorGUIUtility.systemCopyBuffer = content.Original ?? content.Text)
            { text = "Copy", tooltip = $"Copy {content.Label.ToLowerInvariant()}" };
        copy.AddToClassList("trace-block__copy");
        header.Add(label);
        header.Add(copy);
        block.Add(header);

        var code = new Label(content.Text) { enableRichText = false };
        code.AddToClassList("trace-block__code");
        code.selection.isSelectable = true;
        if (MonoFont is { } font)
            code.style.unityFontDefinition = FontDefinition.FromFont(font);
        block.Add(code);
        return block;
    }
}
