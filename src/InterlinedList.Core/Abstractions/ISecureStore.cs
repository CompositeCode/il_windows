namespace InterlinedList.Core.Abstractions;

/// <summary>Secret storage: Windows Credential Manager in the app, in-memory in tests.</summary>
public interface ISecureStore
{
    string? Read(string key);
    void Write(string key, string value);
    void Delete(string key);
    IReadOnlyList<string> Keys(string prefix);
}

public sealed class InMemorySecureStore : ISecureStore
{
    private readonly Dictionary<string, string> _values = new();
    private readonly object _gate = new();

    public string? Read(string key) { lock (_gate) return _values.GetValueOrDefault(key); }
    public void Write(string key, string value) { lock (_gate) _values[key] = value; }
    public void Delete(string key) { lock (_gate) _values.Remove(key); }
    public IReadOnlyList<string> Keys(string prefix)
    {
        lock (_gate) return _values.Keys.Where(k => k.StartsWith(prefix, StringComparison.Ordinal)).ToList();
    }
}
