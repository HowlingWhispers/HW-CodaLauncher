namespace HowlingWhispers.CodaLauncher;

internal sealed class LogBuffer
{
    private readonly object _gate = new();
    private readonly Queue<string> _lines = new();
    public event Action<string>? LineAdded;
    public event Action? Cleared;

    public string Add(string message)
    {
        var line = $"[{DateTime.Now:HH:mm:ss}] {message}";
        lock (_gate)
        {
            _lines.Enqueue(line);
            while (_lines.Count > 10000) _lines.Dequeue();
        }
        // The WebView must see ALL logged messages, including progress,
        // errors and installation events, not only redirected game stdout.
        LineAdded?.Invoke(line);
        return line;
    }

    public void Clear()
    {
        lock (_gate) _lines.Clear();
        Cleared?.Invoke();
    }

    public string[] Snapshot()
    {
        lock (_gate) return _lines.ToArray();
    }
}
