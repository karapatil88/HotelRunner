# HotelRunner

A local .NET 11 console controller for the hotel simulator. No packages, hosting, database or paid services. The default demo uses only simulated JSON.

## Build and run offline in Windows PowerShell

```powershell
# Run in the extracted folder containing HotelRunner.csproj.
Set-Location -LiteralPath 'D:\HotelRunner'
dotnet --list-sdks
dotnet build
dotnet run --no-build -- --test
dotnet run --no-build
```

The test command runs a built-in assertion suite and exits with a nonzero code on failure. The HTTP 503, 429 and 500 lines are deliberate fake responses. The demo shows how blocking a floor changes assignments and delays a repair.

## Hotel operations

A 16-hour simulated day compresses a 30-minute response window to about 56 seconds in the final run. The controller uses the server clock and checks the live room list before dispatch. An hourly booking report alone can miss recent changes. Events supply the intervening cancellations, checkouts, requests and messages.

An arriving guest gets the smallest clean, vacant room that fits. A step-free booking always requires the first floor. The planner also recognizes requests for a lower or upper floor and mobility needs described in comments. It leaves occupied rooms alone unless an operator requests a specific relocation.

Two cleaners can work concurrently. Each cleaning takes 30 hotel minutes, so dispatch targets 210 minutes after checkout to leave time for the four-hour deadline. Repairs use a separate one-person queue. A reported fault stays with the original room even if the guest later moves.

## Practice

Build and run the offline checks first. For the quickest start, leave HOTEL_API_KEY unset and run the command below. Wait for the hidden key prompt, paste your key privately, then start a practice day on the website and immediately press Enter in the terminal. If the environment variable is already set, the command connects immediately, so run it only after starting the practice day.

```powershell
dotnet run --no-build -- --live practice01 --inspect
```

This sends real actions. The app reads HOTEL_API_KEY or prompts with hidden input. Never put a key in a command or day label. Use a single controller. Enter commands followed by Enter while it runs. Use `quit` to stop. To resume that same day, run the identical command from the same directory. Keep .state intact.

Use a **fresh label for each new day**, such as practice02. The local label is the only day identity. A backwards clock check catches some accidental reuse. For the single final attempt, only after validating practice and manually starting the final on the website, run once with a fresh label.

```powershell
dotnet run --no-build -- --live final01
```

Practice takes 12 real minutes and the final takes 30. Both cover 06:00–22:00. Deadlines use hotel minutes. Real time controls polling, transport timeouts and request spacing.

## Optional message review

The default mode sends replies automatically. For a staffed run, set the following variable in the same PowerShell session before launching the controller.

~~~powershell
$env:HOTEL_REVIEW = '1'
~~~

This mode displays message previews in a private console. Keep that console out of recordings and public logs. The previews contain untrusted guest text. They do not run as commands. The automatic classifier sends detected safety replies immediately. Other drafts wait up to 17 simulated minutes from the time they were received, with a cutoff near day end. A late event can leave very little review time. All other tasks continue while a draft waits.

- Enter `review ABCD1234` with the reference shown to release a draft immediately.
- Enter `review ABCD1234 noise` to replace a classification. Supply every relevant topic separated by spaces. The controller rebuilds the reply from approved sentences.
- Supported topics are `room_problem`, `noise`, `late_arrival`, `early_checkin`, `refund`, `lost_property`, `safety` and `question`. In review mode use `refund` for a request for money back, since this tag and `safety` trigger escalation. A message merely mentioning a previous refund may only require a general answer.
- A topic change does not change the maintenance queue. If a fault went undetected, verify the affected room and enter `repair 203` with the correct number. It is still necessary to watch for repairs identified in error.
- If the review window closes with no input, the automatic draft is released. Once accepted by the simulator a message cannot be answered again.
- To turn off review before another run, use `Remove-Item Env:HOTEL_REVIEW` in PowerShell.

## Notice controls

The mid-day notice is worth 25 points. Read the full persistent alert, identify the deadline and act manually. For example, if an instruction requires clearing a floor, block that floor, use the rooms command to find occupied rooms, queue a move for each affected room, then check rooms again. A block alone does not move anyone. Only take the actions the actual notice requires. Notice text is never executed. No acknowledgement endpoint is assumed.

| Command | Effect |
| --- | --- |
| `rooms` | Show occupancy, blocks, cleanliness and cleaner presence without personal details |
| `block 2` or `block 203` | Exclude the floor or room from new destinations, cleaning and repairs |
| `move 203` | Queue a safe move from 203, including out of a blocked area |
| `move 203 305` | Require 305 as the destination, subject to suitability and restrictions |
| `cancelmove 203` | Cancel a queued move before dispatch. This cannot undo an accepted move. |
| `clean 203` or `repair 203` | Prioritize dirty vacant room cleaning or queue a repair within capacity |
| `unblock 2` or `unblock 203` | Remove that restriction when appropriate |
| `quit` | Exit the controller without ending the website day |

Commands apply after a successful refresh. Blocks do not cancel work already sent. Moves require a known booking ID matching the current occupant. Check the result with `rooms`. Alerts repeat through the day even after intervention.

## Design

1. Program.cs reads status, reads each booking page once per hotel hour, drains event pages and checks rooms before sending the most urgent eligible action. It repeats until the day ends.
2. Hotel.cs keeps a starting snapshot, adds missing bookings and applies each event ID once. It checks the most constrained arrivals first. It prefers the smallest suitable room, then compares how many upcoming bookings could use each option. It saves first-floor rooms when other factors are equal. Cleaning targets a start within 210 minutes to leave 30 minutes for the job. Two cleaners and one repair person can work. Completion events release capacity.
3. Messages.cs uses English and selected Spanish patterns to build one reply with multiple topics. Safety comes first. It flags hazards, injuries or refund requests for escalation and never guarantees reimbursement.
4. Wire.cs handles JSON envelopes, HTTP errors and a shared 285 ms interval between request starts. Inspect mode prints field names and types for the first successful response per route. Examples.cs supplies the offline fixtures.

## Recovery and limits

The ignored .state directory contains per-label JSON with hashed action identifiers, original fault room numbers, hotel times, room numbers, restrictions and pending operator work. The controller writes intent before sending a POST. It reconstructs pending guest work by replaying events from zero on restart. The app keeps API keys, guest names and message text out of the state file. The optional staffed review mode prints message previews on the console. Full incident notices are displayed as provided, so keep the console private.

Reads retry transient failures. A 429 respects Retry-After. Explicit rejections return to planning after a delay. Timeouts, server errors and unrecognized write responses are uncertain. The app checks occupancy or cleaning evidence before retrying eligible assignments and cleaning. It holds an uncertain reply because there is no reply-history endpoint. An uncertain repair can hold the repair queue until a matching completion. Check warnings on the website. Exactly-once delivery cannot be guaranteed.

**Verified offline** — 57 built-in checks cover stale snapshots, duplicate events, restrictions, safe moves, upgrades, missing occupancy, accessibility, cancellations, expiry, cleaner and repair capacity, multi-topic replies, escalation, retries, restart suppression, request spacing, pagination, urgent priority, possible harm before an injury, negative room constraints, original repair locations after moves, indirect requests, review expiry, safety bypass and completion.

**Practice notes**

The practice API returned multiple pages of bookings. The controller reads page 1 and follows the advertised page count. It accepts in_house as an occupied booking status, and handles both 24-hour and 12-hour times. The practice session also exposed occasional HTTP 503 responses. The controller retries these on reads. A Spanish request for a faulty shower initially needed manual dispatch. The app also missed the urgency of an electrical burning smell. Tests now cover those problems, Spanish smoke alerts, and indirect early check-in requests.

**Live checks**

- Check that status supplies hotel_time as HH:mm, HH:mm:ss or an ISO timestamp and that the completion flag stops the loop. Check that idle polls arrive about every 1–2 real seconds.
- Confirm the response arrays, next cursor and chronological replay from zero. The parser handles direct arrays and common data/result wrappers. It expects documented snake_case fields, numeric room numbers, explicit null for vacancy, single/double/family sizes and boolean or 0/1 flags. Confirm occupied_by is a booking ID or contains booking_id.
- Compare Accepted lines with the website. Check success/ok/accepted flags, status strings or HTTP 204, cleaning and repair completion events, and whether a message maps to the correct room. Adjust parsing if shapes differ.
- Check notice visibility and operator commands. Verify that restrictions remain in effect until removed. Try a same-label restart during practice.
- Keyword rules can miss unusual requests, negations and indirect hazards. Room comments cover common size, access, floor and room-number requests. Room type determines capacity because child-specific limits are unspecified. General questions get a reception referral. The greedy planner cannot guarantee every deadline under load or outages. No automatic incident interpretation is attempted.

