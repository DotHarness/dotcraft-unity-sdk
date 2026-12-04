#nullable enable
using System;
using UnityEditor;
using UnityEngine;

namespace DotCraft.UnitySdk.Editor;

[CustomEditor(typeof(AgentConfig))]
internal sealed class AgentConfigEditor : UnityEditor.Editor
{
    private static readonly GUIContent[] ProtocolLabels =
    {
        new("OpenAI Chat Completions", "Protocol: openai-chat-completions"),
        new("OpenAI Responses", "Protocol: openai-responses"),
        new("Anthropic Messages", "Protocol: anthropic"),
    };

    private SerializedProperty _protocol = null!;
    private SerializedProperty _endpoint = null!;
    private SerializedProperty _model = null!;
    private SerializedProperty _apiKey = null!;
    private bool _showApiKey;

    private void OnEnable()
    {
        _protocol = serializedObject.FindProperty(nameof(AgentConfig.Protocol));
        _endpoint = serializedObject.FindProperty(nameof(AgentConfig.Endpoint));
        _model = serializedObject.FindProperty(nameof(AgentConfig.Model));
        _apiKey = serializedObject.FindProperty(nameof(AgentConfig.ApiKey));
    }

    public override void OnInspectorGUI()
    {
        serializedObject.Update();

        EditorGUILayout.Space(4f);
        EditorGUILayout.LabelField("DotCraft Agent Configuration", EditorStyles.boldLabel);
        EditorGUILayout.Space(2f);

        using (new EditorGUILayout.VerticalScope(EditorStyles.helpBox))
        {
            EditorGUILayout.Space(2f);

            var previousProtocol = (AgentModelProtocol)_protocol.enumValueIndex;
            int selectedIndex = EditorGUILayout.Popup(
                new GUIContent("Protocol", "Wire protocol handled by DotCraft Harness."),
                _protocol.enumValueIndex,
                ProtocolLabels);
            if (selectedIndex != _protocol.enumValueIndex)
            {
                var nextProtocol = (AgentModelProtocol)selectedIndex;
                _protocol.enumValueIndex = selectedIndex;
                string currentEndpoint = _endpoint.stringValue?.Trim() ?? string.Empty;
                if (string.IsNullOrEmpty(currentEndpoint)
                    || string.Equals(currentEndpoint, AgentConfig.GetDefaultEndpoint(previousProtocol), StringComparison.OrdinalIgnoreCase))
                {
                    _endpoint.stringValue = AgentConfig.GetDefaultEndpoint(nextProtocol);
                }
            }

            var activeProtocol = (AgentModelProtocol)_protocol.enumValueIndex;
            string defaultEndpoint = AgentConfig.GetDefaultEndpoint(activeProtocol);

            using (new EditorGUILayout.HorizontalScope())
            {
                EditorGUILayout.PropertyField(_endpoint, new GUIContent("Endpoint"));
                bool isDefault = string.Equals(_endpoint.stringValue?.Trim(), defaultEndpoint, StringComparison.OrdinalIgnoreCase);
                using (new EditorGUI.DisabledScope(isDefault))
                {
                    if (GUILayout.Button("Reset", GUILayout.Width(52f)))
                    {
                        _endpoint.stringValue = defaultEndpoint;
                        GUI.FocusControl(null);
                    }
                }
            }

            if (!IsValidEndpoint(_endpoint.stringValue))
            {
                EditorGUILayout.HelpBox(
                    "Use an absolute HTTPS endpoint (or HTTP on localhost for local development).",
                    MessageType.Error);
            }

            EditorGUILayout.PropertyField(_model, new GUIContent("Model"));

            using (new EditorGUILayout.HorizontalScope())
            {
                string currentKey = _apiKey.stringValue ?? string.Empty;
                string editedKey = _showApiKey
                    ? EditorGUILayout.TextField(new GUIContent("API Key"), currentKey)
                    : EditorGUILayout.PasswordField(new GUIContent("API Key"), currentKey);
                if (editedKey != currentKey)
                    _apiKey.stringValue = editedKey;

                if (GUILayout.Button(_showApiKey ? "Hide" : "Show", GUILayout.Width(52f)))
                    _showApiKey = !_showApiKey;
            }

            EditorGUILayout.Space(2f);
        }

        EditorGUILayout.Space(4f);
        DrawCredentialStatus(_apiKey.stringValue);

        serializedObject.ApplyModifiedProperties();
    }

    private static void DrawCredentialStatus(string? assetKey)
    {
        if (!string.IsNullOrWhiteSpace(assetKey))
        {
            EditorGUILayout.HelpBox(
                "Using API key stored in this asset. Avoid committing plaintext keys (use a *.local.asset file or DOTCRAFT_API_KEY).",
                MessageType.Warning);
            return;
        }

        string? envKey = Environment.GetEnvironmentVariable("DOTCRAFT_API_KEY");
        if (!string.IsNullOrWhiteSpace(envKey))
        {
            EditorGUILayout.HelpBox(
                "API key will be loaded from environment variable DOTCRAFT_API_KEY (detected).",
                MessageType.Info);
            return;
        }

        EditorGUILayout.HelpBox(
            "No API key set. Enter a key above or set the DOTCRAFT_API_KEY environment variable.",
            MessageType.Info);
    }

    private static bool IsValidEndpoint(string? value)
    {
        if (string.IsNullOrWhiteSpace(value) || !Uri.TryCreate(value.Trim(), UriKind.Absolute, out var uri))
            return false;
        if (string.IsNullOrEmpty(uri.Host) || uri.UserInfo.Length != 0 || uri.Query.Length != 0 || uri.Fragment.Length != 0)
            return false;
        return uri.Scheme == Uri.UriSchemeHttps || (uri.Scheme == Uri.UriSchemeHttp && uri.IsLoopback);
    }
}
