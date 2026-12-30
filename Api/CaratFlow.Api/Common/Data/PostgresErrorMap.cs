using CaratFlow.Api.Common.Constants;
using CaratFlow.Api.Common.Exceptions;
using Npgsql;

namespace CaratFlow.Api.Common.Data;

/// <summary>
/// Custom SQLSTATEs raised by our own triggers (class <c>CF</c>), mapped to message codes.
/// A fixed table rather than trusting the exception text: only codes listed here ever reach the client.
/// </summary>
public static class PostgresErrorMap
{
    public const string DocumentPosted = "CFP01";
    public const string VoidReasonRequired = "CFP02";
    public const string VoidOwnerOnly = "CFP03";
    /// <summary>Add-only table (core.daily_rates): UPDATE, DELETE or TRUNCATE refused (migration 107).</summary>
    public const string AddOnly = "CFA01";
    /// <summary>audit.row_change: UPDATE, DELETE or TRUNCATE refused (migration 109, D15).</summary>
    public const string HistoryAppendOnly = "CFH01";
    /// <summary>TRUNCATE on a table with change history refused (migration 109, D15).</summary>
    public const string HistoryTruncateRefused = "CFH02";

    /// <summary>A SOLD / REMOVED tag (or its stones / HUIDs) changed, or a tag deleted (migration 110).</summary>
    public const string TagNotEditable = "CFS01";
    /// <summary>inventory.stock_movement: UPDATE, DELETE or TRUNCATE refused (migration 110).</summary>
    public const string StockMovementAppendOnly = "CFS02";
    /// <summary>Touch or metal of a purity a tag uses (migration 110).</summary>
    public const string PurityInUse = "CFS03";
    /// <summary>Metal of a category a tag uses (migration 110).</summary>
    public const string CategoryInUse = "CFS04";
    /// <summary>tag.stone_wt is not the sum of its stone lines (deferred, raised at COMMIT; migration 110).</summary>
    public const string TagStoneTotalMismatch = "CFS05";

    /// <summary>An ended stock count changed, or any count deleted (migration 119).</summary>
    public const string StockCountFinal = "CFS06";
    /// <summary>A scan into a count that is not OPEN (migration 119).</summary>
    public const string StockCountNotOpen = "CFS07";
    /// <summary>A stock count's scans, start list or result: UPDATE, DELETE or TRUNCATE refused (migration 119).</summary>
    public const string StockCountAppendOnly = "CFS08";
    /// <summary>Start list or result rows outside the transaction that starts or ends the count (migration 119).</summary>
    public const string StockCountRowsLate = "CFS09";

    /// <summary>Posted invoice header totals differ from its lines / old gold / payments (deferred, at COMMIT; migration 112).</summary>
    public const string InvoiceTotalsMismatch = "CFV01";
    /// <summary>Posted invoice with no line, overpaid, or unpaid with no party (deferred; migration 112).</summary>
    public const string InvoiceIncomplete = "CFV02";
    /// <summary>A posted line's tag was not claimed by this invoice with these weights (deferred; migration 112).</summary>
    public const string InvoiceTagNotClaimed = "CFV03";
    /// <summary>sales.invoice_print: UPDATE, DELETE or TRUNCATE refused (migration 115).</summary>
    public const string InvoicePrintAppendOnly = "CFV04";
    /// <summary>A void by a role the document's guard argument does not list (migration 116: sales.invoice).</summary>
    public const string VoidRoleNotAllowed = "CFP04";
    /// <summary>sales.invoice_refund: UPDATE, DELETE or TRUNCATE refused (migration 116).</summary>
    public const string InvoiceRefundAppendOnly = "CFV05";
    /// <summary>A refund row outside the transaction that voids its bill (migration 116).</summary>
    public const string InvoiceRefundNotInVoid = "CFV06";
    /// <summary>A VOID bill whose refunds, returned pieces or old-gold answer are incomplete (deferred, at COMMIT; migration 116).</summary>
    public const string InvoiceVoidIncomplete = "CFV07";
    /// <summary>sales.estimate and its rows: UPDATE, DELETE or TRUNCATE refused (migration 118).</summary>
    public const string EstimateAppendOnly = "CFV08";
    /// <summary>A line or old gold row outside the transaction that creates its estimate (migration 118).</summary>
    public const string EstimateAlreadySaved = "CFV09";
    /// <summary>An estimate with no line, or whose totals differ from its rows (deferred, at COMMIT; migration 118).</summary>
    public const string EstimateIncomplete = "CFV10";

    /// <summary>cash.movement, count, closing: UPDATE, DELETE or TRUNCATE refused (migration 120).</summary>
    public const string CashAppendOnly = "CFC01";
    /// <summary>A correction that is not the opposite of an uncorrected entry (migration 120).</summary>
    public const string CashCorrectionInvalid = "CFC02";
    /// <summary>A cash row by an inactive user, or a bank / owner entry by a role other than OWNER, ADMIN, MANAGER (migration 120).</summary>
    public const string CashRoleNotAllowed = "CFC03";
    /// <summary>Money taken out at a closing outside its transaction, or not adding up at COMMIT (migration 120).</summary>
    public const string CashClosingRowsLate = "CFC04";
    /// <summary>An OPENING entry after the branch's first closing (migration 120).</summary>
    public const string CashOpeningAfterClosing = "CFC05";
    /// <summary>A count for a day on or before the last closing, or built on an older closing (migration 120).</summary>
    public const string CashDayClosed = "CFC06";
    /// <summary>A closing with a count that is not the latest of its day (migration 120).</summary>
    public const string CashCountNotLatest = "CFC07";
    /// <summary>A closing whose difference is above cash_difference_limit, without a reason (migration 120).</summary>
    public const string CashReasonRequired = "CFC08";

    /// <summary>A stored day summary (or its start day, items, message log): UPDATE, DELETE or TRUNCATE refused (migration 123, D23).</summary>
    public const string SummaryAppendOnly = "CFD01";
    /// <summary>A summary for another day than the next one (migration 123).</summary>
    public const string SummaryDayOrder = "CFD02";
    /// <summary>Items outside the transaction that writes their summary (migration 123).</summary>
    public const string SummaryItemsLate = "CFD03";
    /// <summary>A summary's message: text changed, an ended one changed, or any deleted (migration 123).</summary>
    public const string SummaryMessageFinal = "CFD04";
    /// <summary>Summary settings by anyone but an active OWNER (migration 123).</summary>
    public const string SummarySettingsOwnerOnly = "CFD05";
    /// <summary>Sending without a valid Indian mobile number (migration 123). The number is never in the message.</summary>
    public const string SummaryPhoneInvalid = "CFD06";
    /// <summary>A system actor in core.users changed, activated or deleted (migration 123).</summary>
    public const string SystemUserFixed = "CFD07";

    /// <summary>inventory.tag_label_print: UPDATE, DELETE or TRUNCATE refused (migration 126, D26).</summary>
    public const string LabelPrintAppendOnly = "CFS10";
    /// <summary>inventory.stock_import: UPDATE, DELETE or TRUNCATE refused (migration 125, D25).</summary>
    public const string StockImportAppendOnly = "CFS11";
    /// <summary>An import whose ENTRY movements are not exactly its pieces (deferred, at COMMIT; migration 125).</summary>
    public const string StockImportIncomplete = "CFS12";
    /// <summary>ledger.account_entry, receipt, receipt_bill: UPDATE, DELETE or TRUNCATE refused (migration 124, D24).</summary>
    public const string AccountAppendOnly = "CFL01";
    /// <summary>An account row or receipt by a role that may not write it (migration 124).</summary>
    public const string AccountRoleNotAllowed = "CFL02";
    /// <summary>A correction that is not the opposite of an uncorrected row (migration 124).</summary>
    public const string AccountCorrectionInvalid = "CFL03";
    /// <summary>A second valid opening balance for one customer (migration 124).</summary>
    public const string OpeningExists = "CFL04";
    /// <summary>A receipt without its account row, or one that differs or names something else (partly at COMMIT; migration 124).</summary>
    public const string AccountReceiptMismatch = "CFL05";
    /// <summary>Above the customer's limit, or more paid back than their credit (migration 124; the services check first).</summary>
    public const string AccountMoved = "CFL06";

    /// <summary>A packet, weighing, reason or move of the old gold book changed or deleted (migration 130, D22).</summary>
    public const string OldGoldAppendOnly = "CFG01";
    /// <summary>A weighing or its reason by a role that may not (migration 130, D22).</summary>
    public const string OldGoldRoleNotAllowed = "CFG02";
    /// <summary>A packet weighed by the one who took it; only the OWNER may (migration 130, D22).</summary>
    public const string OldGoldOwnPacket = "CFG03";
    /// <summary>A weighing of a packet that went back to the customer (migration 130, D22).</summary>
    public const string OldGoldReturned = "CFG04";
    /// <summary>A void of a bill whose packet is missing: there is nothing to give back (migration 130, D22).</summary>
    public const string OldGoldVoidMissing = "CFG05";
    /// <summary>A void by a cashier of a bill whose packet is in the safe (migration 130, D22).</summary>
    public const string OldGoldVoidSafe = "CFG06";
    /// <summary>A cashier weighing a packet that is in the safe already: somebody was first (migration 130, D22).</summary>
    public const string OldGoldInSafe = "CFG07";
    /// <summary>A weighing of a packet that was sent out, melted, sold or used (migration 131, D22).</summary>
    public const string OldGoldGone = "CFG08";
    /// <summary>A void of a bill whose packet is no longer in the shop (migration 131, D22).</summary>
    public const string OldGoldVoidGone = "CFG09";
    /// <summary>Sending or using a packet that is not in the safe (migration 131, D22).</summary>
    public const string OldGoldNotInSafe = "CFG10";
    /// <summary>A batch without packets, with two metals, another branch's packet, or a packet added later (migration 131, D22).</summary>
    public const string OldGoldBatchInvalid = "CFG11";
    /// <summary>A second result for one batch (migration 131, D22).</summary>
    public const string OldGoldBatchDone = "CFG12";
    /// <summary>UPDATE, DELETE or TRUNCATE of a purchase table (migration 132, D27).</summary>
    public const string PurchaseAppendOnly = "CFB01";
    /// <summary>Purchases by a role other than OWNER, ADMIN, MANAGER (migration 132, D27).</summary>
    public const string PurchaseRoleNotAllowed = "CFB02";
    /// <summary>A bill without lines, lines that do not add up, a line added later, no supplier of this branch (migration 132, D27).</summary>
    public const string PurchaseBillInvalid = "CFB03";
    /// <summary>More pieces or weight tagged than the line has (migration 132, D27).</summary>
    public const string PurchaseLineFull = "CFB04";
    /// <summary>Tagging from or closing a line that is closed, cancelled or complete (migration 132, D27).</summary>
    public const string PurchaseLineClosed = "CFB05";
    /// <summary>A cancel of a bill from which a piece was tagged (migration 132, D27).</summary>
    public const string PurchaseHasTags = "CFB06";
    /// <summary>A tag that differs from its line, or a changed link (migration 132, D27).</summary>
    public const string PurchaseTagMismatch = "CFB07";
    /// <summary>The supplier's bill number is stored for that financial year (migration 132, D27).</summary>
    public const string PurchaseBillExists = "CFB08";
    /// <summary>A payment to no supplier of this branch, a correction that fits no payment, a part that is no debt (migration 134, D27).</summary>
    public const string SupplierPaymentInvalid = "CFB09";
    /// <summary>A second valid opening balance for one supplier (migration 134, D27).</summary>
    public const string SupplierOpeningExists = "CFB10";
    /// <summary>The account of a supplier who is not active (migration 134, D27).</summary>
    public const string SupplierInactive = "CFB11";
    /// <summary>A payment or opening balance taken back a second time (migration 134, D27).</summary>
    public const string SupplierAlreadyCorrected = "CFB12";
    /// <summary>A return of a piece that is not in stock here or not from this supplier, a late line, sums that differ (migration 135, D27).</summary>
    public const string SupplierReturnInvalid = "CFB13";
    /// <summary>More untagged pieces sent back or claimed than the bill line has left (migration 135, D27).</summary>
    public const string SupplierReturnNoPieces = "CFB14";
    /// <summary>More than a piece's share of its bill, or less without a reason (migration 135, D27).</summary>
    public const string SupplierShareChanged = "CFB15";
    /// <summary>A weight that differs, or pieces that never came, without a reason (migration 135, D27).</summary>
    public const string SupplierReturnReason = "CFB16";
    /// <summary>A second valid credit note, or a return taken back while its note stands (migration 135, D27).</summary>
    public const string CreditNoteExists = "CFB17";
    /// <summary>More money back than the advance the supplier holds (migration 135, D27).</summary>
    public const string MoneyBackTooMuch = "CFB18";

    public static AppException? ToAppException(PostgresException ex) => ex.SqlState switch
    {
        LabelPrintAppendOnly => new AppException(MessageCodes.LabelPrintAppendOnly, StatusCodes.Status409Conflict, innerException: ex),
        SummaryAppendOnly or SummaryDayOrder or SummaryItemsLate or SummaryMessageFinal =>
            new AppException(MessageCodes.SummaryFinal, StatusCodes.Status409Conflict, innerException: ex),
        SummarySettingsOwnerOnly => new AppException(MessageCodes.SummarySettingsOwnerOnly, StatusCodes.Status403Forbidden, innerException: ex),
        SummaryPhoneInvalid => new AppException(MessageCodes.SummaryPhoneInvalid, StatusCodes.Status422UnprocessableEntity, field: "phone", innerException: ex),
        SystemUserFixed => new AppException(MessageCodes.UserSystemFixed, StatusCodes.Status409Conflict, innerException: ex),
        CashAppendOnly => new AppException(MessageCodes.CashAppendOnly, StatusCodes.Status409Conflict, innerException: ex),
        CashCorrectionInvalid => new AppException(MessageCodes.CashCorrectionInvalid, StatusCodes.Status422UnprocessableEntity, field: "correctsId", innerException: ex),
        CashRoleNotAllowed => new AppException(MessageCodes.CashRoleNotAllowed, StatusCodes.Status403Forbidden, innerException: ex),
        CashClosingRowsLate => new AppException(MessageCodes.CashClosingRowsLate, StatusCodes.Status409Conflict, innerException: ex),
        CashOpeningAfterClosing => new AppException(MessageCodes.CashOpeningAfterClosing, StatusCodes.Status422UnprocessableEntity, field: "kind", innerException: ex),
        CashDayClosed => new AppException(MessageCodes.CashDayClosed, StatusCodes.Status409Conflict, innerException: ex),
        CashCountNotLatest => new AppException(MessageCodes.CashCountNotLatest, StatusCodes.Status409Conflict, innerException: ex),
        CashReasonRequired => new AppException(MessageCodes.CashReasonRequired, StatusCodes.Status422UnprocessableEntity, field: "reason", innerException: ex),
        TagNotEditable => new AppException(MessageCodes.TagNotEditable, StatusCodes.Status409Conflict, innerException: ex),
        StockMovementAppendOnly => new AppException(MessageCodes.StockMovementAppendOnly, StatusCodes.Status409Conflict, innerException: ex),
        PurityInUse => new AppException(MessageCodes.PurityInUse, StatusCodes.Status409Conflict, field: "touchPercent", innerException: ex),
        CategoryInUse => new AppException(MessageCodes.CategoryInUse, StatusCodes.Status409Conflict, field: "metalType", innerException: ex),
        TagStoneTotalMismatch => new AppException(MessageCodes.TagStoneTotalMismatch, StatusCodes.Status422UnprocessableEntity, field: "stoneWt", innerException: ex),
        StockCountFinal => new AppException(MessageCodes.StockCountFinal, StatusCodes.Status409Conflict, innerException: ex),
        StockCountNotOpen => new AppException(MessageCodes.StockCountNotOpen, StatusCodes.Status409Conflict, innerException: ex),
        StockCountAppendOnly or StockCountRowsLate => new AppException(MessageCodes.StockCountAppendOnly, StatusCodes.Status409Conflict, innerException: ex),
        InvoiceTotalsMismatch => new AppException(MessageCodes.InvoiceTotalsMismatch, StatusCodes.Status422UnprocessableEntity, innerException: ex),
        InvoiceIncomplete => new AppException(MessageCodes.InvoiceIncomplete, StatusCodes.Status422UnprocessableEntity, innerException: ex),
        InvoiceTagNotClaimed => new AppException(MessageCodes.InvoiceTagNotClaimed, StatusCodes.Status409Conflict, innerException: ex),
        InvoicePrintAppendOnly => new AppException(MessageCodes.InvoicePrintAppendOnly, StatusCodes.Status409Conflict, innerException: ex),
        InvoiceRefundAppendOnly => new AppException(MessageCodes.InvoiceRefundAppendOnly, StatusCodes.Status409Conflict, innerException: ex),
        InvoiceRefundNotInVoid => new AppException(MessageCodes.InvoiceRefundNotInVoid, StatusCodes.Status409Conflict, innerException: ex),
        InvoiceVoidIncomplete => new AppException(MessageCodes.InvoiceVoidIncomplete, StatusCodes.Status422UnprocessableEntity, innerException: ex),
        EstimateAppendOnly => new AppException(MessageCodes.EstimateAppendOnly, StatusCodes.Status409Conflict, innerException: ex),
        EstimateAlreadySaved => new AppException(MessageCodes.EstimateAlreadySaved, StatusCodes.Status409Conflict, innerException: ex),
        EstimateIncomplete => new AppException(MessageCodes.EstimateIncomplete, StatusCodes.Status422UnprocessableEntity, innerException: ex),
        VoidRoleNotAllowed => new AppException(MessageCodes.VoidRoleNotAllowed, StatusCodes.Status403Forbidden, innerException: ex),
        HistoryAppendOnly => new AppException(MessageCodes.HistoryAppendOnly, StatusCodes.Status409Conflict, innerException: ex),
        HistoryTruncateRefused => new AppException(MessageCodes.HistoryTruncateRefused, StatusCodes.Status409Conflict, innerException: ex),
        DocumentPosted => new AppException(MessageCodes.DocumentPosted, StatusCodes.Status409Conflict, innerException: ex),
        VoidReasonRequired => new AppException(MessageCodes.VoidReasonRequired, StatusCodes.Status422UnprocessableEntity, field: "reason", innerException: ex),
        VoidOwnerOnly => new AppException(MessageCodes.VoidOwnerOnly, StatusCodes.Status403Forbidden, innerException: ex),
        AddOnly => new AppException(MessageCodes.RateAddOnly, StatusCodes.Status409Conflict, innerException: ex),
        StockImportAppendOnly => new AppException(MessageCodes.StockImportAppendOnly, StatusCodes.Status409Conflict, innerException: ex),
        StockImportIncomplete => new AppException(MessageCodes.StockImportIncomplete, StatusCodes.Status409Conflict, innerException: ex),
        AccountAppendOnly => new AppException(MessageCodes.AccountAppendOnly, StatusCodes.Status409Conflict, innerException: ex),
        AccountRoleNotAllowed => new AppException(MessageCodes.AccountRoleNotAllowed, StatusCodes.Status403Forbidden, innerException: ex),
        AccountCorrectionInvalid => new AppException(MessageCodes.AccountCorrectionInvalid, StatusCodes.Status422UnprocessableEntity, innerException: ex),
        OpeningExists => new AppException(MessageCodes.OpeningExists, StatusCodes.Status409Conflict, innerException: ex),
        AccountReceiptMismatch => new AppException(MessageCodes.AccountReceiptMismatch, StatusCodes.Status409Conflict, innerException: ex),
        AccountMoved => new AppException(MessageCodes.AccountMoved, StatusCodes.Status409Conflict, innerException: ex),
        OldGoldAppendOnly => new AppException(MessageCodes.OldGoldAppendOnly, StatusCodes.Status409Conflict, innerException: ex),
        OldGoldRoleNotAllowed => new AppException(MessageCodes.OldGoldRoleNotAllowed, StatusCodes.Status403Forbidden, innerException: ex),
        OldGoldOwnPacket => new AppException(MessageCodes.OldGoldOwnPacket, StatusCodes.Status403Forbidden, innerException: ex),
        OldGoldReturned => new AppException(MessageCodes.OldGoldReturned, StatusCodes.Status409Conflict, innerException: ex),
        OldGoldVoidMissing => new AppException(MessageCodes.OldGoldVoidMissing, StatusCodes.Status409Conflict, innerException: ex),
        OldGoldVoidSafe => new AppException(MessageCodes.OldGoldVoidSafe, StatusCodes.Status403Forbidden, innerException: ex),
        OldGoldInSafe => new AppException(MessageCodes.OldGoldInSafe, StatusCodes.Status409Conflict, innerException: ex),
        OldGoldGone => new AppException(MessageCodes.OldGoldGone, StatusCodes.Status409Conflict, innerException: ex),
        OldGoldVoidGone => new AppException(MessageCodes.OldGoldVoidGone, StatusCodes.Status409Conflict, innerException: ex),
        OldGoldNotInSafe => new AppException(MessageCodes.OldGoldNotInSafe, StatusCodes.Status409Conflict, innerException: ex),
        OldGoldBatchInvalid => new AppException(MessageCodes.OldGoldBatchInvalid, StatusCodes.Status409Conflict, innerException: ex),
        OldGoldBatchDone => new AppException(MessageCodes.OldGoldBatchDone, StatusCodes.Status409Conflict, innerException: ex),
        PurchaseAppendOnly => new AppException(MessageCodes.PurchaseAppendOnly, StatusCodes.Status409Conflict, innerException: ex),
        PurchaseRoleNotAllowed => new AppException(MessageCodes.PurchaseRoleNotAllowed, StatusCodes.Status403Forbidden, innerException: ex),
        PurchaseBillInvalid => new AppException(MessageCodes.PurchaseBillInvalid, StatusCodes.Status409Conflict, innerException: ex),
        PurchaseLineFull => new AppException(MessageCodes.PurchaseLineFull, StatusCodes.Status409Conflict, innerException: ex),
        PurchaseLineClosed => new AppException(MessageCodes.PurchaseLineClosed, StatusCodes.Status409Conflict, innerException: ex),
        PurchaseHasTags => new AppException(MessageCodes.PurchaseHasTags, StatusCodes.Status409Conflict, innerException: ex),
        PurchaseTagMismatch => new AppException(MessageCodes.PurchaseTagMismatch, StatusCodes.Status409Conflict, innerException: ex),
        PurchaseBillExists => new AppException(MessageCodes.PurchaseBillExists, StatusCodes.Status409Conflict, innerException: ex),
        SupplierPaymentInvalid => new AppException(MessageCodes.SupplierPaymentInvalid, StatusCodes.Status409Conflict, innerException: ex),
        SupplierOpeningExists => new AppException(MessageCodes.SupplierOpeningExists, StatusCodes.Status409Conflict, innerException: ex),
        SupplierInactive => new AppException(MessageCodes.SupplierInactive, StatusCodes.Status409Conflict, innerException: ex),
        SupplierAlreadyCorrected => new AppException(MessageCodes.SupplierAlreadyCorrected, StatusCodes.Status409Conflict, innerException: ex),
        SupplierReturnInvalid => new AppException(MessageCodes.SupplierReturnInvalid, StatusCodes.Status409Conflict, innerException: ex),
        SupplierReturnNoPieces => new AppException(MessageCodes.SupplierReturnNoPieces, StatusCodes.Status409Conflict, innerException: ex),
        SupplierShareChanged => new AppException(MessageCodes.SupplierShareChanged, StatusCodes.Status409Conflict, innerException: ex),
        SupplierReturnReason => new AppException(MessageCodes.SupplierReturnReason, StatusCodes.Status409Conflict, innerException: ex),
        CreditNoteExists => new AppException(MessageCodes.CreditNoteExists, StatusCodes.Status409Conflict, innerException: ex),
        MoneyBackTooMuch => new AppException(MessageCodes.MoneyBackTooMuch, StatusCodes.Status409Conflict, innerException: ex),
        _ => null,
    };
}
