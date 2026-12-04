#nullable enable
using System;
using System.Collections.Generic;
using System.Linq;
using UnityEditor.UIElements;
using UnityEngine.UIElements;

namespace DotCraft.UnitySdk.Editor;

internal sealed class AgentTraceMenu
{
    private readonly Func<string, string> _display;
    private List<string> _choices = new();

    internal AgentTraceMenu(VisualElement parent, string name, string tooltip, Func<string, string>? display = null)
    {
        _display = display ?? (label => label);
        Element = new ToolbarMenu { name = name, tooltip = tooltip };
        Element.AddToClassList("trace-menu");
        parent.Add(Element);
    }

    internal event Action? Changed;

    internal ToolbarMenu Element { get; }
    internal int Index { get; private set; } = -1;

    internal void SetChoices(IReadOnlyList<string> labels, int selected)
    {
        if (!_choices.SequenceEqual(labels))
        {
            _choices = labels.ToList();
            Element.menu.ClearItems();
            for (int i = 0; i < _choices.Count; i++)
            {
                int index = i;
                // DropdownMenu treats '/' as a submenu separator.
                Element.menu.AppendAction(_choices[i].Replace('/', '\u2215'), _ => Choose(index),
                    _ => Index == index ? DropdownMenuAction.Status.Checked : DropdownMenuAction.Status.Normal);
            }
        }

        Select(selected);
    }

    internal void SetEnabled(bool enabled) => Element.SetEnabled(enabled);

    private void Select(int index)
    {
        Index = index;
        string text = index >= 0 && index < _choices.Count ? _display(_choices[index]) : "";
        if (Element.text != text)
            Element.text = text;
    }

    private void Choose(int index)
    {
        if (index == Index)
            return;
        Select(index);
        Changed?.Invoke();
    }
}
