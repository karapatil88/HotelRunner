using System.Collections.Concurrent;
using System.Text.Json;
using System.Net.Http.Headers;

if (args.Length == 0 || args is ["--demo"]) { Examples.Demo(); return; }
if (args is ["--test"]) { await Examples.Tests(); return; }
if (args.Length is < 2 or > 3 || args[0] != "--live" || !Regex.IsMatch(args[1], "^[A-Za-z0-9_-]{1,48}$") || args.Length == 3 && args[2] != "--inspect")
{ Console.WriteLine("Use --demo | --test | --live DAY_LABEL [--inspect]"); return; }

try
{
    Directory.CreateDirectory(".state");
    string path = Path.Combine(".state", "day-" + args[1] + ".json");
    using var guard = File.Open(".state/live.lock", FileMode.OpenOrCreate, FileAccess.Write, FileShare.None);
    var state = File.Exists(path) ? JsonSerializer.Deserialize<Journal>(File.ReadAllText(path)) ?? throw new FormatException() : new Journal();
    string key = Environment.GetEnvironmentVariable("HOTEL_API_KEY") ?? "";
    if (string.IsNullOrWhiteSpace(key))
    {
        key = "";
        Console.Write("Hotel key (hidden): ");
        while (true)
        {
            var k = Console.ReadKey(true);
            if (k.Key == ConsoleKey.Enter) break;
            if (k.Key == ConsoleKey.Backspace && key.Length > 0) key = key[..^1];
            else if (!char.IsControl(k.KeyChar)) key += k.KeyChar;
        }
        Console.WriteLine();
    }
    if (string.IsNullOrWhiteSpace(key)) return;
    using var client = new HttpClient(new HttpClientHandler { AllowAutoRedirect = false })
    { BaseAddress = new Uri("https://ai-interview.azzurrohotels.com/api/hotel/v1/"), Timeout = TimeSpan.FromSeconds(5) };
    client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", key.Trim());
    var runner = new Runner(new Api(client, args.Length == 3), state, path);
    runner.H.ReviewMessages = Environment.GetEnvironmentVariable("HOTEL_REVIEW") == "1";
    if (runner.H.ReviewMessages) Console.WriteLine("Private review enabled. Use review REF [topic ...]. Urgent issues bypass review.");
    Console.WriteLine("rooms | block 2 | unblock 2 | block 203 | move 203 [305] | cancelmove 203 | clean 203 | repair 203 | quit");
    _ = Task.Run(() => { while (Console.ReadLine() is string line) runner.Commands.Enqueue(line); });
    await runner.Run();
}
catch (UnauthorizedAccessException) { Console.WriteLine("Access denied. Check credentials and local file permissions."); Environment.ExitCode = 1; }
catch (Exception ex) { Console.WriteLine("Stopped safely: " + ex.GetType().Name + ". Check state, input and API shapes."); Environment.ExitCode = 1; }

class Runner(Api api, Journal state, string? path)
{
    public readonly Hotel H = new(state);
    public ConcurrentQueue<string> Commands = new();
    readonly Dictionary<string, int> retry = [];
    async Task<JsonNode> Get(string route)
    {
        var r = await api.Call(route);
        if (r.Code is < 200 or >= 300 || Failed(r.Json)) throw new FormatException();
        var t = Minute(Field(r.Json, "hotel_time"));
        if (t >= 0) H.Now = Math.Max(t, H.Now);
        return r.Json;
    }
    public async Task Write(Job j)
    {
        Console.WriteLine($"{Clock(H.Now)} sending {j.Kind} {(j.Room == 0 ? "" : j.Room)}");
        var mark = new Mark(j.Kind, j.Room, H.Now, "unknown");
        state.Marks[j.Key] = mark;
        state.Save(path);
        var r = await api.Call(j.Kind, j.Payload);
        bool rejected = r.Code == 429 || (r.Code is >= 400 and < 500 and not 408) || (r.Code is >= 200 and < 300 && Failed(r.Json));
        if (rejected)
        {
            state.Marks.Remove(j.Key);
            retry[j.Key] = H.Now + 2;
            Console.WriteLine("Rejected. Recheck before retry.");
        }
        else if (r.Code is >= 200 and < 300 && (r.Code == 204 || new[] { "ok", "success", "accepted" }.Any(k => Field(r.Json, k).ToLowerInvariant() is "true" or "1") ||
            Field(r.Json, "status").ToLowerInvariant() is "ok" or "success" or "accepted" or "started"))
        {
            state.Marks[j.Key] = mark with { State = j.Kind is "repair" or "clean" ? "active" : "done" };
            if (j.Kind == "assign") H.Assigned(j.Booking, j.Room);
            Console.WriteLine("Accepted.");
        }
        else Console.WriteLine("Uncertain outcome. Holding for reconciliation. " + Shape(r.Json));
        state.Save(path);
    }
    public async Task Run()
    {
        int hour = -1;
        while (true)
        {
            try
            {
                var status = await Get("status");
                if (new[] { "finished", "day_finished", "is_finished", "complete", "completed", "day_complete" }.Any(k => Field(status, k).ToLowerInvariant() is "true" or "1") ||
                    Field(status, "status").ToLowerInvariant() is "finished" or "completed" or "ended" || H.Now >= 1320)
                { Console.WriteLine("Day complete."); return; }
                int t = Minute(Field(status, "hotel_time"));
                if (t < 360 || t + 2 < state.Last) { Console.WriteLine("Missing clock or old day label. " + Shape(status)); return; }
                if (hour != t / 60)
                {
                    var first = await Get("bookings");
                    H.Snapshot(first);
                    if (int.TryParse(Field(first, "pages"), out var count) && count > 1)
                    {
                        for (int index = 2; index <= Math.Min(count, 50); index++)
                        {
                            var more = await Get($"bookings?page={index}");
                            if (Field(more, "page") != index.ToString())
                            {
                                Console.WriteLine("Unexpected booking page. Inspect the report.");
                                break;
                            }
                            H.Snapshot(more);
                        }
                    }
                    hour = t / 60;
                }
                while (true)
                {
                    var page = await Get("events?after=" + Uri.EscapeDataString(H.Cursor));
                    var previousCursor = H.Cursor;
                    H.Events(page);
                    if (previousCursor == H.Cursor && Rows(page, "events").Count == 0) break;
                    if (Rows(page, "events").Count < 50 && Field(page, "has_more").ToLowerInvariant() is not ("true" or "1")) break;
                }
                H.Reconcile(await Get("rooms"));
                if (H.Now >= 1320) return;
                while (Commands.TryDequeue(out var line))
                {
                    if (line.Trim() == "quit") return;
                    H.Command(line);
                    state.Save(path);
                }
                state.Last = H.Now;
                var jobs = H.Plan();
                H.Report(jobs);
                state.Save(path);
                var job = jobs.FirstOrDefault(j => retry.GetValueOrDefault(j.Key) <= H.Now);
                if (job != null) { await Write(job); continue; }
                await Task.Delay(550);
            }
            catch (Exception e) when (e is FormatException or InvalidOperationException)
            {
                Console.WriteLine("Read or schema error. Check --inspect. Retrying.");
                await Task.Delay(1500);
            }
        }
    }
}

