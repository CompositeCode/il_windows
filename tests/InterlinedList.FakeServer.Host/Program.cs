using System.Globalization;
using System.Net.Http.Json;
using System.Text.Json;
using InterlinedList.FakeServer;

// Runs the in-process fake InterlinedList API as a standalone server for UI tests and manual runs:
//   dotnet run --project tests/InterlinedList.FakeServer.Host -- --port 5199
// Prints "Listening on http://127.0.0.1:{port}" once it accepts requests, then stays up until
// Ctrl+C, or until standard input closes (so a test that started it can't leave it running).

const string Usage = """
    Usage: InterlinedList.FakeServer.Host [--port <port>] [--no-seed] [--no-stdin]

      --port <port>  Port on 127.0.0.1 (default 5199; 0 picks a free port).
      --no-seed      Don't create sample messages, documents and lists.
      --no-stdin     Ignore standard input; stop only on Ctrl+C. Use this when stdin is
                     /dev/null or NUL (for example a background job or Start-Process).
    """;

var port = 5199;
var seed = true;
var watchStdin = true;
for (var i = 0; i < args.Length; i++)
{
    switch (args[i])
    {
        case "--port" when i + 1 < args.Length && int.TryParse(args[i + 1], NumberStyles.None, CultureInfo.InvariantCulture, out var p) && p is >= 0 and <= 65535:
            port = p;
            i++;
            break;
        case "--no-seed":
            seed = false;
            break;
        case "--no-stdin":
            watchStdin = false;
            break;
        case "-h" or "--help":
            Console.WriteLine(Usage);
            return 0;
        default:
            Console.Error.WriteLine($"Unknown or invalid argument: {args[i]}");
            Console.Error.WriteLine(Usage);
            return 2;
    }
}

await using var server = await FakeServerHost.StartAsync(port);
var baseUrl = server.BaseUrl.ToString().TrimEnd('/');

if (seed)
{
    foreach (var line in await Seed.RunAsync(server.BaseUrl)) Console.WriteLine(line);
}
Console.WriteLine($"Accounts: ada@example.com, grace@example.com, mfa@example.com (code 123456); password \"{FakeServerHost.AdaPassword}\"");
Console.WriteLine($"Listening on {baseUrl}");

var stop = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
// Ctrl+C / Ctrl+Break on Windows, SIGINT / SIGTERM / SIGQUIT elsewhere: shut down cleanly.
void OnSignal(System.Runtime.InteropServices.PosixSignalContext context)
{
    context.Cancel = true;
    stop.TrySetResult();
}
using var sigint = System.Runtime.InteropServices.PosixSignalRegistration.Create(System.Runtime.InteropServices.PosixSignal.SIGINT, OnSignal);
using var sigterm = System.Runtime.InteropServices.PosixSignalRegistration.Create(System.Runtime.InteropServices.PosixSignal.SIGTERM, OnSignal);
using var sigquit = System.Runtime.InteropServices.PosixSignalRegistration.Create(System.Runtime.InteropServices.PosixSignal.SIGQUIT, OnSignal);
if (watchStdin)
{
    _ = Task.Run(async () =>
    {
        try
        {
            while (await Console.In.ReadLineAsync() is not null) { }
        }
        catch (IOException) { }
        stop.TrySetResult();
    });
}

await stop.Task;
Console.WriteLine("Stopping.");
return 0;

/// <summary>
/// Best-effort sample content, created through the API as Ada so it goes through the same
/// endpoints the app uses. Endpoints the fake doesn't implement yet are skipped.
/// </summary>
internal static class Seed
{
    public static async Task<IReadOnlyList<string>> RunAsync(Uri baseUrl)
    {
        var log = new List<string>();
        using var http = new HttpClient { BaseAddress = baseUrl, Timeout = TimeSpan.FromSeconds(10) };
        http.DefaultRequestHeaders.UserAgent.ParseAdd("InterlinedList-FakeServer-Host/1.0");

        using var login = await http.PostAsJsonAsync("/v1/auth/login",
            new { email = "ada@example.com", password = FakeServerHost.AdaPassword, client_kind = "desktop", device_label = "Seeder" });
        if (!login.IsSuccessStatusCode)
        {
            log.Add($"Seed: sign-in failed ({(int)login.StatusCode}); no sample data.");
            return log;
        }
        using (var doc = JsonDocument.Parse(await login.Content.ReadAsStringAsync()))
        {
            http.DefaultRequestHeaders.Authorization = new("Bearer", doc.RootElement.GetProperty("token").GetString());
        }

        (string What, string Path, object Body)[] items =
        [
            ("message", "/v1/messages", new { content = "Hello from the fake InterlinedList! #welcome", visibility = "public" }),
            ("message", "/v1/messages", new { content = "A second message, for scrolling.", visibility = "public" }),
            ("document", "/v1/documents", new { title = "Welcome notes", markdown = "# Welcome\n\nThis document was seeded by the fake server." }),
            ("list", "/v1/lists", new { title = "Reading list", description = "Seeded by the fake server." }),
        ];
        foreach (var (what, path, body) in items)
        {
            try
            {
                using var response = await http.PostAsJsonAsync(path, body);
                log.Add(response.IsSuccessStatusCode
                    ? $"Seed: created a {what} ({path})."
                    : $"Seed: skipped a {what}: {path} answered {(int)response.StatusCode}.");
            }
            catch (HttpRequestException e)
            {
                log.Add($"Seed: skipped a {what}: {e.Message}");
            }
        }
        return log;
    }
}
