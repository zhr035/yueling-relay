using System.Text.Json;

static string? Read(string key)
{
    var value = Environment.GetEnvironmentVariable(key);
    if (value == null) return null;
    if (key == "NO_PROXY") return value == "localhost,127.0.0.1,::1" ? value : "[redacted]";
    return Uri.TryCreate(value, UriKind.Absolute, out var uri) && uri.Host == "127.0.0.1" &&
        value == $"http://127.0.0.1:{uri.Port}" ? value : "[redacted]";
}

Console.WriteLine(JsonSerializer.Serialize(new
{
    PID = Environment.ProcessId,
    HTTP_PROXY = Read("HTTP_PROXY"),
    HTTPS_PROXY = Read("HTTPS_PROXY"),
    ALL_PROXY = Read("ALL_PROXY"),
    NO_PROXY = Read("NO_PROXY")
}));
