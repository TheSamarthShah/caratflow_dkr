namespace CaratFlow.Api.Ledger;

/// <summary>
/// THE one place that says which debts of a customer are paid, and how much of each was paid in cash (D24). Pure: the
/// database stores only what happened, never what is "still due".
/// <para>
/// It replays the account in the order it happened. Rows that were taken back (a void bill, a corrected receipt or opening)
/// are left out together with the row that took them back, as if neither had happened. Then:
/// a debt first uses the credit the customer has; money given for a named debt pays that one; all other money pays the
/// oldest debt first (owed since, then row); what is left is credit; credit paid back leaves the pool.
/// So there is never credit and an open debt at the same time.
/// </para>
/// </summary>
public static class AccountSettler
{
    /// <param name="rows">All rows of ONE customer.</param>
    /// <param name="named">What this customer's receipts were given for.</param>
    public static AccountState Settle(IReadOnlyCollection<EntryRow> rows, IReadOnlyCollection<NamedMoney> named)
    {
        var takenBack = rows.Where(r => r.CorrectsId is not null).Select(r => r.CorrectsId!.Value).ToHashSet();
        var namedBy = named.ToLookup(n => n.ReceiptId);
        var debts = new List<Debt>();
        var credit = new List<Money>(); // oldest first

        foreach (var row in rows.Where(r => r.CorrectsId is null && !takenBack.Contains(r.Id)).OrderBy(r => r.Id))
        {
            if (row.Amount > 0)
            {
                var debt = new Debt(row) { Due = row.Amount, Cash = row.CounterCash };
                debts.Add(debt);
                // Credit handed back: take what did NOT come as cash first, so paying back never makes room for more cash.
                var pool = row.Kind == EntryKinds.PaidBack ? credit.OrderBy(m => m.IsCash).ToList() : credit;
                foreach (var money in pool.ToList()) debt.Pay(money, money.Left);
                credit.RemoveAll(m => m.Left == 0);
                continue;
            }

            // The mode of an opening advance is not known, so it counts as no cash (D24, a question for the CA).
            var received = new Money(row.Kind == EntryKinds.Receipt && row.Mode == Sales.Billing.PaymentModes.Cash) { Left = -row.Amount };
            if (row.ReceiptId is { } receipt)
            {
                foreach (var part in namedBy[receipt])
                    debts.Find(d => d.Row.Id == part.EntryId)?.Pay(received, part.Amount); // a bill voided since: on account
            }
            foreach (var debt in debts.Where(d => d.Due > 0).OrderBy(d => d.Row.Since).ThenBy(d => d.Row.Id))
                debt.Pay(received, received.Left);
            if (received.Left > 0) credit.Add(received);
        }

        return new AccountState(rows.Sum(r => r.Amount),
            debts.OrderBy(d => d.Row.Since).ThenBy(d => d.Row.Id).Select(d => new DebtState(d.Row, d.Due, d.Cash)).ToList());
    }

    private sealed class Money(bool isCash)
    {
        public bool IsCash { get; } = isCash;
        public decimal Left { get; set; }
    }

    private sealed class Debt(EntryRow row)
    {
        public EntryRow Row { get; } = row;
        public decimal Due { get; set; }
        public decimal Cash { get; set; }

        public void Pay(Money money, decimal upTo)
        {
            var part = Math.Min(Due, Math.Min(money.Left, upTo));
            Due -= part;
            money.Left -= part;
            if (money.IsCash) Cash += part;
        }
    }
}
