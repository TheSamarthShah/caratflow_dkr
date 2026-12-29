using CaratFlow.Api.Common.Constants;
using CaratFlow.Api.Ledger;
using CaratFlow.Api.Sales.Billing;

namespace CaratFlow.Api.Tests;

/// <summary>Which debts are paid, and how much of each in cash (D24): the table of cases, without a database.</summary>
public sealed class AccountSettlerTests
{
    private readonly List<EntryRow> _rows = [];
    private readonly List<NamedMoney> _named = [];

    private static DateOnly Dec(int day) => new(2026, 12, day);

    private long Add(string kind, decimal amount, int day, long? corrects = null, string? mode = null, decimal counterCash = 0, DateOnly? since = null)
    {
        var id = _rows.Count + 1;
        _rows.Add(new EntryRow
        {
            Id = id, Kind = kind, Amount = amount, BusinessDay = Dec(day), CorrectsId = corrects, Mode = mode, CounterCash = counterCash,
            OwedSince = since, ReceiptId = kind is EntryKinds.Receipt or EntryKinds.PaidBack ? id : null,
        });
        return id;
    }

    private long Bill(decimal rest, int day, decimal counterCash = 0) => Add(EntryKinds.Bill, rest, day, counterCash: counterCash);

    private long Receipt(decimal amount, int day, string mode = PaymentModes.Upi, params (long Bill, decimal Amount)[] named)
    {
        var id = Add(EntryKinds.Receipt, -amount, day, mode: mode);
        _named.AddRange(named.Select(n => new NamedMoney(id, n.Bill, n.Amount)));
        return id;
    }

    private void TakeBack(long id, int day) => Add(_rows[(int)id - 1].Kind == EntryKinds.Bill ? EntryKinds.BillVoid : _rows[(int)id - 1].Kind,
        -_rows[(int)id - 1].Amount, day, corrects: id, mode: _rows[(int)id - 1].Mode);

    private AccountState State()
    {
        var state = AccountSettler.Settle(_rows, _named);
        // Never credit and an open debt together, and the parts always make the balance.
        Assert.True(state.Balance >= 0 || !state.Open.Any());
        Assert.Equal(Math.Max(state.Balance, 0), state.Open.Sum(d => d.Due));
        return state;
    }

    private decimal Due(long id) => State().Debts.Single(d => d.Entry.Id == id).Due;
    private decimal Cash(long id) => State().Debts.Single(d => d.Entry.Id == id).Cash;

    [Fact]
    public void Money_on_account_pays_the_oldest_debt_first()
    {
        var a = Bill(30000m, 10);
        var b = Bill(50000m, 20);
        Receipt(45000m, 21);
        Assert.Equal((0m, 35000m, 35000m), (Due(a), Due(b), State().Balance));
    }

    /// <summary>A supplier's debts go by the day they must be paid by (D27), not by their age.</summary>
    [Fact]
    public void With_a_day_to_pay_by_the_earliest_day_is_paid_first()
    {
        var a = Bill(30000m, 10);
        var b = Bill(50000m, 20);
        (_rows[0].DueOn, _rows[1].DueOn) = (Dec(31), Dec(25));
        Receipt(60000m, 21);
        Assert.Equal((20000m, 0m), (Due(a), Due(b)));
        Assert.Equal([b, a], State().Debts.Select(d => d.Entry.Id));
    }

    [Fact]
    public void An_opening_balance_is_as_old_as_the_shop_says()
    {
        var bill = Bill(10000m, 1);
        var opening = Add(EntryKinds.Opening, 20000m, 5, since: new DateOnly(2026, 3, 1));
        Receipt(15000m, 6);
        Assert.Equal((5000m, 10000m), (Due(opening), Due(bill)));
        Assert.Equal(opening, State().Open.First().Entry.Id);
    }

    [Fact]
    public void Named_money_pays_that_bill_and_the_rest_the_oldest()
    {
        var a = Bill(30000m, 10);
        var b = Bill(50000m, 20);
        Receipt(45000m, 21, PaymentModes.Upi, (b, 40000m));
        Assert.Equal((25000m, 10000m), (Due(a), Due(b)));
    }

    [Fact]
    public void Money_for_a_bill_voided_later_pays_the_other_debts_and_then_is_credit()
    {
        var a = Bill(60000m, 10);
        Receipt(25000m, 11, PaymentModes.Upi, (a, 25000m));
        var b = Bill(30000m, 12);
        Assert.Equal((35000m, 30000m, 65000m), (Due(a), Due(b), State().Balance));
        TakeBack(a, 13);
        Assert.Equal((5000m, 5000m), (Due(b), State().Balance));
        TakeBack(b, 13);
        Assert.Equal(-25000m, State().Balance);
        Assert.Empty(State().Debts);
    }

    [Fact]
    public void A_corrected_receipt_leaves_no_trace_on_the_bills()
    {
        var a = Bill(30000m, 10);
        var receipt = Receipt(30000m, 11, PaymentModes.Cash, (a, 30000m));
        Assert.Equal((0m, 30000m), (Due(a), Cash(a)));
        TakeBack(receipt, 14);
        Assert.Equal((30000m, 0m), (Due(a), Cash(a)));
    }

    [Fact]
    public void A_new_bill_uses_credit_and_cash_credit_is_cash_of_that_bill()
    {
        Receipt(150000m, 14, PaymentModes.Cash);
        var bill = Bill(190000m, 17, counterCash: 60000m);
        Assert.Equal((40000m, 210000m), (Due(bill), Cash(bill)));
    }

    [Fact]
    public void Credit_paid_back_leaves_and_never_makes_room_for_more_cash()
    {
        Receipt(100000m, 1, PaymentModes.Cash);
        Receipt(100000m, 2);
        Add(EntryKinds.PaidBack, 100000m, 3, mode: PaymentModes.Cash);
        var bill = Bill(120000m, 4);
        // What did not come as cash went back first: the cash is still there and pays the bill.
        Assert.Equal((20000m, 100000m), (Due(bill), Cash(bill)));
    }

    [Fact]
    public void A_receipt_corrected_after_its_money_was_paid_back_is_a_debt_again()
    {
        var receipt = Receipt(25000m, 1);
        var back = Add(EntryKinds.PaidBack, 25000m, 2, mode: PaymentModes.Cash);
        Assert.Equal(0m, State().Balance);
        TakeBack(receipt, 3);
        Assert.Equal((25000m, 25000m), (State().Balance, Due(back)));
    }

    [Theory]
    [InlineData(0, 199999.99, false)]
    [InlineData(0, 200000, true)]
    [InlineData(150000, 200000, true)]
    [InlineData(250000, 250000, false)] // no more cash for it now: another bill's receipt is not refused for this one
    public void One_bill_stays_below_the_limit(decimal before, decimal after, bool refused) =>
        Assert.Equal(refused ? MessageCodes.CashBillLimitReached : null,
            CashLimitCheck.OneBill(before, after, "MAIN/2627/000001", new BillComplianceSettings())?.MessageCode);

    [Fact]
    public void The_cash_part_of_an_opening_advance_pays_first_and_counts_as_cash()
    {
        Add(EntryKinds.Opening, -50000m, 1, since: Dec(1));
        _rows[0].CashPart = 30000m;
        var a = Bill(20000m, 10);
        var b = Bill(40000m, 11);
        Assert.Equal((20000m, 10000m, 10000m), (Cash(a), Cash(b), Due(b)));
    }

    [Fact]
    public void Credit_is_as_old_as_the_row_that_began_it()
    {
        Assert.Null(AccountSettler.CreditSince(_rows));
        Receipt(1000m, 2);
        Receipt(1000m, 5);
        Assert.Equal(Dec(2), AccountSettler.CreditSince(_rows));
        Bill(2000m, 6);
        Assert.Null(AccountSettler.CreditSince(_rows)); // used up
        var wrong = Receipt(300m, 7);
        TakeBack(wrong, 8);
        Receipt(400m, 9);
        Assert.Equal(Dec(9), AccountSettler.CreditSince(_rows)); // the one taken back never counted
    }
}
