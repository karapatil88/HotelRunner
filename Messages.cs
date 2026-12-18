static class Messages
{
    public static (JsonObject Body, bool Safety, bool Repair) Answer(JsonNode id, string text)
    {
        bool Has(string pattern) => Regex.IsMatch(text, pattern, RegexOptions.IgnoreCase);
        text = text.Replace((char)0x2019, (char)39);
        text = Regex.Replace(text, @"\s+", " ").Trim();
        bool injury = Has(@"\b(injur\w*|hurt\w*|fell|fallen|slipped|tripped|bleed\w*|blood|pain\w*|burned|burnt|cut myself|unconscious|dizzy|shocked|sick|fracture\w*|sprain\w*|ambulance)\b|broken (arm|leg|bone)|can't breathe");
        if (Has(@"no one (was |is )?(hurt|injured)|nobody (was |is )?(hurt|injured)|no injuries|not injured") && !Has(@"bleeding|fracture|unconscious")) injury = false;
        // A credible risk needs the same fast response as an injury.
        var riskText = Regex.Replace(text,
            @"\b(non[- ]?smoking|smoke[- ]?free|no smoking|smoking policy|fireplace|fire drill|no (?:smoke|fire|danger|gas leak)|(?:no|without) (?:safety )?risk)\b",
            "", RegexOptions.IgnoreCase);
        bool spanish = Has(@"¿|\b(?:ducha|funciona|habitaci[oó]n|arreglar\w*|agua|ruido|reembolso|roto|rota|humo|fuego)\b");
        bool electricalRisk = Has(@"(?:burning|burnt|scorch\w*|melting|overheating|hot).{0,45}(?:power socket|socket|plug|outlet|wir(?:e|ing)|charger)|(?:socket|plug|outlet|wir(?:e|ing)|charger).{0,40}(?:burning|burnt|scorch\w*|melt\w*|overheat\w*|hot\b)");
        bool safety = electricalRisk || injury || Has(@"(?:burning smell|smell (?:something )?burning|smells like (?:smoke|burning)|smell of burning|scent of gas|gas smell|smell gas|ceiling.{0,25}(?:falling|collapsing|bulging))") || Has(@"\b(?:peligro|humo|fuego|chispas|inundaci[oó]n|herid[oa]|incendio)\b|suelo mojado|me ca[ií]|olor a gas") || Regex.IsMatch(riskText,
            @"\b(unsafe|danger\w*|hazard\w*|smoke|fire|gas|sparks?|sparking|slippery|flood\w*|threat\w*|intruder|shatter\w*|emergency|electrocut\w*|scald\w*)\b" +
            @"|electric(?:al)? (?:shock|fault|risk)|(?:exposed|bare|live|loose) wir|broken glass|carbon monoxide|(?:won't|cannot|can't|doesn't|will not|does not) lock" +
            @"|lock (?:is )?(?:broken|faulty|not working)|(?:wet|slippery) (?:bathroom )?floor|(?:water|puddle).{0,35}(?:ceiling|socket|outlet|light fitting|electri|on the floor)" +
            @"|(?:loose|broken|wobbly) (?:handrail|railing|balcony|banister)|(?:handrail|railing|balcony|banister).{0,15}(?:loose|broken|wobbly)|(?:could|might) (?:fall|slip|trip)|safety (?:issue|concern|risk)",
            RegexOptions.IgnoreCase);
        bool cooling = Has(@"(?:ac|air.?con|unit|heater|radiator|heating).{0,55}(?:won't cool|blow\w* (?:warm|hot|cold)|not cool|not heat|won't turn|making a racket)|(?:like an oven|freezing).{0,50}(?:unit|heater|air.?con)|(?:tap|toilet|shower).{0,40}(?:overflow|trickle|running (?:all|constantly)|no water)");
        var faultText = Regex.Replace(text, @"\bbroken (arm|leg|bone|wrist|ankle|phone|laptop)\b", "", RegexOptions.IgnoreCase);
        bool repair = cooling || electricalRisk || Has(@"\b(?:no funciona\w*|roto|rota|arreglar\w*|gotea|averiad[oa])\b|no hay agua caliente|poca agua|fuga de agua|ne fonctionne (?:plus|pas)|funktioniert nicht|kaputt") || Regex.IsMatch(faultText,
            @"broken|broke\b|leak|not work|stopped working|isn't working|doesn't work|does not work|(?:won't|will not|cannot|can't) (lock|open|close|start|turn|work|flush)" +
            @"|malfunction|repair|damaged|clog|blocked|no hot water|no power|faulty|drip|spark|jammed|stuck|out of order|not turning on|exposed wir|loose (?:handrail|railing)|water.{0,30}ceiling",
            RegexOptions.IgnoreCase);
        bool priorRefund = Has(@"refund (?:from|at) (?:my |the )?(?:last|previous|another|other) (?:hotel|place)|refund.{0,30}(?:arrived|came through|received|credited)") && !Has(@"(?:want|request|need|give me).{0,15}refund");
        bool refund = !priorRefund && Has(@"free of charge|amount (?:will be |to be )?returned|return (?:my|the) (?:money|payment)|refund|money back|reimburse|compensat|charge ?back|money returned|reembolso|devoluci[oó]n|remboursement");
        bool request = refund && !Has(@"no (?:quiero|necesito) (?:un )?reembolso|no refund|(?:don't|do not) (need|want|require) (?:a |my )?(?:refund|money back)|refund policy|refund status|refund (arrive|issued)|already refunded|when will .*refund");
        var topics = new JsonArray();
        var lines = new List<string> { "Thank you for letting us know." };
        void Add(bool match, string topic, string line)
        {
            if (match) { topics.Add(topic); lines.Add(line); }
        }
        Add(safety, "safety", "Please move away from danger if safe and call local emergency services for immediate danger or injury. Contact reception urgently.");
        Add(repair || Has(@"dirty|stain|smell|too (hot|cold)|mould|mold|pest|bedbug|room problem|air condition|towels?|unclean"), "room_problem", "I'm sorry about the room issue. Please let reception know a safe time for staff to check it.");
        Add(Has(@"ruido|ruidos[oa]|bass (?:from|upstairs|downstairs)|banging|stomping|slamming|thumping|woken (?:us|me|my)|noise|noisy|loud|music|shouting|can't sleep"), "noise", "Sorry for the disturbance. Please tell us where the noise is coming from so we can investigate.");
        Add(Has(@"llegar[eé] tarde|retrasado|late arrival|arriv\w* .*late|running late|delayed|late check.?in|check.?in late|arriv\w* after|check.?in after|be there late|be late"), "late_arrival", "Please confirm your expected arrival time with reception so we can plan for a late arrival.");
        Add(Has(@"get (?:in|into).{0,45}before check.?in|before (?:the )?(?:usual |normal )?check.?in|earlier than.{0,25}check.?in|llegar antes|early check.?in|check.?in early|arriv\w* early|early arrival|check.?in before|arriv\w* before"), "early_checkin", "Early check-in depends on a suitable room being ready. Please check with reception on arrival.");
        Add(refund, "refund", "Only a manager can approve a refund. " + (request ? "I will refer your request for review." : "Reception can help with your enquiry."));
        Add(Has(@"perd[ií]|olvid[eé]|lost|missing|left behind|forgot|left my|can't find|left (?:a |an |our )|found a"), "lost_property", "Please tell reception the item's description and where and when you last saw it so staff can search.");
        Add(topics.Count == 0 || Has(@"\?|\b(what|when|where|how|why|which)\b"), "question", "Reception can confirm any outstanding details and help with your question.");
        if (spanish)
        {
            lines.Clear();
            lines.Add("Gracias por avisarnos.");
            foreach (var topic in topics)
                lines.Add(topic?.ToString() switch
                {
                    "safety" => "Aléjese del peligro si puede hacerlo sin riesgo. En caso de peligro inmediato, llame a emergencias y avise a recepción.",
                    "room_problem" => "Lamentamos el problema. ¿Cuándo podemos entrar para revisarlo?",
                    "noise" => "Lamentamos las molestias. ¿De dónde viene el ruido?",
                    "late_arrival" => "Confirme su hora de llegada con recepción para organizar la entrada.",
                    "early_checkin" => "La entrada anticipada depende de la disponibilidad de una habitación limpia.",
                    "refund" => "Solo la gerencia puede autorizar un reembolso.",
                    "lost_property" => "Indíquenos qué objeto perdió y dónde lo vio por última vez.",
                    _ => "Recepción puede ayudarle con los detalles."
                });
        }
        return (new() { ["message_id"] = id.DeepClone(), ["text"] = string.Join(" ", lines), ["topics"] = topics, ["escalate"] = request || safety }, safety, repair);
    }
}

