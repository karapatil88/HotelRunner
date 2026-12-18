using System.Net;

static class Examples
{
    const string Bookings = """{"data":{"bookings":[{"booking_id":7,"room_type":"single","step_free":false,"status":"booked"}]}}""";
    const string Arrival = """{"events":[{"event_id":"a","type":"guest.arrived","occurred_at":"06:10","data":{"booking_id":7}}],"next":1}""";
    const string Message = """{"event_id":4,"type":"message.received","occurred_at":"06:11","data":{"message_id":42,"booking_id":7,"room":204,"text":"I fell because the sink is broken. Loud noise too. Can I get a refund?"}}""";
    static JsonNode Rooms() => Parse("""
    {"rooms":[
      {"room":101,"floor":1,"type":"single","occupied_by":null,"clean":true,"cleaner_inside":false},
      {"room":201,"floor":2,"type":"single","occupied_by":"taken","clean":true,"cleaner_inside":false},
      {"room":202,"floor":2,"type":"single","occupied_by":null,"clean":true,"cleaner_inside":false},
      {"room":203,"floor":2,"type":"double","clean":true,"cleaner_inside":false},
      {"room":204,"floor":2,"type":"double","occupied_by":8,"clean":false,"cleaner_inside":false},
      {"room":205,"floor":2,"type":"family","occupied_by":null,"clean":true,"cleaner_inside":false},
      {"room":301,"floor":3,"type":"single","occupied_by":null,"clean":false,"cleaner_inside":false},
      {"room":302,"floor":3,"type":"single","occupied_by":null,"clean":false,"cleaner_inside":false},
      {"room":303,"floor":3,"type":"double","occupied_by":null,"clean":false,"cleaner_inside":false}
    ]}
    """);
    static Hotel Start(Journal? journal = null)
    {
        var h = new Hotel(journal ?? new()) { Now = 372 };
        h.Snapshot(Parse(Bookings)); h.Events(Parse(Arrival)); h.Reconcile(Rooms()); return h;
    }
    static void Page(Hotel h, string events, int next = 2) => h.Events(Parse("{\"events\":[" + events + "],\"next\":" + next + "}"));
    public static void Demo()
    {
        Console.WriteLine("OFFLINE DEMO | simulated decisions only");
        var state = new Journal();
        var h = Start(state);
        Page(h, Message + """,{"event_id":5,"type":"notice","data":{"text":"Keep floor 2 clear until 07:00."}}""");
        Console.WriteLine("Simulated operator command: block 2");
        h.Command("block 2");
        var jobs = h.Plan();
        h.Report(jobs);
        Console.WriteLine("Simulating successful reply, check-in and completed cleaning.");
        foreach (var j in jobs)
        {
            state.Marks[j.Key] = new(j.Kind, j.Room, h.Now, "done");
            if (j.Kind == "assign") h.Assigned(j.Booking, j.Room);
        }
        var updated = Rooms();
        updated["rooms"]![0]!["occupied_by"] = 7;
        updated["rooms"]![6]!["clean"] = true;
        updated["rooms"]![7]!["clean"] = true;
        h.Reconcile(updated);
        h.Now = 420; h.Command("unblock 2"); h.Report(h.Plan());
    }
    public static async Task Tests()
    {
        int count = 0;
        void Check(bool passed, string name)
        {
            if (!passed) throw new Exception("FAILED " + name);
            count++; Console.WriteLine("PASS " + name);
        }
        var journal = new Journal();
        var h = Start(journal);
        Job Assign() => h.Plan().Single(j => j.Kind == "assign");
        Check(Assign().Room == 202, "avoid occupied rooms and preserve accessible and family rooms");
        Check(h.Plan().Count(j => j.Kind == "clean") == 2 && h.Plan().All(j => j.Room != 204), "two cleaners and no occupied cleaning");
        Page(h, """{"event_id":2,"type":"booking.changed","data":{"booking_id":7,"changes":{"step_free":true}}}""");
        h.Snapshot(Parse(Bookings));
        Check(Assign().Room == 101, "stale snapshot cannot overwrite accessibility change");
        h.Command("block 1");
        Check(!h.Plan().Any(j => j.Kind == "assign"), "notice floor restriction");
        h.Command("unblock 1");
        Check(Assign().Room == 101, "unblock");
        Page(h, """{"event_id":3,"type":"booking.cancelled","data":{"booking_id":7}}""", 3);
        Page(h, Rows(Parse(Arrival), "events")[0]!.ToJsonString(), 4);
        Check(!h.Plan().Any(j => j.Kind == "assign"), "cancellation survives replay");
        Page(h, Message, 5); Page(h, Message, 6);
        var reply = h.Plan().Single(j => j.Kind == "reply");
        Check(reply.Due == 401 && reply.Payload.Yes("escalate") && new[] { "room_problem", "noise", "refund", "question", "safety" }.All(x => reply.Payload.S("topics").Contains(x)), "deduplication and multi-topic urgent reply");
        Check(Messages.Answer(1, "Smoke in the hall").Body.Yes("escalate") && Messages.Answer(1, "Please refund me").Body.Yes("escalate"), "escalation distinction");
        h.Command("repair 201");
        var repair = h.Plan().Single(j => j.Kind == "repair");
        journal.Marks[repair.Key] = new("repair", 204, 372, "active");
        Check(!h.Plan().Any(j => j.Kind == "repair"), "one repair person");
        Page(h, """{"event_id":8,"type":"repair.finished","data":{"room":204}}""", 7);
        h.Reconcile(Rooms());
        Check(h.Plan().Single(j => j.Kind == "repair").Room == 201, "queued repair resumes");
        h = Start();
        Page(h, """{"event_id":9,"type":"booking.changed","data":{"booking_id":7,"changes":{"room_type":"double","comment":"floor 2"}}}""");
        Check(Assign().Room == 205, "upgrade only with explicit vacancy");
        h.Now = 400; Check(!h.Plan().Any(j => j.Kind == "assign"), "arrival expiry");
        var fake = new Fake(503, 200, 429, 500, 200);
        using var client = new HttpClient(fake) { BaseAddress = new Uri("https://offline.invalid/") };
        var api = new Api(client, false);
        Check((await api.Call("status")).Code == 200 && fake.Starts.Count == 2, "transient read retry");
        var saved = new Journal();
        var runner = new Runner(api, saved, null);
        runner.H.Now = 372;
        await runner.Write(reply);
        Check(saved.Marks.Count == 0, "429 keeps work pending");
        await runner.Write(reply);
        Check(fake.Starts.Count == 4 && saved.Marks[reply.Key].State == "unknown", "uncertain POST not blindly retried");
        var restarted = Start(saved); Page(restarted, Message);
        Check(!restarted.Plan().Any(j => j.Kind == "reply"), "restart suppresses duplicate reply");
        await api.Call("rooms");
        Check(fake.Starts.Zip(fake.Starts.Skip(1), (a, b) => b - a).All(d => d >= 260), "global request spacing");
        var moved = Start();
        var occupied = Rooms();
        occupied["rooms"]![2]!["occupied_by"] = 7;
        moved.Reconcile(occupied);
        moved.Command("block 2"); moved.Command("move 202");
        Check(moved.Plan().Single(j => j.Kind == "assign").Room == 101, "move out of restricted floor");
        var busy = Rooms();
        busy["rooms"]![6]!["cleaner_inside"] = true;
        moved.Reconcile(busy);
        Check(moved.Plan().Count(j => j.Kind == "clean") == 1, "respect cleaner already inside");
        var hazard = Messages.Answer(2, "Nobody was hurt but the socket is sparking.");
        Check(hazard.Safety && hazard.Repair && hazard.Body.Yes("escalate"), "risk alone triggers urgent escalation and repair");
        Check(Messages.Answer(3, "There is water pouring through my ceiling").Body.Yes("escalate"), "water through ceiling");
        Check(!Messages.Answer(4, "Can I book a smoke-free room?").Body.Yes("escalate"), "smoke-free request is not a fire");
        Check(!Messages.Answer(5, "I do not want a refund. It was just noisy.").Body.Yes("escalate"), "declined refund");
        Check(!Messages.Answer(6, "The TV does not work").Body.Yes("escalate") && Messages.Answer(6, "The TV does not work").Repair, "routine fault only");
        Check(Messages.Answer(7, "I have a broken arm").Safety && !Messages.Answer(7, "I have a broken arm").Repair, "injury is not a maintenance job");
        int? Choice(string comment)
        {
            var x = Start();
            var change = new JsonObject { ["event_id"] = 17, ["type"] = "booking.changed",
                ["data"] = new JsonObject { ["booking_id"] = 7, ["comment"] = comment } };
            Page(x, change.ToJsonString());
            return x.Plan().SingleOrDefault(j => j.Kind == "assign")?.Room;
        }
        Check(Choice("Please avoid floor 2") == 101, "negative floor constraint");
        Check(Choice("Not on the first floor, please") == 202, "first floor exclusion");
        Check(Choice("I cannot climb stairs") == 101, "accessibility inferred from comment");
        Check(Choice("Please avoid room 202") != 202 && Choice("Room 205 please") == 205, "room number inclusion and exclusion");
        Check(Choice("I am visiting family") == 202, "family mention does not require family room");
        Check(Choice("Top floor only") == null, "wait for a suitable room");
        var changed = new Hotel(new Journal()) { Now = 372 };
        Page(changed, """{"event_id":"c","type":"booking.changed","data":{"booking_id":7,"changes":{"step_free":true}}}""", 1);
        changed.Snapshot(Parse(Bookings));
        Page(changed, Rows(Parse(Arrival), "events")[0]!.ToJsonString(), 2);
        changed.Reconcile(Rooms());
        Check(changed.Plan().Single(j => j.Kind == "assign").Room == 101, "fill missing fields while preserving newer change");
        var log = new Journal();
        var issue = Start(log);
        issue.Reconcile(occupied);
        const string leak = """{"event_id":"r","type":"message.received","occurred_at":"06:12","data":{"booking_id":7,"message_id":91,"text":"The sink is leaking."}}""";
        Page(issue, leak);
        issue.Command("move 202");
        issue.Command("cancelmove 202");
        Check(!issue.Plan().Any(j => j.Kind == "assign"), "cancel pending move");
        issue.Assigned("7", 101);
        var afterMove = Rooms();
        afterMove["rooms"]![0]!["occupied_by"] = 7;
        issue.Reconcile(afterMove);
        Check(issue.Plan().Single(j => j.Kind == "repair").Room == 202, "repair stays in original room after relocation");
        var resume = Start(log);
        resume.Reconcile(afterMove);
        Page(resume, leak);
        Check(resume.Plan().Single(j => j.Kind == "repair").Room == 202, "repair location survives replay");
        var turnover = Start();
        Page(turnover, """{"event_id":"d","type":"guest.checked_out","occurred_at":"06:12","data":{"booking_id":7,"room":202}}""");
        var dirty = Rooms();
        dirty["rooms"]![2]!["clean"] = false;
        turnover.Reconcile(dirty);
        Check(turnover.Plan().Any(j => j.Kind == "clean" && j.Room == 202 && j.Due == 582), "checkout starts 210-minute cleaning dispatch target");
        Check(turnover.Plan().All(j => j.Kind != "assign"), "checked-out guest is never reassigned");
        Check(Choice("We need a bigger bed than I booked.") == 205, "additional guest needs an upgrade");
        Check(Minute("7:40pm") == 1180 && Minute("12:01 AM") == 1, "12-hour time formats");
        var spanish = Messages.Answer(10, "La ducha no funciona, ¿pueden arreglarla?");
        Check(spanish.Repair && !spanish.Body.Yes("escalate") && spanish.Body.S("topics").Contains("room_problem") && spanish.Body.S("text").Contains("Gracias"), "Spanish maintenance request");
        Check(Messages.Answer(11, "Hay humo en mi habitación").Body.Yes("escalate"), "Spanish hazard");
        var heat = Messages.Answer(12, "There is a burning smell from the power socket.");
        Check(heat.Safety && heat.Repair && heat.Body.Yes("escalate"), "electrical smell triggers escalation and repair");
        Check(Messages.Answer(13, "Can we get in two hours before check-in?").Body.S("topics").Contains("early_checkin"), "indirect early access request");
        Check(Choice("Nothing above the first floor.") == 101, "upper limit on requested floor");
        Check(Choice("I cannot manage a single step.") == 101, "indirect single step request");
        Check(Choice("On crutches after surgery") == 101, "mobility aid");
        Check(Choice("Upper half please") == null, "do not offer the lower half when upper floors are required");
        Check(Choice("My friend stayed on the top floor. We don't mind where we are.") == 202, "incidental location reference");
        var needed = Start();
        needed.Snapshot(Parse("""{"bookings":[{"booking_id":8,"status":"expected","room_type":"single","step_free":false,"comment":"Room 202 please","arrival_time":"07:00"}]}"""));
        Check(needed.Plan().Single(j=>j.Kind=="assign").Room == 101, "reserve scarce room with competing demand");
        Check(!Messages.Answer(14, "The refund at my last hotel came through").Body.Yes("escalate"), "prior refund is not a request");
        Check(Messages.Answer(15, "The unit just blows warm air").Repair, "indirect cooling issue");
        Check(Messages.Answer(16, "The bass from upstairs woke us").Body.S("topics").Contains("noise"), "indirect noise");
        var review = Start();
        review.ReviewMessages = true;
        const string draft = """{"event_id":"review","type":"message.received","occurred_at":"06:12","data":{"booking_id":7,"message_id":23,"text":"Odd sound overhead"}}""";
        Page(review, draft);
        Check(!review.Plan().Any(j=>j.Kind=="reply"), "optional review delay");
        review.Command("review " + Hotel.Hash("reply/23")[..8] + " noise");
        Check(review.Plan().Single(j=>j.Kind=="reply").Payload.S("topics").Contains("noise"), "review corrects classification");
        review = Start(); review.ReviewMessages = true; Page(review, draft); review.Now += 17;
        Check(review.Plan().Any(j=>j.Kind=="reply"), "fallback reply without operator");
        Page(review, Message, 3);
        Check(review.Plan().First().Priority == 0, "safety bypasses review");
        var day = new Day();
        using var simulated = new HttpClient(day) { BaseAddress = new Uri("https://offline.invalid/") };
        var loop = new Runner(new Api(simulated, false), new Journal(), null);
        await loop.Run().WaitAsync(TimeSpan.FromSeconds(12));
        Check(day.Calls.SequenceEqual(new[] { "/status", "/bookings", "/bookings?page=2", "/events?after=0", "/events?after=1", "/rooms", "/reply", "/status" }),
            "drain pages, prioritize urgent reply and stop at completion");
        Console.WriteLine($"{count} offline checks passed.");
    }
    class Day : HttpMessageHandler
    {
        public List<string> Calls = [];
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
        {
            string route = request.RequestUri!.PathAndQuery;
            Calls.Add(route);
            string json = route switch
            {
                "/status" when Calls.Count == 1 => """{"hotel_time":"06:12","finished":false}""",
                "/status" => """{"finished":true}""",
                "/bookings" => """{"page":1,"pages":2,"bookings":[]}""",
                "/bookings?page=2" => """{"page":2,"pages":2,"bookings":[]}""",
                "/events?after=0" => Arrival.Replace("\"next\":1", "\"next\":1,\"has_more\":true"),
                "/events?after=1" => "{\"events\":[" + Message + "],\"next\":2}",
                "/rooms" => Rooms().ToJsonString(),
                "/reply" => """{"success":true}""",
                _ => throw new Exception("Unexpected route")
            };
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(json) });
        }
    }
    class Fake(params int[] codes) : HttpMessageHandler
    {
        public List<long> Starts = [];
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
        {
            int code = codes[Starts.Count]; Starts.Add(Environment.TickCount64);
            return Task.FromResult(new HttpResponseMessage((HttpStatusCode)code) { Content = new StringContent("""{"ok":true}""") });
        }
    }
}
