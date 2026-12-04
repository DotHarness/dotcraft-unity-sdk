#nullable enable

namespace DotCraft.UnitySdk;

internal static class AgentDiagnostics
{
    private static readonly object Gate = new();
    private static bool _captureEnabled;
    private static AgentDiagnosticCapture? _current;

    internal static bool CaptureEnabled
    {
        get { lock (Gate) return _captureEnabled; }
        set { lock (Gate) _captureEnabled = value; }
    }

    internal static AgentDiagnosticCapture? Current
    {
        get { lock (Gate) return _current; }
    }

    internal static AgentDiagnosticCapture? BeginPlayMode(bool isEditor)
    {
        lock (Gate)
            return _current = isEditor && _captureEnabled ? new AgentDiagnosticCapture() : null;
    }
}
