namespace WinAutoUpdate.PowerController.Commander;

/// <summary>반복 옵션과 플래그를 모두 허용하는 경량 CLI 파서.</summary>
public sealed class CommandLine
{
    private readonly Dictionary<string, List<string>> _options = new(StringComparer.OrdinalIgnoreCase);

    public string Command { get; private init; } = "";

    public static CommandLine Parse(string[] args)
    {
        if (args.Length == 0) return new CommandLine { Command = "help" };

        var command = args[0];
        var parsed = new CommandLine { Command = command };
        for (var i = 1; i < args.Length; i++)
        {
            var token = args[i];
            if (!token.StartsWith("--", StringComparison.Ordinal))
            {
                parsed.Add("args", token);
                continue;
            }

            var text = token[2..];
            var equal = text.IndexOf('=');
            string key;
            string? value = null;
            if (equal >= 0)
            {
                key = text[..equal];
                value = text[(equal + 1)..];
            }
            else
            {
                key = text;
            }

            if (value is null && i + 1 < args.Length && !args[i + 1].StartsWith("--", StringComparison.Ordinal))
                value = args[++i];
            parsed.Add(key, value ?? "true");
        }
        return parsed;
    }

    public bool Has(string key) => _options.ContainsKey(key);

    public string? Get(string key) => _options.TryGetValue(key, out var values) ? values.LastOrDefault() : null;

    public string Get(string key, string fallback) => Get(key) ?? fallback;

    public IReadOnlyList<string> GetAll(string key)
        => _options.TryGetValue(key, out var values) ? values : [];

    public bool IsFlag(string key)
        => IsFlag(key, false);

    public bool IsFlag(string key, bool fallback)
        => _options.TryGetValue(key, out var values)
            ? values.All(v => v.Equals("true", StringComparison.OrdinalIgnoreCase))
            : fallback;

    public int GetInt(string key, int fallback)
        => int.TryParse(Get(key), out var result) ? result : fallback;

    public bool GetBool(string key, bool fallback)
        => bool.TryParse(Get(key), out var result) ? result : fallback;

    private void Add(string key, string value)
    {
        if (!_options.TryGetValue(key, out var values))
            _options[key] = values = new List<string>();
        values.Add(value);
    }
}
