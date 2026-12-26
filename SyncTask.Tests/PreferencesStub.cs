namespace SyncTask.Services;

internal sealed class Preferences
{
    public static Preferences Default { get; } = new();
    private readonly Dictionary<string, string> values = new();
    public string Get(string key, string fallback) => values.GetValueOrDefault(key, fallback);
    public void Set(string key, string value) => values[key] = value;
    public void Clear() => values.Clear();
}

internal sealed class SecureStorage
{
    public static SecureStorage Default { get; } = new();
    private readonly Dictionary<string, string> values = new();
    public Task<string?> GetAsync(string key) => Task.FromResult(values.GetValueOrDefault(key));
    public Task SetAsync(string key, string value)
    {
        values[key] = value;
        return Task.CompletedTask;
    }
    public void Clear() => values.Clear();
}
