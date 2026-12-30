using System.Globalization;
using CaratFlow.Api.Common.DI;
using CaratFlow.Api.Common.Services;
using CaratFlow.Api.Common.Utils;

namespace CaratFlow.Api.Summary;

/// <summary>A text code with its values, already formatted (12,34,567.89 · 84.320 · 24/12/2026).</summary>
public sealed record SummaryText(string Code, IReadOnlyDictionary<string, object?> Params);

/// <summary>Where a line leads: the list or document behind it. The page turns the kind into a route.</summary>
/// <param name="Kind">BILL, BILLS, VOIDS, ESTIMATES, COUNT, CASH_DAY, CASH_DAYS, SUMMARY, RECEIPT, OWING, OLD_GOLD, OLD_GOLD_BATCH, OLD_GOLD_OUT, PURCHASE, PURCHASES, STOCK, SUPPLIER_PAYMENT, SUPPLIER_PAYMENTS, SUPPLIER_DUE, SUPPLIER_CHEQUES, SUPPLIER_RETURN, SUPPLIER_RETURNS (all of the days), RETURNS_WAITING.</param>
public sealed record SummaryLink(string Kind, DateOnly From, DateOnly To, long? Id = null);

/// <param name="Section">ATTENTION, LATE or DAY, in that order.</param>
/// <param name="List">Texts joined into the line: <c>{{list}}</c> is "a, b"; <c>{{more}}</c> is " (a, b)", or nothing when empty.</param>
public sealed record SummaryLine(string Section, string Code, IReadOnlyDictionary<string, object?> Params, SummaryLink Link, IReadOnlyList<SummaryText> List);

/// <summary>
/// Turns stored numbers into lines. The ONE place that decides what is said, what needs attention and in which order: the page
/// shows these lines and the message is made of them, so the two can't tell different stories.
/// </summary>
public static class SummaryLines
{
    public const string Attention = "ATTENTION", Late = "LATE", OfDay = "DAY";

    private static readonly NumberFormatInfo Indian = MessageUtil.Indian;

    /// <summary>-₹1,500.00. U+2060 (word joiner, invisible) keeps the minus from staying behind at the end of a line.</summary>
    private static string Money(decimal v) => (v < 0 ? "-\u2060₹" : "₹") + Math.Abs(v).ToString("N2", Indian);
    private static string Weight(decimal v) => v.ToString("N3", Indian);
    public static string Date(DateOnly d) => d.ToString("dd/MM/yyyy", CultureInfo.InvariantCulture);

    private static Dictionary<string, object?> P(params (string Key, object? Value)[] values) => values.ToDictionary(v => v.Key, v => v.Value);

    public static IReadOnlyList<SummaryLine> From(DateOnly day, SummaryContent c)
    {
        var lines = new List<SummaryLine>();
        if (c.Previous is { } prev)
            lines.Add(new(Attention, $"SUMMARY_PREV_{prev.State}", P(("day", Date(prev.Day))), new("SUMMARY", prev.Day, prev.Day), []));

        // The day's own: what needs attention first, then the figures.
        if (c.Day.Closings.Count == 0)
        {
            if (c.Cash.CountedDifference is { } d)
                lines.Add(new(Attention, "SUMMARY_COUNTED_NOT_CLOSED", P(("amount", Money(d))), new("CASH_DAY", day, day), []));
            else if (c.Cash.Moved)
                lines.Add(new(Attention, "SUMMARY_NOT_CLOSED", P(), new("CASH_DAYS", day, day), []));
        }
        var own = BlockLines(c.Day).ToList();
        lines.AddRange(own.Where(l => l.Attention).Select(l => l.Line with { Section = Attention }));

        if (c.OldGoldOpen is { } gold)
        {
            var link = new SummaryLink("OLD_GOLD", day, day);
            if (gold.Waiting > 0)
                lines.Add(new(Attention, "SUMMARY_OLD_GOLD_WAITING", P(("count", gold.Waiting), ("no", gold.OldestNo ?? "?"),
                    ("day", gold.OldestDay is { } d ? Date(d) : "?")), link, []));
            if (gold.StillMissing > 0) lines.Add(new(Attention, "SUMMARY_OLD_GOLD_MISSING", P(("count", gold.StillMissing)), link, []));
            if (gold.LongOut > 0)
                lines.Add(new(Attention, "SUMMARY_OLD_GOLD_LONG_OUT", P(("count", gold.LongOut), ("no", gold.LongOutNo ?? "?"), ("days", SummaryOldGoldOpen.LongOutDays)),
                    new("OLD_GOLD_OUT", day, day), []));
        }

        if (c.PurchasesOpen is { Waiting: > 0 } open)
            lines.Add(new(Attention, "SUMMARY_PURCHASE_WAITING", P(("count", open.Waiting), ("no", open.OldestNo ?? "?"), ("days", SummaryPurchasesOpen.WaitingDays)),
                new("PURCHASES", day, day), []));

        if (c.ReturnsOpen is { Waiting: > 0 } noNote)
            lines.Add(new(Attention, "SUMMARY_RETURNS_WAITING", P(("count", noNote.Waiting), ("amount", Money(noNote.Amount)),
                ("days", noNote.OldestDay is { } oldest ? day.DayNumber - oldest.DayNumber : 0)), new("RETURNS_WAITING", day, day), []));

        if (c.Late is { } late)
            lines.AddRange(BlockLines(late).Where(l => l.Attention || !l.OnlyForDay).OrderByDescending(l => l.Attention)
                .Select(l => l.Line with { Section = Late }));

        lines.AddRange(own.Where(l => !l.Attention).Select(l => l.Line));
        if (c.PurchasesOpen is { TagsWithoutBill: > 0 } tagged)
            lines.Add(new(OfDay, "SUMMARY_TAGS_NO_BILL", P(("count", tagged.TagsWithoutBill)), new("STOCK", day, day), []));
        if (c.SuppliersOpen is { } owed)
        {
            if (owed.Soon > 0) lines.Add(new(OfDay, "SUMMARY_SUPPLIERS_SOON", P(("count", owed.Soon), ("amount", Money(owed.SoonAmount))), new("SUPPLIER_DUE", day, day), []));
            if (owed.Overdue > 0)
                lines.Add(new(OfDay, "SUMMARY_SUPPLIERS_OVERDUE", P(("count", owed.Overdue), ("amount", Money(owed.OverdueAmount))), new("SUPPLIER_DUE", day, day), []));
            if (owed.Cheques > 0)
                lines.Add(new(OfDay, "SUMMARY_CHEQUES_SOON", P(("count", owed.Cheques), ("amount", Money(owed.ChequeAmount))), new("SUPPLIER_CHEQUES", day, day), []));
        }
        if (c.Day.Closings.Count == 0 && !c.Cash.Moved && c.Cash.CountedDifference is null)
            lines.Add(new(OfDay, "SUMMARY_NOTHING_TO_CLOSE", P(), new("CASH_DAYS", day, day), []));
        return lines;
    }

    /// <summary>
    /// The same lines for the MESSAGE, which has room for the first few: the drawer, a count's missing pieces, goods sent back to suppliers
    /// and voids come first, so that ten payments of one evening can't push them out; then the cash given to suppliers as ONE line, payments
    /// taken back, and the rest as on the page. Several returns are ONE line too. The page still lists each return and each cash payment.
    /// </summary>
    public static IReadOnlyList<SummaryLine> ForMessage(DateOnly day, SummaryContent c)
    {
        var lines = From(day, c).Where(l => l.Code != CashPayment).ToList();
        AddReturns(c.Day, Attention);
        if (c.Late is { } lateReturns) AddReturns(lateReturns, Late);
        if (CashTotal(c.Day) is { } own) lines.Add(own with { Section = Attention });
        if (c.Late is { } late && CashTotal(late) is { } before) lines.Add(before with { Section = Late });
        return lines.OrderBy(l => l.Section == OfDay ? 0 : Rank(l.Code)).ToList(); // OrderBy is stable: equal ranks keep the page's order

        // One return says more by its own line (number, by whom); from two on, one line for all of them.
        void AddReturns(SummaryBlock b, string section)
        {
            foreach (var (code, total) in new[] { (Returned, ReturnsTotal(b)), (ShortSupply, ShortTotal(b)) })
            {
                if (total is null) continue;
                lines.RemoveAll(l => l.Section == section && l.Code == code);
                lines.Add(total with { Section = section });
            }
        }
    }

    private const string CashPayment = "SUMMARY_SUPPLIER_CASH", Returned = "SUMMARY_SUPPLIER_RETURN", ShortSupply = "SUMMARY_SHORT_SUPPLY";

    private static int Rank(string code) => code switch
    {
        _ when code.StartsWith("SUMMARY_PREV_", StringComparison.Ordinal) => 0,
        "SUMMARY_COUNTED_NOT_CLOSED" or "SUMMARY_NOT_CLOSED" or "SUMMARY_CLOSED_SHORT" or "SUMMARY_CLOSED_OVER" => 1,
        "SUMMARY_COUNT_MISSING" => 2, // before voids: gold that is not there is worse than a bill that was undone
        Returned or "SUMMARY_RETURNS_TOTAL" or ShortSupply or "SUMMARY_SHORT_TOTAL" => 3,
        "SUMMARY_VOID" => 4,
        "SUMMARY_SUPPLIER_CASH_TOTAL" => 5,
        "SUMMARY_SUPPLIER_CORRECTED" => 6,
        _ => 7,
    };

    private static SummaryLine? ReturnsTotal(SummaryBlock b)
    {
        var sent = b.Returns?.Returns.Where(r => r.CorrectsNo is null && r.Pieces > 0).ToList() ?? [];
        return sent.Count < 2 ? null : new(OfDay, "SUMMARY_RETURNS_TOTAL",
            P(("count", sent.Count), ("pieces", sent.Sum(r => r.Pieces)), ("weight", Weight(sent.Sum(r => r.Weight))), ("amount", Money(sent.Sum(r => r.Amount)))),
            new("SUPPLIER_RETURNS", b.From, b.To), ReturnParts(sent.Sum(r => r.Less), sent.Sum(r => r.More), sent.Sum(r => r.BelowShare)));
    }

    private static SummaryLine? ShortTotal(SummaryBlock b)
    {
        var claims = b.Returns?.Returns.Where(r => r.CorrectsNo is null && r.Missing > 0).ToList() ?? [];
        return claims.Count < 2 ? null : new(OfDay, "SUMMARY_SHORT_TOTAL",
            P(("count", claims.Count), ("pieces", claims.Sum(r => r.Missing)), ("weight", Weight(claims.Sum(r => r.MissingWeight))), ("amount", Money(claims.Sum(r => r.MissingAmount)))),
            new("SUPPLIER_RETURNS", b.From, b.To), []);
    }

    private static List<SummaryText> ReturnParts(decimal less, decimal more, decimal below)
    {
        var parts = new List<SummaryText>();
        if (less > 0) parts.Add(new("SUMMARY_PART_WEIGHED_LESS", P(("weight", Weight(less)))));
        if (more > 0) parts.Add(new("SUMMARY_PART_WEIGHED_MORE", P(("weight", Weight(more)))));
        if (below > 0) parts.Add(new("SUMMARY_PART_BELOW_SHARE", P(("amount", Money(below)))));
        return parts;
    }

    private static SummaryLine? CashTotal(SummaryBlock b)
    {
        if (b.Suppliers is not { Cash: { Count: > 0 } cash } s) return null;
        var above = cash.Count(x => x.DayTotal > s.CashLimit);
        return new(OfDay, "SUMMARY_SUPPLIER_CASH_TOTAL", P(("count", cash.Count), ("amount", Money(cash.Sum(x => x.Amount)))), new("SUPPLIER_PAYMENTS", b.From, b.To),
            above == 0 ? [] : [new("SUMMARY_PART_CASH_ABOVE_COUNT", P(("count", above), ("limit", Money(s.CashLimit))))]);
    }

    /// <param name="OnlyForDay">Says "nothing" or "all well": worth a line for the day itself, not among the late ones.</param>
    private sealed record Told(SummaryLine Line, bool Attention = false, bool OnlyForDay = false);

    private static IEnumerable<Told> BlockLines(SummaryBlock b)
    {
        SummaryLink Link(string kind, long? id = null) => new(kind, b.From, b.To, id);
        static SummaryLine L(string code, Dictionary<string, object?> p, SummaryLink link, IEnumerable<SummaryText>? list = null) =>
            new(OfDay, code, p, link, list?.ToList() ?? []);

        foreach (var c in b.Closings.Where(c => c.Difference != 0 || c.Counts > 1)) yield return new(Closing(c), Attention: true);
        foreach (var v in b.Voids)
            yield return new(L("SUMMARY_VOID", P(("no", v.BillNo), ("date", Date(v.BillDate)), ("amount", Money(v.Net)), ("by", v.By ?? "?")), Link("BILL", v.BillId)), Attention: true);
        foreach (var w in b.Weighings ?? [])
            yield return new(L(w.Found ? "SUMMARY_OLD_GOLD_DIFFERS" : "SUMMARY_OLD_GOLD_NOT_FOUND",
                P(("no", w.No), ("amount", Money(w.Difference)), ("taken", w.TakenBy ?? "?"), ("by", w.By ?? "?")), Link("OLD_GOLD", w.LotId)), Attention: true);
        foreach (var m in b.GoldMoves ?? [])
        {
            var p = P(("no", m.No), ("count", m.Packets), ("weight", Weight(m.Fine)), ("by", m.By ?? "?"));
            if (m.Back is { } back)
            {
                // Nobody told us yet what a normal loss is, so every melting is shown and the owner judges (D22).
                (p["back"], p["loss"]) = (Weight(back), Weight(m.Fine - back));
                p["percent"] = (m.Fine == 0 ? 0 : Math.Round((m.Fine - back) * 100 / m.Fine, 2, MidpointRounding.AwayFromZero)).ToString("N2", Indian);
            }
            if (m.Amount is { } amount) p["amount"] = Money(amount);
            yield return new(L($"SUMMARY_GOLD_{m.Kind}", p, Link(m.Kind == "USED" ? "OLD_GOLD" : "OLD_GOLD_BATCH", m.Id)), Attention: m.Kind is "MELTED" or "SOLD" or "USED");
        }
        foreach (var e in b.Purchases?.Attention ?? [])
            yield return new(L($"SUMMARY_PURCHASE_{e.Kind}", P(("no", e.No), ("pieces", e.Pieces), ("weight", Weight(e.Weight)), ("amount", Money(e.Amount)), ("by", e.By ?? "?")),
                Link("PURCHASE", e.BillId)), Attention: true);
        foreach (var r in b.Returns?.Returns ?? [])
        {
            if (r.CorrectsNo is { } first)
            {
                yield return new(L("SUMMARY_RETURN_TAKEN_BACK", P(("no", r.No), ("first", first), ("pieces", r.Pieces + r.Missing), ("amount", Money(r.Amount + r.MissingAmount)),
                    ("by", r.By ?? "?")), Link("SUPPLIER_RETURN", r.Id)), Attention: true);
                continue;
            }
            // One paper may hold both; they are two different things: gold that left, and gold that is said never to have come.
            if (r.Pieces > 0)
                yield return new(L(Returned, P(("no", r.No), ("pieces", r.Pieces), ("weight", Weight(r.Weight)), ("amount", Money(r.Amount)), ("by", r.By ?? "?")),
                    Link("SUPPLIER_RETURN", r.Id), ReturnParts(r.Less, r.More, r.BelowShare)), Attention: true);
            if (r.Missing > 0)
                yield return new(L(ShortSupply, P(("no", r.No), ("pieces", r.Missing), ("weight", Weight(r.MissingWeight)), ("amount", Money(r.MissingAmount)), ("by", r.By ?? "?")),
                    Link("SUPPLIER_RETURN", r.Id)), Attention: true);
        }
        foreach (var n in b.Returns?.CreditNotes ?? [])
            if (n.Withdrawn || n.Differs)
                yield return new(L(n.Withdrawn ? "SUMMARY_CREDIT_NOTE_WITHDRAWN" : "SUMMARY_CREDIT_NOTE_DIFFERS",
                    P(("no", n.No), ("amount", Money(n.Amount)), ("ours", Money(n.Ours)), ("by", n.By ?? "?")), Link("SUPPLIER_RETURN", n.ReturnId)), Attention: true);
        foreach (var r in b.Returns?.Corrected ?? [])
            yield return new(L("SUMMARY_MONEY_BACK_CORRECTED", P(("no", r.No), ("first", r.CorrectsNo ?? ""), ("by", r.By ?? "?")), Link("SUPPLIER_PAYMENTS"),
                Modes([new(r.Mode, r.Amount)])), Attention: true);
        foreach (var r in b.Suppliers?.Corrected ?? [])
            yield return new(L("SUMMARY_SUPPLIER_CORRECTED", P(("no", r.No), ("first", r.CorrectsNo ?? ""), ("by", r.By ?? "?")), Link("SUPPLIER_PAYMENT", r.Id),
                Modes([new(r.Mode, r.Amount)])), Attention: true);
        foreach (var x in b.Suppliers?.Cash ?? [])
            yield return new(L(CashPayment, P(("no", x.No), ("amount", Money(x.Amount)), ("by", x.By ?? "?")), Link("SUPPLIER_PAYMENT", x.Id),
                x.DayTotal > b.Suppliers!.CashLimit ? [new("SUMMARY_PART_CASH_ABOVE", P(("total", Money(x.DayTotal)), ("limit", Money(b.Suppliers.CashLimit))))] : []), Attention: true);
        foreach (var o in b.Suppliers?.OpeningsCorrected ?? [])
            yield return new(L("SUMMARY_SUPPLIER_OPENING_CORRECTED", P(("amount", Money(o.Amount)), ("by", o.By ?? "?")), Link("SUPPLIER_DUE")), Attention: true);
        foreach (var d in b.Discounts)
            yield return new(L("SUMMARY_DISCOUNT", P(("no", d.BillNo), ("amount", Money(d.Amount)), ("by", d.By ?? "?")), Link("BILL", d.BillId)), Attention: true);
        foreach (var r in b.Udhaar?.Attention ?? [])
        {
            var p = P(("no", r.No), ("first", r.CorrectsNo ?? ""), ("by", r.By ?? "?"));
            yield return new(L(r.CorrectsNo is null ? "SUMMARY_PAID_BACK" : "SUMMARY_RECEIPT_CORRECTED", p, Link("RECEIPT", r.Id),
                Modes([new(r.Mode, r.Amount)])), Attention: true);
        }
        foreach (var o in b.Udhaar?.OpeningsCorrected ?? [])
            yield return new(L("SUMMARY_OPENING_CORRECTED", P(("amount", Money(o.Amount)), ("by", o.By ?? "?")), Link("OWING")), Attention: true);
        foreach (var k in b.Counts)
        {
            var p = P(("no", k.Id), ("pieces", k.Missing), ("weight", Weight(k.MissingWeight)), ("by", k.By ?? "?"));
            yield return k.Cancelled ? new(L("SUMMARY_COUNT_CANCELLED", p, Link("COUNT", k.Id)), Attention: true)
                : k.Missing > 0 ? new(L("SUMMARY_COUNT_MISSING", p, Link("COUNT", k.Id)), Attention: true)
                : new(L("SUMMARY_COUNT_COMPLETE", p, Link("COUNT", k.Id)));
        }

        yield return b.Bills == 0
            ? new(L("SUMMARY_NO_SALES", P(), Link("BILLS")), OnlyForDay: true)
            : new(L("SUMMARY_SALES", P(("bills", b.Bills), ("amount", Money(b.Net))), Link("BILLS"), Metals(b.Sold)));
        if (b.Received.Count > 0) yield return new(L("SUMMARY_RECEIVED", P(), Link("BILLS"), Modes(b.Received)));
        if (b.Refunded.Count > 0) yield return new(L("SUMMARY_REFUNDED", P(), Link("VOIDS"), Modes(b.Refunded)));
        if (b.Udhaar is { } u)
        {
            if (u.Bills > 0) yield return new(L("SUMMARY_ON_UDHAAR", P(("bills", u.Bills), ("amount", Money(u.Amount))), Link("BILLS")));
            if (u.Received.Count > 0) yield return new(L("SUMMARY_UDHAAR_RECEIVED", P(), Link("BILLS"), Modes(u.Received)));
            if (u.Openings > 0)
                yield return new(L("SUMMARY_OPENINGS", P(("count", u.Openings), ("owed", Money(u.Owed)), ("advances", Money(u.Advances))), Link("OWING")));
        }
        if (b.OldGold.Count > 0)
            yield return new(L("SUMMARY_OLD_GOLD", P(("amount", Money(b.OldGold.Sum(o => o.Amount)))), Link("BILLS"), Metals(b.OldGold)));
        if (b.Purchases is { Bills: > 0 } bought)
            yield return new(L("SUMMARY_PURCHASES", P(("bills", bought.Bills), ("amount", Money(bought.Amount))), Link("PURCHASES")));
        if (b.Suppliers is { } paid)
        {
            if (paid.Paid.Count > 0) yield return new(L("SUMMARY_SUPPLIERS_PAID", P(), Link("SUPPLIER_PAYMENTS"), Modes(paid.Paid)));
            if (paid.Openings > 0)
                yield return new(L("SUMMARY_SUPPLIER_OPENINGS", P(("count", paid.Openings), ("owed", Money(paid.Owed)), ("advances", Money(paid.Advances))), Link("SUPPLIER_DUE")));
        }
        if (b.Returns is { } sentBack)
        {
            if (sentBack.MoneyBack.Count > 0) yield return new(L("SUMMARY_MONEY_BACK", P(), Link("SUPPLIER_PAYMENTS"), Modes(sentBack.MoneyBack)));
            if (sentBack.CreditNotes.Count(n => !n.Withdrawn) is > 0 and var notes)
                yield return new(L("SUMMARY_CREDIT_NOTES", P(("count", notes), ("amount", Money(sentBack.CreditNotes.Where(n => !n.Withdrawn).Sum(n => n.Amount)))), Link("SUPPLIER_RETURNS")));
        }
        if (b.Estimates > 0)
            yield return new(L("SUMMARY_ESTIMATES", P(("made", b.Estimates), ("open", b.EstimatesNeverBilled)), Link("ESTIMATES")), OnlyForDay: b.EstimatesNeverBilled == 0);
        foreach (var c in b.Closings.Where(c => c.Difference == 0 && c.Counts <= 1)) yield return new(Closing(c));
    }

    private static SummaryLine Closing(SummaryClosing c)
    {
        var more = new List<SummaryText>();
        if (c.Counts > 1) more.Add(new("SUMMARY_PART_COUNTED", P(("times", c.Counts), ("first", Money(c.FirstDifference ?? 0)))));
        if (c.Late != 0) more.Add(new("SUMMARY_PART_LATE_CASH", P(("amount", Money(c.Late)))));
        if (c.FromDay != c.Day) more.Add(new("SUMMARY_PART_SINCE", P(("day", Date(c.FromDay)))));
        var code = c.Difference switch { < 0 => "SUMMARY_CLOSED_SHORT", > 0 => "SUMMARY_CLOSED_OVER", _ => "SUMMARY_CLOSED_EVEN" };
        return new(OfDay, code, P(("amount", Money(Math.Abs(c.Difference)))), new("CASH_DAY", c.Day, c.Day), more);
    }

    private static IEnumerable<SummaryText> Modes(IEnumerable<Sales.Invoices.ModeTotal> modes) =>
        modes.Select(m => new SummaryText($"SUMMARY_PART_{m.Mode}", P(("amount", Money(m.Amount)))));

    private static IEnumerable<SummaryText> Metals(IEnumerable<MetalWeight> metals) =>
        metals.Select(m => new SummaryText($"SUMMARY_PART_{m.Metal}", P(("weight", Weight(m.Weight)))));
}

/// <summary>
/// The message: the lines as plain text, at most 1,024 characters (WhatsApp's longest template body; the column's too). What
/// doesn't fit is counted in one line, never cut in the middle. English for now: texts come from the message seed, so another
/// language needs its texts and this one parameter (D9).
/// </summary>
[Singleton]
public sealed class SummaryMessageText(MessageService texts)
{
    public const int MaxLength = 1024;
    private const int MostAttention = 4, MostLate = 3;
    private const string Language = "en";

    public async Task<string> WriteAsync(string branch, DateOnly day, DateTimeOffset writtenAt, SummaryContent content, CancellationToken ct)
    {
        var lines = SummaryLines.ForMessage(day, content);
        var at = writtenAt.ToIst();
        var upTo = at.ToString(DateOnly.FromDateTime(at) == day ? "HH:mm" : "dd/MM HH:mm", CultureInfo.InvariantCulture);
        var head = await TextAsync("SUMMARY_HEAD", new() { ["branch"] = Short(branch), ["day"] = SummaryLines.Date(day), ["at"] = upTo }, ct);

        var attention = await AllAsync(lines, SummaryLines.Attention, ct);
        var ofDay = await AllAsync(lines, SummaryLines.OfDay, ct);
        var late = new List<string>();
        if (content.Late is { } l)
        {
            var days = SummaryLines.Date(l.From) + (l.To == l.From ? "" : " - " + SummaryLines.Date(l.To));
            foreach (var line in await AllAsync(lines, SummaryLines.Late, ct))
                late.Add(await TextAsync("SUMMARY_LATE_LINE", new() { ["days"] = days, ["line"] = line }, ct));
        }

        for (int a = MostAttention, b = MostLate; ; a = Math.Max(0, a - 1), b = Math.Max(0, b - 1))
        {
            var hidden = Math.Max(0, attention.Count - a) + Math.Max(0, late.Count - b);
            var parts = new List<string> { head };
            parts.AddRange(attention.Take(a));
            parts.AddRange(late.Take(b));
            parts.AddRange(ofDay);
            if (hidden > 0) parts.Add(await TextAsync("SUMMARY_MORE", new() { ["count"] = hidden }, ct));
            var text = string.Join('\n', parts);
            if (text.Length <= MaxLength) return text;
            // Only many counts or closings of one day could get here; the page has them all.
            if (a == 0 && b == 0) return text[..MaxLength];
        }
    }

    private async Task<List<string>> AllAsync(IReadOnlyList<SummaryLine> lines, string section, CancellationToken ct)
    {
        var result = new List<string>();
        foreach (var line in lines.Where(l => l.Section == section))
        {
            var list = new List<string>();
            foreach (var part in line.List) list.Add(await TextAsync(part.Code, new(part.Params), ct));
            var joined = string.Join(", ", list);
            var p = line.Params.ToDictionary(kv => kv.Key, kv => kv.Value is string s ? Short(s) : kv.Value);
            p["list"] = joined;
            p["more"] = joined.Length == 0 ? "" : $" ({joined})";
            result.Add(await TextAsync(line.Code, p, ct));
        }
        return result;
    }

    /// <summary>A name of up to 150 characters would push the figures out.</summary>
    private static string Short(string name) => name.Length <= 40 ? name : name[..39] + "…";

    private async Task<string> TextAsync(string code, Dictionary<string, object?> p, CancellationToken ct) =>
        (await texts.GetAsync(code, Language, parameters: p, ct: ct)).Text;
}
