using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

record Room(int No, int Floor, int Size, string? Occupant, bool? Clean, bool? Cleaner, JsonNode Id)
{
    public bool Vacant => Occupant == "" && Cleaner == false;
}
record Job(string Kind, string Key, JsonObject Payload, int Due, int Priority, int Room = 0, string Booking = "");
record Mark(string Kind, int Room, int At, string State);
class Journal
{
    public Dictionary<string, Mark> Marks { get; set; } = [];
    public HashSet<int> Blocks { get; set; } = [];
    public Dictionary<int, int> Moves { get; set; } = [];
    public Dictionary<int, string> MoveGuests { get; set; } = [];
    public Dictionary<int, int> Dirty { get; set; } = [];
    public HashSet<int> ManualClean { get; set; } = [];
    public Dictionary<int, int> ManualRepair { get; set; } = [];
    // A fault belongs to the room in use at report time, even after a move.
    public Dictionary<string, int> FaultRooms { get; set; } = [];
    public int Last { get; set; }
    public void Save(string? path)
    {
        if (path == null) return;
        File.WriteAllText(path + ".tmp", JsonSerializer.Serialize(this));
        File.Move(path + ".tmp", path, true);
    }
}
class Hotel(Journal journal)
{
    public int Now;
    public bool ReviewMessages;
    readonly Dictionary<string, int> reviewUntil = [];
    static readonly Dictionary<string, string> responseLines = new()
    {
        ["noise"] = "I'm sorry for the disturbance. We'll ask reception to investigate discreetly.",
        ["room_problem"] = "Sorry about the room issue. Please confirm a safe time for staff to take a look.",
        ["refund"] = "I will refer this to a manager. Only a manager can approve a refund.",
        ["safety"] = "Please move away from danger if safe, contact reception urgently and call emergency services for immediate danger.",
        ["early_checkin"] = "Early check-in depends on a suitable room being ready. Please check with reception before arriving.",
        ["late_arrival"] = "Thanks for letting us know. Please confirm your arrival time with reception for late check-in arrangements.",
        ["lost_property"] = "Please share a description and where you last saw the item so reception can check lost property.",
        ["question"] = "Reception can confirm the current details for you."
    };
    void Review(string[] parts)
    {
        if (parts.Length < 2) return;
        var key = reviewUntil.Keys.FirstOrDefault(k => k[..8].Equals(parts[1], StringComparison.OrdinalIgnoreCase));
        if (key == null || reviewUntil[key] <= Now || journal.Marks.ContainsKey(key))
        { Console.WriteLine("No open review for that reference."); return; }
        var j = replies[key];
        if (parts.Length > 2)
        {
            var topics = parts.Skip(2).Distinct().ToArray();
            if (topics.Any(t=>!responseLines.ContainsKey(t))) { Console.WriteLine("Invalid topic. Original draft retained."); return; }
            j.Payload["topics"] = JsonSerializer.SerializeToNode(topics);
            j.Payload["escalate"] = topics.Contains("refund") || topics.Contains("safety");
            j.Payload["text"] = string.Join(" ", topics.Select(t=>responseLines[t]));
            if (topics.Contains("safety")) replies[key] = j with { Priority = 0, Due = j.Due - 90 };
        }
        reviewUntil.Remove(key);
        Console.WriteLine("Review complete. Sending on next eligible cycle.");
    }
    public Dictionary<int, Room> Rooms = [];
    readonly Dictionary<string, JsonObject> bookings = [];
    readonly HashSet<string> seen = [], cancelled = [];
    readonly Dictionary<string, int> waiting = [];
    readonly Dictionary<string, int> staying = [];
    readonly Dictionary<string, Job> replies = [];
    readonly Dictionary<string, (int Room, int At, string Booking)> repairs = [];
    readonly Dictionary<int, int> finishedClean = [], finishedRepair = [];
    HashSet<int> manualClean => journal.ManualClean;
    public List<string> Notices = [];
    public string Cursor = "0";
    public static string Hash(string s) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(s)));
    static int Size(string s) => s.ToLowerInvariant() switch { "single" => 1, "double" => 2, "family" => 3, _ => 0 };
    static int Number(string s) => int.TryParse(s, out int n) ? n : 0;
    static bool? Flag(JsonNode n, string key) => n.S(key).ToLowerInvariant() switch
    { "true" or "1" => true, "false" or "0" => false, _ => null };
    public void Snapshot(JsonNode json)
    {
        foreach (var b in Rows(json, "bookings").OfType<JsonObject>())
        {
            string id = b.S("booking_id");
            if (id == "") continue;
            if (bookings.TryGetValue(id, out var partialBooking))
            {
                // A change event can arrive before the hourly report first contains this ID.
                foreach (var field in b)
                    if (field.Key != "guest" && !partialBooking.ContainsKey(field.Key))
                        partialBooking[field.Key] = field.Value?.DeepClone();
                continue;
            }
            bookings[id] = (JsonObject)b.DeepClone();
            bookings[id].Remove("guest");
            switch (b.S("status").ToLowerInvariant())
            {
                case "arrived": case "waiting": waiting[id] = Time(b, "arrival_time"); break;
                case "in_house": case "staying": case "checked_in": staying[id] = Number(b.S("room")); break;
                case "cancelled": case "checked_out": cancelled.Add(id); break;
            }
        }
    }
    int Time(JsonNode n, string key) => Minute(n.S(key)) is >= 0 and var t ? t : Now;
    public void Events(JsonNode json)
    {
        var rows = Rows(json, "events");
        var next = Field(json, "next");
        if (rows.Count > 0 && (next == "" || next == Cursor)) throw new FormatException();
        foreach (var item in rows)
        {
            if (item is not JsonObject e) throw new FormatException();
            string eid = e.S("event_id");
            if (eid == "" || e.S("type") == "") throw new FormatException();
            if (seen.Contains(eid)) continue;
            var d = e["data"] as JsonObject ?? e;
            var b = d["booking"] as JsonObject ?? d;
            string id = b.S("booking_id");
            int room = Number(d.S("room")), at = Time(e, "occurred_at");
            switch (e.S("type"))
            {
                case "booking.created":
                case "booking.changed":
                    if (id == "") throw new FormatException();
                    if (!bookings.TryGetValue(id, out var current)) bookings[id] = current = new();
                    current["booking_id"] = b["booking_id"]!.DeepClone();
                    foreach (var p in d["changes"] as JsonObject ?? b)
                        if (p.Key != "guest") current[p.Key] = p.Value?.DeepClone();
                    break;
                case "booking.cancelled":
                case "guest.checked_out":
                    cancelled.Add(id); waiting.Remove(id); staying.Remove(id);
                    if (e.S("type") == "guest.checked_out" && room > 0) journal.Dirty[room] = at;
                    break;
                case "guest.arrived":
                    if (!cancelled.Contains(id) && !staying.ContainsKey(id)) waiting[id] = at;
                    break;
                case "message.received":
                    if (d["message_id"] is not JsonNode mid || d.S("text") == "") throw new FormatException();
                    var answer = Messages.Answer(mid, d.S("text"));
                    string key = Hash("reply/" + mid);
                    replies[key] = new("reply", key, answer.Body, at + (answer.Safety ? 30 : 120), answer.Safety ? 0 : 2);
                    // Keep handling other work during the optional review window. Urgent replies bypass it.
                    if (ReviewMessages && !answer.Safety && !journal.Marks.ContainsKey(key) && Now < at + 17 && Now < 1316)
                    {
                        reviewUntil[key] = Math.Min(at + 17, 1316);
                        string preview = Regex.Replace(d.S("text"), @"[\p{Cc}\p{Cf}]", " ");
                        Console.WriteLine($"REVIEW {key[..8]} until {Clock(reviewUntil[key])} | {string.Join(',', answer.Body["topics"]!.AsArray())} | repair={answer.Repair} | {preview[..Math.Min(preview.Length, 420)]}");
                    }
                    if (answer.Repair)
                    {
                        string fault = Hash("repair/" + eid);
                        if (room <= 0) room = journal.FaultRooms.GetValueOrDefault(fault, staying.GetValueOrDefault(id));
                        if (room > 0) journal.FaultRooms[fault] = room;
                        repairs[eid] = (room, at, id);
                    }
                    break;
                case "cleaning.finished": finishedClean[room] = at; journal.Dirty.Remove(room); manualClean.Remove(room); break;
                case "repair.finished":
                    finishedRepair[room] = at;
                    if (journal.ManualRepair.GetValueOrDefault(room) <= at) journal.ManualRepair.Remove(room);
                    break;
                case "notice":
                    var text = Regex.Replace(d.S("text"), @"[\x00-\x09\x0b-\x1f\x7f]", " ");
                    Notices.Add(text); Alert(); break;
                default: Console.WriteLine("Unknown event " + Shape(e)); break;
            }
            seen.Add(eid);
        }
        if (next != "") Cursor = next;
    }
    public void Alert()
    {
        foreach (string n in Notices) Console.WriteLine($"*** URGENT {Clock(Now)} *** {n}");
    }
    public void Reconcile(JsonNode json)
    {
        var fresh = new Dictionary<int, Room>();
        var rows = Rows(json, "rooms");
        foreach (var r in rows.OfType<JsonObject>())
        {
            int n = Number(r.S("room")), floor = Number(r.S("floor"));
            if (n <= 0 || floor is < 1 or > 4) continue;
            string? occ = !r.ContainsKey("occupied_by") ? null : r["occupied_by"] == null ? "" : r["occupied_by"].S("booking_id");
            if (occ == "" && r["occupied_by"] != null) occ = r.S("occupied_by") is { Length: > 0 } v ? v : null;
            fresh.Add(n, new(n, floor, Size(r.S("type")), occ, Flag(r, "clean"), Flag(r, "cleaner_inside"), r["room"]!));
            if (occ is { Length: > 0 } && bookings.ContainsKey(occ) && !cancelled.Contains(occ))
            { if (staying.TryGetValue(occ, out int old) && old != n) journal.Moves.Remove(old); staying[occ] = n; waiting.Remove(occ); }
            if (fresh[n].Clean == false) journal.Dirty.TryAdd(n, Now);
            else if (fresh[n].Clean == true) { journal.Dirty.Remove(n); manualClean.Remove(n); }
        }
        if (fresh.Count == 0 || fresh.Count != rows.Count) throw new FormatException();
        Rooms = fresh;
        foreach (var (eid, issue) in repairs.ToArray())
        {
            if (issue.Room > 0 || !staying.TryGetValue(issue.Booking, out int atRoom) || atRoom <= 0) continue;
            journal.FaultRooms[Hash("repair/" + eid)] = atRoom;
            repairs[eid] = (atRoom, issue.At, issue.Booking);
        }
        foreach (var (key, m) in journal.Marks.ToArray())
        {
            if (!Rooms.TryGetValue(m.Room, out var r)) continue;
            if (m.Kind == "assign" && r.Occupant is { Length: > 0 } who &&
                (key == Hash($"assign/{who}/0") || journal.MoveGuests.Any(p => key == Hash($"assign/{who}/{p.Key}"))))
                journal.Marks[key] = m with { State = "done" };
            else if (m.Kind == "clean" && (r.Clean == true || finishedClean.GetValueOrDefault(m.Room, -1) >= m.At)
                || m.Kind == "repair" && finishedRepair.GetValueOrDefault(m.Room, -1) >= m.At)
                journal.Marks[key] = m with { State = "done" };
            else if (m.Kind == "clean" && m.State == "unknown" && r.Vacant && r.Clean == false && Now > m.At + 2) journal.Marks.Remove(key);
            else if (m.Kind == "clean" && r.Cleaner == true) journal.Marks[key] = m with { State = "active" };
        }
    }
    bool Blocked(Room r) => journal.Blocks.Contains(r.No) || journal.Blocks.Contains(r.Floor);
    static string Comment(JsonObject b) => Regex.Replace(b.S("comment").ToLowerInvariant().Replace('’', '\''), @"\s+", " ");
    static int Need(JsonObject b)
    {
        int size = Size(b.S("room_type"));
        if (size == 0) return 0;
        var c = Comment(b);
        if (Regex.IsMatch(c, @"\bfamily (?:room|suite)\b|\b(?:need|require|want)(?:s)? (?:a )?family\b")) return 3;
        return Regex.IsMatch(c, @"\bdouble\b|\btwo beds\b|(?:larger|bigger|wider) (?:bed|room)|(?:room|bed) for two|(?:two|2) (?:adults|of us)") ? Math.Max(2, size) : size;
    }
    static bool Fits(Room r, JsonObject b)
    {
        int size = Need(b);
        if (size == 0 || Flag(b, "step_free") == null || r.Size < size || b.Yes("step_free") && r.Floor != 1) return false;
        string c = Comment(b);
        if (c.Length == 0) return true;
        var access = Regex.Replace(c, @"(?:no need for |(?:do not|don't) need )(?:a |an )?(?:step.?free|accessible|wheelchair)", "");
        if (r.Floor != 1 && Regex.IsMatch(access, @"step.?free|wheelchair|on crutches|uses? (?:a )?(?:walker|mobility scooter)|no (?:steps|stairs)|avoid (?:steps|stairs)|accessible|(?:cannot|can't|unable to|struggle to) (?:manage |use |climb |do |go up )?(?:the |a |a single |even one |any )?(?:steps?|stairs?)")) return false;
        // Hard booking flags and mobility needs take precedence over a casual reference to a floor.
        if (Regex.IsMatch(c, @"(?:don't|do not|doesn't|does not) mind (?:where|which floor)|any floor (?:is )?(?:fine|ok)|no floor preference"))
            return true;
        if (r.Floor < 3 && Regex.IsMatch(c, @"\b(?:top|upper) (?:half|two floors|2 floors)\b")) return false;
        if (r.Floor > 2 && Regex.IsMatch(c, @"\b(?:bottom|lower) (?:half|two floors|2 floors)\b")) return false;
        const string negative = @"(?:avoid|not|never|no|except|away from|anything but|don't want|do not want|can't stay|cannot stay)\s+(?:(?:on|in)\s+)?(?:the\s+)?";
        foreach (Match m in Regex.Matches(c, @"\b(?:floor\s*([1-4])|([1-4])(?:st|nd|rd|th)? floor|(ground|first|second|third|fourth|top|highest|upper|high|low|lower) floor)s?\b"))
        {
            bool forbidden = Regex.IsMatch(c[..m.Index], negative + "$");
            bool matches = m.Groups[3].Value switch
            {
                "ground" or "first" => r.Floor == 1,
                "second" => r.Floor == 2,
                "third" => r.Floor == 3,
                "fourth" or "top" or "highest" => r.Floor == 4,
                "upper" or "high" => r.Floor >= 3,
                "lower" or "low" => r.Floor <= 2,
                _ => r.Floor == Number(m.Groups[1].Value + m.Groups[2].Value)
            };
            var tail = c[(m.Index + m.Length)..];
            int requested = Number(m.Groups[1].Value + m.Groups[2].Value);
            if (requested == 0) requested = m.Groups[3].Value switch
            {
                "ground" or "first" => 1, "second" => 2, "third" => 3, "fourth" or "top" => 4, _ => 0
            };
            if (requested > 0 && Regex.IsMatch(c[..m.Index], @"(?:no higher than|(?:nothing|not|never|no rooms?) (?:higher than|above)|at most|up to) (?:the )?$")) matches = r.Floor <= requested;
            if (requested > 0 && Regex.IsMatch(c[..m.Index], @"(?:no lower than|(?:nothing|not|never|no rooms?) (?:lower than|below)|at least) (?:the )?$")) matches = r.Floor >= requested;
            if (requested > 0 && Regex.IsMatch(tail, @"^\s*or (higher|above|up)")) matches = r.Floor >= requested;
            if (requested > 0 && Regex.IsMatch(tail, @"^\s*or (lower|below|down)")) matches = r.Floor <= requested;
            if (matches == forbidden) return false;
        }
        foreach (Match m in Regex.Matches(c, @"\broom\s*#?(\d{3})\b"))
            if ((r.No == Number(m.Groups[1].Value)) == Regex.IsMatch(c[..m.Index], negative + "$")) return false;
        return true;
    }
    public List<Job> Plan()
    {
        foreach (var (n, at) in journal.ManualRepair) repairs[$"manual/{n}/{at}"] = (n, at, "");
        var jobs = replies.Values.Where(j => !journal.Marks.ContainsKey(j.Key) && reviewUntil.GetValueOrDefault(j.Key) <= Now).ToList();
        var active = journal.Marks.Values.Where(m => m.State != "done").ToList();
        var vacant = Rooms.Values.Where(r => r.Vacant && !Blocked(r) && !active.Any(m => m.Room == r.No)).ToList();
        var ready = vacant.Where(r => r.Clean == true).ToList();
        var requests = waiting.Keys.Concat(staying.Keys.Where(id => journal.Moves.ContainsKey(staying[id])))
            .Where(id => bookings.ContainsKey(id) && !cancelled.Contains(id))
            .OrderBy(id => ready.Count(r => Fits(r, bookings[id]))).ThenBy(id => waiting.GetValueOrDefault(id, Now)).ToArray();
        foreach (var id in requests)
        {
            var b = bookings[id];
            int from = staying.GetValueOrDefault(id), due = waiting.GetValueOrDefault(id, Now) + 30;
            if (from != 0 && (Rooms.GetValueOrDefault(from)?.Occupant != id || journal.MoveGuests.GetValueOrDefault(from) != Hash(id))
                || from == 0 && Now >= due || b["booking_id"] == null) continue;
            int target = journal.Moves.GetValueOrDefault(from);
            string key = Hash($"assign/{id}/{from}");
            if (journal.Marks.TryGetValue(key, out var past))
            {
                if (Rooms.TryGetValue(past.Room, out var dest) && dest.Occupant is { Length: > 0 } o && (o == id || !bookings.ContainsKey(o) && past.State == "done"))
                { staying[id] = past.Room; waiting.Remove(id); journal.Moves.Remove(from); }
                else if (past.State == "unknown" && dest?.Vacant == true && Now > past.At + 2 && (from == 0 || Rooms.GetValueOrDefault(from)?.Occupant == id)) journal.Marks.Remove(key);
                continue;
            }
            // Prefer less contested inventory when two eligible rooms have the same size.
            var future = bookings.Where(pair => pair.Key != id && !staying.ContainsKey(pair.Key) && !cancelled.Contains(pair.Key)
                && (waiting.ContainsKey(pair.Key) || Minute(pair.Value.S("arrival_time")) >= Now - 30))
                .Select(pair => pair.Value).ToList();
            var room = ready.Where(r => Fits(r, b) && (target == 0 || r.No == target))
                .OrderBy(r => r.Size)
                .ThenBy(r => future.Count(other => Fits(r, other)))
                .ThenBy(r => r.Floor == 1).ThenBy(r => r.No).FirstOrDefault();
            if (room == null) continue;
            ready.Remove(room);
            jobs.Add(new("assign", key, new() { ["booking_id"] = b["booking_id"]!.DeepClone(), ["room"] = room.Id.DeepClone() }, due, 1, room.No, id));
        }
        int slots = 2 - Rooms.Values.Count(r => r.Cleaner != false) - active.Count(m => m.Kind == "clean" && Rooms.GetValueOrDefault(m.Room)?.Cleaner != true);
        foreach (var r in vacant.Where(r => r.Clean == false).OrderBy(r => journal.Dirty[r.No] +
            (manualClean.Contains(r.No) || bookings.Any(p => !cancelled.Contains(p.Key) && !staying.ContainsKey(p.Key) &&
            (waiting.ContainsKey(p.Key) || Minute(p.Value.S("arrival_time")) - Now is >= 0 and <= 60) && Fits(r, p.Value)) ? -45 : 0)).Take(Math.Max(0, slots)))
        {
            int at = journal.Dirty[r.No];
            jobs.Add(new("clean", Hash($"clean/{r.No}/{at}"), new() { ["room"] = r.Id.DeepClone() }, at + 210, 3, r.No));
        }
        if (!active.Any(m => m.Kind == "repair"))
            foreach (var (eid, p) in repairs.OrderBy(p => p.Value.At))
            {
                int no = p.Room;
                string key = Hash("repair/" + eid);
                if (!Rooms.TryGetValue(no, out var r) || Blocked(r) || finishedRepair.GetValueOrDefault(no, -1) >= p.At || journal.Marks.ContainsKey(key)) continue;
                jobs.Add(new("repair", key, new() { ["room"] = r.Id.DeepClone() }, p.At + 120, 2, no)); break;
            }
        return jobs.Where(j => !journal.Marks.ContainsKey(j.Key)).OrderBy(j => j.Priority == 0 ? 0 : 1).ThenBy(j => j.Due).ThenBy(j => j.Priority).ToList();
    }
    public void Assigned(string id, int room)
    {
        if (staying.TryGetValue(id, out int old)) journal.Moves.Remove(old);
        waiting.Remove(id);
        staying[id] = room;
    }
    public void Command(string line)
    {
        var parts = line.ToLowerInvariant().Split(' ', StringSplitOptions.RemoveEmptyEntries);
        int n = Number(parts.ElementAtOrDefault(1) ?? "");
        if (parts.Length == 0) return;
        if (parts[0] == "review") { Review(parts); return; }
        if (parts[0] == "cancelmove" && journal.Moves.Remove(n))
        {
            journal.MoveGuests.Remove(n);
            Console.WriteLine($"Cancelled pending move from {n}.");
            return;
        }
        if (parts[0] == "rooms")
        {
            foreach (var r in Rooms.Values) Console.WriteLine($"{r.No} {(Blocked(r) ? "BLOCKED" : "")} {(r.Occupant == null ? "unknown" : r.Occupant == "" ? "vacant" : "occupied")} clean={r.Clean} cleaner={r.Cleaner}");
            return;
        }
        if (parts[0] is "block" or "unblock" && (n is >= 1 and <= 4 || Rooms.ContainsKey(n)))
        { if (parts[0] == "block") journal.Blocks.Add(n); else journal.Blocks.Remove(n); }
        else if (Rooms.ContainsKey(n) && parts[0] == "move" && parts.Length is 2 or 3 && Rooms[n].Occupant is { Length: > 0 } who && staying.GetValueOrDefault(who) == n && (parts.Length == 2 || (n != Number(parts[2]) && Rooms.ContainsKey(Number(parts[2])))))
        {
            journal.Moves[n] = parts.Length == 2 ? 0 : Number(parts[2]);
            journal.MoveGuests[n] = Hash(who);
        }
        else if (Rooms.ContainsKey(n) && parts[0] == "clean") manualClean.Add(n);
        else if (Rooms.ContainsKey(n) && parts[0] == "repair") journal.ManualRepair.TryAdd(n, Now);
        else { Console.WriteLine("Use rooms | block 2 | unblock 203 | move 203 [305] | cancelmove 203 | clean 203 | repair 203. Check room and assignment."); return; }
        Console.WriteLine($"Recorded {parts[0]} {n}");
    }
    public void Report(List<Job> jobs)
    {
        Console.WriteLine($"{Clock(Now)} waiting={waiting.Count} moves={journal.Moves.Count} dirty={journal.Dirty.Count} ready={jobs.Count} active={journal.Marks.Values.Count(m => m.State == "active")} blocked={string.Join(',', journal.Blocks)}");
        foreach (var j in jobs) Console.WriteLine($"  {j.Kind} {(j.Room == 0 ? "" : j.Room)} by {Clock(j.Due)} {(Now >= j.Due ? "DUE" : "")}");
        foreach (var (id, at) in waiting)
            if (!jobs.Any(j => j.Booking == id)) Console.WriteLine($"  No assignment yet. Leave time {Clock(at + 30)}");
        foreach (var m in journal.Marks.Values.Where(m => m.State == "active"))
            Console.WriteLine($"  {m.Kind} {m.Room} expected {Clock(m.At + (m.Kind == "repair" ? 45 : 30))}");
        foreach (var (eid, p) in repairs)
        {
            int room = p.Room != 0 ? p.Room : staying.GetValueOrDefault(p.Booking);
            if (!journal.Marks.ContainsKey(Hash("repair/" + eid)) && finishedRepair.GetValueOrDefault(room, -1) < p.At)
                Console.WriteLine($"  Pending repair {(room == 0 ? "room unknown" : room)} by {Clock(p.At + 120)}");
        }
        foreach (var m in journal.Marks.Values.Where(m => m.State == "unknown")) Console.WriteLine($"WARNING uncertain {m.Kind} room {m.Room} at {Clock(m.At)}");
        Alert();
    }
}


