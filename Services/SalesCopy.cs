using System.Text;
using System.Text.RegularExpressions;

namespace ShopifyCrm.Services;

/// <summary>
/// v7.5.1 — Sales Copy v3.4-FULL: deterministic copy mode and the listing-description validator
/// (v3.3 gates L01–L60 + v3.4 gates L62–L67, warning L68, batch check L70).
/// Pure functions only; no I/O, no AI calls. Output contract of the planner (12 keys) is unchanged.
/// </summary>
public static class SalesCopy
{
    public const string Version = "3.4-conservative-1";
    public static readonly string[] CopyModes = { "full", "design_only" };

    // ---------------------------------------------------------------- copy mode
    // "full" only when the customer's own notes name a real place, business, event or use for the sign.
    // Matched on word boundaries, case-insensitive, in customerNotes only (never in the logo or sourceNotes).
    public static readonly string[] ContextLexicon =
    {
        // business / retail
        "shop", "store", "boutique", "showroom", "checkout", "storefront", "business", "company", "brand", "office", "reception",
        "lobby", "clinic", "dental", "salon", "barber", "nails", "lashes", "spa", "tattoo", "gym", "fitness", "yoga", "studio",
        "agency", "workshop", "garage", "dealership", "warehouse", "booth", "market", "bakery", "cafe", "café", "coffee shop",
        "restaurant", "bar", "pub", "brewery", "taproom", "lounge", "club", "hotel", "airbnb", "rental", "kiosk", "hangar",
        // media
        "podcast", "stream", "streaming", "twitch", "youtube", "channel", "backdrop", "camera", "recording", "video",
        // home
        "bedroom", "living room", "kitchen", "dining room", "man cave", "game room", "gaming room", "home bar", "nursery",
        "kids room", "playroom", "basement", "patio", "porch", "hallway", "above the bed", "over the couch", "room",
        // occasion
        "wedding", "engagement", "anniversary", "birthday", "baby shower", "graduation", "party", "event", "grand opening",
        "gift", "present", "christmas", "holiday",
        // Vietnamese
        "cửa hàng", "quán", "văn phòng", "phòng ngủ", "phòng khách", "đám cưới", "sinh nhật", "quà"
    };

    public static string CopyMode(string? customerNotes)
    {
        var text = StripContactTokens(customerNotes ?? "");
        return ContextLexicon.Any(t => ContainsPhrase(text, t)) ? "full" : "design_only";
    }

    // ---------------------------------------------------------------- fixed wording
    public static readonly string[] FinalSentences =
    {
        "This is a digital mockup; you'll approve a design proof before production.",
        "The images here are digital mockups; nothing is built until you approve the design proof.",
        "What you see is a digital mockup — your design proof comes to you for approval before we build.",
    };
    public static string SizeSentence(int size) => $"Made at {size} inches on the longest side; other sizes are selectable on this page.";

    static readonly string[] UnlitWords = { "pastel", "muted", "matte", "silicone" };
    static readonly string[] Topics =
    {
        "ship", "shipping", "deliver", "delivery", "arrive", "arrival", "business day", "warrant", "warranty", "guarantee", "refund",
        "revision", "remote", "dimmer", "adapter", "power cord", "plug", "outlet", "install", "mount", "mounting", "screw", "standoff",
        "hours", "energy", "volt", "handcraft", "made to order", "support", "contact", "coupon", "discount", "price", "ready to hang"
    };
    static readonly string[] Banned =
    {
        "drawn in light", "brought to life", "come to life", "comes to life", "statement piece", "elevate", "stunning", "eye-catching",
        "one of a kind", "truly unique", "perfect for", "look no further", "whether you're", "everyone will", "guests will",
        "customers will", "imagine a world", "picture this"
    };
    static readonly Regex Prediction = new(@"\b(customers|guests|visitors|everyone|people|they)\s+will\b|\bwill (love|stop|notice|ask|remember)\b",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
    static readonly string[] CtaPhrases =
    {
        "make it yours", "make the", "choose the size", "choose your size", "pick your size", "pick the size", "pick her size",
        "bring it home", "bring the", "put it on", "put the", "order yours", "make it hers", "make him yours", "make the gift yours"
    };
    static readonly string[] CtaUrgency = { "buy now", "order now", "hurry", "limited", "only", "last chance", "don't miss", "today only", "before it's gone" };
    static readonly string[] SettingLexicon =
    {
        "shop", "store", "boutique", "showroom", "counter", "storefront", "business", "company", "brand", "office", "reception", "lobby",
        "clinic", "salon", "barber", "spa", "tattoo", "gym", "studio", "agency", "workshop", "garage", "warehouse", "booth", "market",
        "bakery", "cafe", "coffee", "restaurant", "bar", "pub", "brewery", "lounge", "club", "hotel", "podcast", "stream", "channel",
        "backdrop", "camera", "recording", "bedroom", "living room", "kitchen", "man cave", "game room", "nursery", "basement", "patio",
        "wedding", "anniversary", "birthday", "graduation", "party", "event", "opening", "gift", "christmas", "holiday", "hangar", "kiosk"
    };
    // v3.4
    static readonly Regex BritishSpelling = new(@"\b(colour\w*|centre\w*|recognis\w*|favourite\w*|neighbour\w*|organis\w*|personalis\w*|realis\w*|metre\w*|theatre|grey)\b",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
    public static readonly string[] Claims =
    {
        "every guest", "every visitor", "every customer", "everyone who", "pointing it out", "asking where", "showing it to",
        "gets talked about", "for years", "no one else", "nobody else", "anyone else", "in the world", "rare", "most personal", "the best",
        "perfect gift", "exactly as you drew it", "exactly as drawn", "same as before", "the size it was before", "makes this design yours",
        "makes this design theirs", "makes this design hers", "all yours", "all their own", "unmistakably", "call its own", "exactly the",
        "kept exactly", "will feel", "will love"
    };
    public static readonly string[] Places =
    {
        "counter", "bench", "door", "shelf", "bar top", "kitchen", "desk", "bedroom", "living room", "office", "lobby", "reception",
        "window", "storefront", "hallway", "entrance", "street"
    };
    public static readonly string[] Identity =
    {
        "mom", "mum", "mother", "dad", "father", "daughter", "son", "wife", "husband", "children", "kids", "family", "couple", "host",
        "hosts", "team", "stage name", "hometown", "girlfriend", "boyfriend", "partner", "grandma", "grandpa"
    };
    static readonly Dictionary<string, string[]> IdentityEquivalents = new()
    {
        ["mom"] = new[] { "mom", "mum", "mother", "mommy" },
        ["mum"] = new[] { "mom", "mum", "mother", "mommy" },
        ["mother"] = new[] { "mom", "mum", "mother", "mommy" },
        ["dad"] = new[] { "dad", "father", "daddy" },
        ["father"] = new[] { "dad", "father", "daddy" },
    };
    public const string StockOffClause = "the full design stays visible when the sign is off";

    // ---------------------------------------------------------------- HTML
    /// <summary>Strict tokenizer: only &lt;p&gt; and &lt;strong&gt; (no attributes), &lt;strong&gt; only inside &lt;p&gt;, no nesting of &lt;p&gt;,
    /// entities limited to &amp;amp; &amp;lt; &amp;gt; &amp;quot; &amp;#39;, only literal whitespace outside paragraphs (entities always rejected there), no raw newlines inside a paragraph.</summary>
    public static (List<string> Paragraphs, List<string> Errors) Paragraphs(string html)
    {
        var errs = new List<string>(); var paras = new List<string>(); var cur = new StringBuilder();
        bool inP = false, inS = false; int i = 0;
        while (i < html.Length)
        {
            var c = html[i];
            if (c == '<')
            {
                var j = html.IndexOf('>', i);
                if (j < 0) { errs.Add("L02"); break; }
                var tag = html[i..(j + 1)];
                switch (tag)
                {
                    case "<p>": if (inP) errs.Add("L03"); inP = true; cur.Clear(); break;
                    case "</p>": if (!inP || inS) errs.Add("L03"); inP = false; paras.Add(cur.ToString()); break;
                    case "<strong>": if (!inP || inS) errs.Add("L03"); inS = true; break;
                    case "</strong>": if (!inS) errs.Add("L03"); inS = false; break;
                    default: errs.Add("L02"); break;
                }
                i = j + 1;
            }
            else if (c == '>') { errs.Add("L02"); i++; }
            else if (c == '&')
            {
                var m = Regex.Match(html[i..], "^&(amp|lt|gt|quot|#39);");
                if (!m.Success) { errs.Add("L01"); i++; }
                else { if (inP) cur.Append(System.Net.WebUtility.HtmlDecode(m.Value)); else errs.Add("L04"); i += m.Length; }
            }
            else
            {
                if (inP) { if (c == '\n' || c == '\r') errs.Add("L06"); cur.Append(c); }
                else if (!char.IsWhiteSpace(c)) errs.Add("L04");
                i++;
            }
        }
        if (inP || inS) errs.Add("L03");
        return (paras.Select(p => Regex.Replace(p, @"\s+", " ").Trim()).ToList(), errs);
    }

    public static string PlainText(string html) => string.Join(" ", Paragraphs(html).Paragraphs);
    public static int WordCount(string html) => PlainText(html).Split(' ', StringSplitOptions.RemoveEmptyEntries).Length;

    // ---------------------------------------------------------------- validator
    /// <param name="logoTextSources">Compatibility only; unverified generated prose is never evidence.</param>
    /// <returns>Error codes; empty list = PASS.</returns>
    public static List<string> Validate(string html, string copyMode, int size, string backing, string title, string customerNotes,
        IEnumerable<string>? logoTextSources = null)
    {
        return ValidateFindings(html, copyMode, size, backing, title, customerNotes, logoTextSources).Select(x => x.Code).Distinct().ToList();
    }

    // Safe diagnostics: terms come only from static validator lexicons, never input slices.
    public static List<ListingFinding> ValidateFindings(string html, string copyMode, int size, string backing, string title, string customerNotes,
        IEnumerable<string>? logoTextSources = null)
    {
        var codes = ValidateCore(html, copyMode, size, backing, title, customerNotes, logoTextSources);
        var low = PlainText(html).ToLowerInvariant();
        var findings = new List<ListingFinding>();
        void Add(string code, string term) { if (codes.Contains(code) && !findings.Any(x => x.Code == code && x.Term == term)) findings.Add(new(code, term)); }
        foreach (var w in MockupPolicy.ForbiddenText) if (HasPhrase(low, w)) Add("L40", MockupDiagnosticException.SafeTerm(w)!);
        foreach (var w in UnlitWords) if (HasPhrase(low, w)) Add("L41", w);
        foreach (var w in Topics) if (Regex.IsMatch(low, @"(?<![\\p{L}\\p{N}])" + Regex.Escape(w) + @"\\w*", RegexOptions.CultureInvariant)) Add("L42", w);
        if (low.Contains('$')) Add("L42", "price"); else if (low.Contains('%')) Add("L42", "percent");
        foreach (var w in Banned) if (HasPhrase(low, w)) Add("L43", w);
        var prediction = Regex.Match(low, @"\\b(customers|guests|visitors|everyone|people|they)\\s+will\\b|\\bwill (love|stop|notice|ask|remember)\\b"); if (prediction.Success) Add("L44", prediction.Value.ToLowerInvariant());
        foreach (var w in SettingLexicon) if (HasPhrase(low, w)) Add("L56", w);
        var british = BritishSpelling.Match(low); if (british.Success) Add("L62", british.Value.ToLowerInvariant());
        foreach (var w in Claims) if (HasPhrase(low, w)) Add("L63", w);
        foreach (Match m in Regex.Matches(low, @"\\b(picture|imagine)\\b")) Add("L64", m.Value);
        foreach (var w in Places) if (HasPhrase(low, w)) Add("L66", w);
        foreach (var w in Identity) if (HasPhrase(low, w)) Add("L67", w);
        return findings;
    }

    private static List<string> ValidateCore(string html, string copyMode, int size, string backing, string title, string customerNotes,
        IEnumerable<string>? logoTextSources = null)
    {
        if (!CopyModes.Contains(copyMode)) throw new ArgumentException("Unknown copy mode.", nameof(copyMode));
        if (html == null || html.Length > 10000 || html.Any(c => char.IsControl(c) && c is not ('\r' or '\n' or '\t'))) return ["L01"];
        var (paras, errs) = Paragraphs(html);
        if (errs.Count > 0) return errs;
        if (paras.Count == 0) return new List<string> { "L05" };
        var text = string.Join(" ", paras);
        var low = text.ToLowerInvariant();
        // Generated titles/alts/source prose are NOT independent evidence. Title permits caps/echo only.
        // ponytail: no verified transcription exists; numeric logo wording stays blocked until separately verified.
        var logo = title ?? "";
        var ctx = (customerNotes ?? "").ToLowerInvariant();
        bool full = copyMode == "full";

        int words = text.Split(' ', StringSplitOptions.RemoveEmptyEntries).Length;
        var (lo, hi) = full ? (140, 220) : (100, 170);
        var (plo, phi) = full ? (3, 4) : (2, 3);
        if (paras.Count < plo || paras.Count > phi) errs.Add("L05");
        if (words < lo || words > hi) errs.Add("L10");

        var last = paras[^1];
        var fin = FinalSentences.FirstOrDefault(f => last.EndsWith(f, StringComparison.Ordinal));
        if (fin == null) errs.Add("L20");
        else if (last != SizeSentence(size) + " " + fin) errs.Add("L21");
        var rest = string.Join(" ", paras.Take(paras.Count - 1)).ToLowerInvariant();
        if (rest.Contains("digital mockup") || rest.Contains("design proof")) errs.Add("L22");
        if (Count(low, "digital mockup") != 1 || Count(low, "design proof") != 1) errs.Add("L22");

        var allowedNumbers = new HashSet<string>();
        foreach (Match m in Regex.Matches(text, @"\d+"))
            if (m.Value != size.ToString(System.Globalization.CultureInfo.InvariantCulture) && !allowedNumbers.Contains(m.Value)) errs.Add("L30");

        var backingPhrase = $"{backing} acrylic cut to the shape of the design";
        if (Count(text, backingPhrase) != 1) errs.Add("L31");
        var other = backing == "clear" ? "black" : "clear";
        if (Regex.IsMatch(text, $@"\b{other} acrylic\b", RegexOptions.IgnoreCase)) errs.Add("L31");

        foreach (var w in MockupPolicy.ForbiddenText) if (HasPhrase(low, w)) errs.Add("L40");
        foreach (var w in UnlitWords) if (HasPhrase(low, w)) errs.Add("L41");
        foreach (var w in Topics)
        {
            var m = Regex.Match(low, @"\b" + Regex.Escape(w) + @"\w*");
            if (m.Success) errs.Add("L42");
        }
        if (Count(low, "proof") != 1) errs.Add("L42");
        if (text.Contains('$') || text.Contains('%')) errs.Add("L42");
        foreach (var b in Banned) if (low.Contains(b)) errs.Add("L43");
        if (Prediction.IsMatch(text)) errs.Add("L44");
        if (text.Contains('!')) errs.Add("L45");

        var hook = Regex.Match(html!, @"^<p><strong>([^<]*)</strong>");
        if (!hook.Success) errs.Add("L47");
        else if (text.Contains('?') && (Count(text, "?") != 1 || !hook.Groups[1].Value.TrimEnd().EndsWith('?'))) errs.Add("L47");

        if (paras.Count >= 2)
        {
            var sentences = Regex.Split(paras[^2], @"(?<=[.!?])\s+(?=[A-Z""])");
            var cta = sentences[^1].ToLowerInvariant();
            if (!CtaPhrases.Any(cta.Contains)) errs.Add("L48");
            if (CtaUrgency.Any(u => HasPhrase(cta, u))) errs.Add("L48");
            // L49 (v3.4-full, 06/11): the CTA sentence is bold — the penultimate paragraph ends with <strong>CTA</strong>.
            var rawParas = Regex.Matches(html!, "<p>(.*?)</p>").Select(m => m.Groups[1].Value).ToList();
            var bold = rawParas.Count >= 2 ? Regex.Match(rawParas[^2], "<strong>([^<]*)</strong>$") : Match.Empty;
            if (!bold.Success || Regex.Replace(System.Net.WebUtility.HtmlDecode(bold.Groups[1].Value), @"\s+", " ").Trim() != sentences[^1].Trim())
                errs.Add("L49");
        }
        if (Count(html!, "<strong>") != 2) errs.Add("L49");
        foreach (var w in SettingLexicon)
            if (HasPhrase(low, w) && (!full || !HasPhrase(ctx, w)))
                errs.Add("L56");

        foreach (Match m in Regex.Matches(text, @"\b[A-Z]{4,}\b"))
            if (!logo.ToUpperInvariant().Contains(m.Value)) errs.Add("L46");
        try
        {
            MockupPolicy.ValidateListingContactData(text);
        }
        catch (InvalidDataException) { errs.Add("L50"); }
        var titleCore = (title ?? "").Replace(" Logo - Custom LED Neon Sign", "").Trim().ToLowerInvariant();
        var head = string.Join(" ", text.Split(' ', StringSplitOptions.RemoveEmptyEntries).Take(8)).ToLowerInvariant();
        if (titleCore.Length > 0 && head.Contains(titleCore + " logo")) errs.Add("L60");

        // ---- v3.4
        if (BritishSpelling.IsMatch(low)) errs.Add("L62");
        foreach (var w in Claims) if (HasPhrase(low, w)) errs.Add("L63");
        if (Regex.Matches(low, @"\b(picture|imagine)\b").Count > 1) errs.Add("L64");
        if (full) foreach (var w in Places) if (HasPhrase(low, w) && !HasPhrase(ctx, w)) errs.Add("L66");
        foreach (var w in Identity)
            if (HasPhrase(low, w) && (!full || !(IdentityEquivalents.TryGetValue(w, out var eq) ? eq : new[] { w }).Any(x => HasPhrase(ctx, x))))
                errs.Add("L67");
        return errs;
    }

    /// <summary>L68 — warnings only (logged, never fail a job).</summary>
    public static List<string> Warnings(string html)
    {
        var w = new List<string>();
        if (PlainText(html).Contains(StockOffClause, StringComparison.OrdinalIgnoreCase)) w.Add("L68 stock off-clause");
        return w;
    }

    /// <summary>L70 — batch QA (offline): n-word shingles shared by more than <paramref name="share"/> of the descriptions,
    /// ignoring the mandated phrases (backing phrase, size sentence, closing sentences).</summary>
    public static List<(string Shingle, int Count)> BatchRepetition(IReadOnlyList<string> htmls, int n = 7, double share = 0.2)
    {
        var exempt = new[] { "acrylic cut to the shape of the design", "inches on the longest side; other sizes are selectable on this page" }.Concat(FinalSentences).ToArray();
        var counts = new Dictionary<string, int>();
        foreach (var h in htmls)
        {
            var t = PlainText(h).ToLowerInvariant();
            foreach (var e in exempt) t = t.Replace(e.ToLowerInvariant(), " ");
            var ws = Regex.Matches(t, "[a-z']+").Select(m => m.Value).ToArray();
            var seen = new HashSet<string>();
            for (int i = 0; i + n <= ws.Length; i++) seen.Add(string.Join(' ', ws[i..(i + n)]));
            foreach (var s in seen) counts[s] = counts.GetValueOrDefault(s) + 1;
        }
        var limit = Math.Max(2, (int)(share * htmls.Count));
        return counts.Where(kv => kv.Value > limit).OrderByDescending(kv => kv.Value).Select(kv => (kv.Key, kv.Value)).ToList();
    }

    public static string Prompt(string mode, int size) => "\nSALES DESCRIPTION CONTRACT (overrides earlier description wording; ready plans only):\n"
        + $"copyMode={mode}. Use US English, {(mode == "full" ? "140-220 words in 3-4 paragraphs" : "100-170 words in 2-3 paragraphs")}. "
        + "Return description as strict HTML: only <p> and <strong>, lowercase, no attributes, no other tags, no raw newlines inside paragraphs. "
        + "Use only &amp;, &lt;, &gt;, &quot; and &#39; entities. Exactly two strong elements: first sentence is a bold hook, and final sentence of penultimate paragraph is a bold, gentle CTA using 'Choose your size' or 'Make it yours'. "
        + "No urgency or exclamation marks; question mark only at end of hook. Do not echo title in opening eight words. "
        + "Describe specific visible geometry, linework, lettering and colors without inventing facts. Include exactly once: clear acrylic cut to the shape of the design. "
        + "Active two-image policy always uses CLEAR acrylic; black source/background metadata is not product truth. "
        + "Title, alt text and sourceNotes are AI-generated, NOT evidence for numbers, setting, identity, placement or product claims. No numeric logo text; only selected size is allowed. "
        + (mode == "full" ? "Setting, placement and identity must be explicitly supported by customerNotes; never inferred from logo or room staging. " : "Design only: no setting, recipient, business, occasion or use claims; no recipient identities even if customerNotes names them. ")
        + "No customer names, contact data, URLs, handles, order codes, pricing, shipping, warranty, hardware, voltage, installation or production claims. "
        + "Do not invent setting, use, placement, identity, claims, product specs, urgency or CTA promises; use only facts explicitly present in customerNotes. "
        + "No unlit-proof words: " + string.Join(", ", UnlitWords) + ". No Topics or price/percent markers: " + string.Join(", ", Topics.Concat(new[] { "price", "percent" })) + ". "
        + "No Banned phrases: " + string.Join(", ", Banned) + ". No CtaUrgency: " + string.Join(", ", CtaUrgency) + ". "
        + "No unsupported predictions or claims, British spelling, picture or imagine. No SettingLexicon terms: " + string.Join(", ", SettingLexicon) + ". "
        + "No Claims: " + string.Join(", ", Claims) + ". No Places: " + string.Join(", ", Places) + ". No Identity: " + string.Join(", ", Identity) + ". "
        + "No unsupported identity equivalents (mom/mum/mother, dad/father, or equivalent forms); use listed terms only when explicitly supported by customerNotes. "
        + "No unsupported predictions or claims, British spelling, picture or imagine. "
        + "Use only supported context: full may use customerNotes facts; design_only stays design-focused. "
        + "No unlit-proof language, hype, unsupported predictions, uniqueness claims or third-party claims. No all-caps words unless already in title. "
        + "Final paragraph MUST equal this exact text, without bold: " + SizeSentence(size) + " " + FinalSentences[0]
        + " No disclaimer elsewhere. Do not change the 12 JSON keys or image policy. Customer data follows:\n";

    public static MockupPlan Rewrite(MockupPlan plan, string description) => plan with { ListingDescription = description };

    // ---------------------------------------------------------------- retry contract (for the calling app)
    public const int MaxAttempts = 4; // initial description + three rewrites, then NeedsReview; no fallback text
    public static bool ShouldRetry(int attemptNumber, Exception error) => error is InvalidDataException && ListingValidation.Codes(error) != null && attemptNumber >= 1 && attemptNumber < MaxAttempts;
    // Caller owns durable non-reclaimable claim; checkpoint MUST commit before request.
    public static async Task ValidateWithRewritesAsync(MockupDocument doc, Func<Task> checkpoint,
        Func<string[], Task<string>> rewrite)
    {
        if (doc.CopyRewriteAttempted || doc.CopyRewriteCount != null || doc.CopyRewriteResults != null || doc.Failure != null)
            throw new InvalidDataException("Existing description checkpoints require manual reconciliation.");
        string[]? initialCodes = null;
        ListingFinding[]? initialFindings = null;
        for (var attempt = 1; ; attempt++)
        {
            string[] codes;
            ListingFinding[] findings;
            try
            {
                MockupPolicy.ValidateSalesCopy(doc.Plan ?? throw new InvalidDataException("Missing plan."), doc.Notes);
                doc.Failure = null;
                return;
            }
            catch (InvalidDataException error) when (ShouldRetry(attempt, error))
            {
                codes = ListingValidation.SafeCodes(ListingValidation.Codes(error));
                findings = ListingValidation.SafeFindings(ListingValidation.Findings(error));
                initialCodes ??= codes;
                initialFindings ??= findings;
            }
            doc.CopyRewriteAttempted = true;
            doc.CopyRewriteCount = attempt;
            doc.CopyRewriteResults = attempt - 1;
            doc.Failure = new("description", null, "in_flight_reconcile", codes, initialCodes, findings, initialFindings);
            await checkpoint();
            // Request exceptions (including tagged provider errors) never enter validation retry handler.
            var description = await rewrite(codes);
            doc.Plan = Rewrite(doc.Plan!, description);
            doc.CopyRewriteResults = attempt;
        }
    }
    public static string RetryInstruction(IEnumerable<string> codes) =>
        "\nThe previous description failed these checks; rewrite only the description so that it passes them, keeping every fact unchanged: "
        + string.Join("; ", ListingValidation.SafeCodes(codes)) + "\n";

    // ---------------------------------------------------------------- helpers
    static int Count(string haystack, string needle)
    {
        int n = 0, i = 0;
        while ((i = haystack.IndexOf(needle, i, StringComparison.Ordinal)) >= 0) { n++; i += needle.Length; }
        return n;
    }
    static bool HasPhrase(string lowerText, string phrase) =>
        Regex.IsMatch(lowerText, @"(?<![\p{L}\p{N}])" + Regex.Escape(phrase.ToLowerInvariant()) + @"(?![\p{L}\p{N}])", RegexOptions.CultureInvariant);
    static bool ContainsPhrase(string text, string phrase) => HasPhrase(text.ToLowerInvariant(), phrase);
    internal static bool IsSafeFindingTerm(string code, string? term)
    {
        if (term is not { Length: > 0 and <= 80 }) return false;
        var exact = code switch
        {
            "L40" => MockupPolicy.ForbiddenText,
            "L41" => UnlitWords,
            "L42" => Topics.Concat(new[] { "proof", "price", "percent" }).ToArray(),
            "L43" => Banned,
            "L56" => SettingLexicon,
            "L62" => null,
            "L63" => Claims,
            "L64" => new[] { "picture", "imagine" },
            "L66" => Places,
            "L67" => Identity,
            _ => Array.Empty<string>()
        };
        if (exact?.Contains(term, StringComparer.OrdinalIgnoreCase) == true) return true;
        if (code == "L62") return BritishSpelling.IsMatch(term) && BritishSpelling.Match(term).Value == term;
        if (code == "L44") return Regex.IsMatch(term, @"^(customers|guests|visitors|everyone|people|they) will$|^will (love|stop|notice|ask|remember)$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
        return false;
    }
    static string StripContactTokens(string text) =>
        Regex.Replace(text, @"[^\s@]+@[^\s@]+|https?://\S+|\bwww\.\S+|(?<![\w@])@[A-Za-z0-9_.]{3,}|\+?\d[\d\s().-]{7,}\d", " ");
}

/// <summary>Sales Copy failures are thrown as the existing <see cref="InvalidDataException"/> (sealed in .NET, so it cannot be
/// subclassed) so current handlers keep working; the failing codes travel in <c>Exception.Data["SalesCopyCodes"]</c>.</summary>
public sealed record ListingFinding(string Code, string Term);

public static class ListingValidation
{
    public const string DataKey = "SalesCopyCodes";
    public const string FindingsKey = "SalesCopyFindings";
    static readonly HashSet<string> AllowedCodes = new(StringComparer.Ordinal)
    {
        "L01", "L02", "L03", "L04", "L05", "L06", "L10", "L20", "L21", "L22", "L30", "L31",
        "L40", "L41", "L42", "L43", "L44", "L45", "L46", "L47", "L48", "L49", "L50", "L56", "L60",
        "L62", "L63", "L64", "L66", "L67"
    };
    public static string[] SafeCodes(IEnumerable<string>? codes)
    {
        var safe = codes?.Select(c => c != null && AllowedCodes.Contains(c) ? c : "validation_failed").Distinct().ToArray();
        return safe is { Length: > 0 } ? safe : ["validation_failed"];
    }
    // Fixed rule explanations only; never include rejected copy or customer evidence.
    public static string Meaning(string code) => code switch
    {
        "L01" => "Invalid characters, entities or length",
        "L02" => "Unsupported HTML tag or delimiter",
        "L03" => "Invalid HTML nesting",
        "L04" => "Content outside paragraphs",
        "L05" => "Paragraph count outside copy-mode limit",
        "L06" => "Raw newline inside paragraph",
        "L10" => "Word count outside copy-mode limit",
        "L20" => "Missing exact final disclaimer",
        "L21" => "Final paragraph differs from required size and disclaimer",
        "L22" => "Disclaimer duplicated or outside final paragraph",
        "L30" => "Unsupported numeric claim",
        "L31" => "Required acrylic backing phrase missing, duplicated or contradicted",
        "L40" => "Forbidden product claim",
        "L41" => "Forbidden unlit wording",
        "L42" => "Forbidden topic, pricing or proof wording",
        "L43" => "Banned promotional phrase",
        "L44" => "Unsupported prediction",
        "L45" => "Exclamation mark",
        "L46" => "Unsupported all-caps word",
        "L47" => "Invalid bold opening hook or question mark",
        "L48" => "Missing gentle CTA or urgency in CTA",
        "L49" => "CTA not fully bold at penultimate paragraph end or strong count not two",
        "L50" => "Contact data or order code",
        "L56" => "Unsupported setting or use",
        "L60" => "Title echoed in opening words",
        "L62" => "Non-US spelling",
        "L63" => "Unsupported claim",
        "L64" => "Repeated picture or imagine wording",
        "L66" => "Unsupported placement",
        "L67" => "Unsupported identity",
        _ => "Validation detail unavailable"
    };
    public static InvalidDataException Failure(IReadOnlyList<string> codes) => Failure(codes.Select(c => new ListingFinding(c, "validation_failed")).ToArray());
    public static InvalidDataException Failure(IReadOnlyList<ListingFinding> findings)
    {
        var safeFindings = SafeFindings(findings);
        var safe = SafeCodes(safeFindings.Select(x => x.Code));
        var e = new InvalidDataException("Listing description failed Sales Copy validation: " + string.Join("; ", safe));
        e.Data[DataKey] = safe;
        e.Data[FindingsKey] = safeFindings;
        return e;
    }
    public static ListingFinding[] SafeFindings(IEnumerable<ListingFinding>? findings) => (findings ?? [])
        .Where(x => x is not null && AllowedCodes.Contains(x.Code) && SalesCopy.IsSafeFindingTerm(x.Code, x.Term))
        .Distinct().Take(100).ToArray();
    public static ListingFinding[]? Findings(Exception e) => e.Data[FindingsKey] is ListingFinding[] f ? SafeFindings(f) : null;
    /// <summary>Codes of a Sales Copy failure, or null when the exception is not one (data/evidence errors → NeedsReview, no retry).</summary>
    public static string[]? Codes(Exception e) => e is InvalidDataException && e.Data[DataKey] is string[] c ? SafeCodes(c) : null;
}
