global using System.Text.Json.Nodes;
global using System.Text.RegularExpressions;
global using static Wire;
using System.Net.Http.Headers;
using System.Text;

static class Wire
{
    public static JsonNode Parse(string json) => JsonNode.Parse(json) ?? throw new FormatException();
    public static string S(this JsonNode? n, string k) => n is JsonObject ? n[k]?.ToString() ?? "" : "";
    public static bool Yes(this JsonNode? n, string k) => n.S(k).ToLowerInvariant() is "true" or "1";
    public static JsonNode Body(JsonNode n) => n is JsonObject ? n["data"] ?? n["result"] ?? n : n;
    public static string Field(JsonNode n, string k) => n.S(k) is { Length: > 0 } v ? v : Body(n).S(k);
    public static JsonArray Rows(JsonNode n, string key)
    {
        var b = Body(n);
        return b as JsonArray ?? (b[key] ?? b["items"] ?? b["results"]) as JsonArray ?? throw new FormatException();
    }
    public static int Minute(string s)
    {
        var m = Regex.Match(s, @"(?:^|T| )(\d\d?):([0-5]\d)");
        if (!m.Success) return -1;
        int hour = int.Parse(m.Groups[1].Value);
        var suffix = Regex.Match(s[m.Index..], @"\s*([ap])\.?m\.?\b", RegexOptions.IgnoreCase);
        if (suffix.Success && hour is >= 1 and <= 12)
            hour = hour % 12 + (suffix.Groups[1].Value.ToLowerInvariant() == "p" ? 12 : 0);
        return hour > 23 ? -1 : hour * 60 + int.Parse(m.Groups[2].Value);
    }
    public static string Clock(int t) => $"{t / 60:00}:{t % 60:00}";
    public static string Shape(JsonNode? n, int depth = 0)
    {
        if (depth < 3 && n is JsonObject o)
            return "{" + string.Join(", ", o.Select(p => Regex.IsMatch(p.Key, @"^[a-zA-Z_]{1,40}$") ?
                p.Key + "=" + Shape(p.Value, depth + 1) : "[field]")) + "}";
        if (depth < 3 && n is JsonArray a) return "[" + (a.Count > 0 ? Shape(a[0], depth + 1) : "") + "]";
        return n?.GetValueKind().ToString() ?? "null";
    }
    public static bool Failed(JsonNode n) => new[] { n, Body(n) }.Any(b =>
        new[] { "success", "ok" }.Any(k => b.S(k).ToLowerInvariant() is "false" or "0") ||
        b.S("error") is not ("" or "false") || b.S("status").ToLowerInvariant() is "failed" or "error" or "rejected");
}

record Response(int Code, JsonNode Json);
class Api(HttpClient client, bool inspect)
{
    long next;
    readonly HashSet<string> shown = [];
    public async Task<Response> Call(string path, JsonObject? payload = null)
    {
        for (int attempt = 0; ; attempt++)
        {
            while (next > Environment.TickCount64)
                await Task.Delay(TimeSpan.FromMilliseconds(Math.Max(1, next - Environment.TickCount64)));
            using var req = new HttpRequestMessage(payload == null ? HttpMethod.Get : HttpMethod.Post, path);
            if (payload != null) req.Content = new StringContent(payload.ToJsonString(), Encoding.UTF8, "application/json");
            next = Environment.TickCount64 + 285;
            try
            {
                using var res = await client.SendAsync(req);
                int code = (int)res.StatusCode;
                if (code == 429)
                {
                    var h = res.Headers.RetryAfter;
                    var delay = h?.Delta ?? (h?.Date - DateTimeOffset.UtcNow) ?? TimeSpan.FromSeconds(1);
                    next = Math.Max(next, Environment.TickCount64 + (long)Math.Ceiling(delay.TotalMilliseconds));
                }
                if (code is 401 or 403) throw new UnauthorizedAccessException();
                if (!res.IsSuccessStatusCode) Console.WriteLine($"HTTP {code} {path.Split('?')[0]}");
                if (payload == null && (code is 429 or 408 or >= 500) && attempt < 2)
                { await Task.Delay(400 << attempt); continue; }
                if (!res.IsSuccessStatusCode) return new(code, new JsonObject());
                string raw = await res.Content.ReadAsStringAsync();
                var json = string.IsNullOrWhiteSpace(raw) ? new JsonObject() : Parse(raw);
                if (inspect && shown.Add(path.Split('?')[0])) Console.WriteLine(path.Split('?')[0] + " " + Shape(json));
                return new(code, json);
            }
            catch (Exception e) when (e is HttpRequestException or TaskCanceledException or System.Text.Json.JsonException)
            {
                Console.WriteLine("Transport or JSON error on " + path.Split('?')[0]);
                if (payload != null || attempt >= 2) return new(0, new JsonObject());
                await Task.Delay(400 << attempt);
            }
        }
    }
}
