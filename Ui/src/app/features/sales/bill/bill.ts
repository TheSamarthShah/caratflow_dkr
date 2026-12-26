import { NgTemplateOutlet } from '@angular/common';
import { typeLatin } from '../../../shared/latin-keys';
import {
  afterNextRender, Component, computed, DestroyRef, effect, ElementRef, inject, Injector, input, signal, untracked, viewChild,
} from '@angular/core';
import { MatDialog } from '@angular/material/dialog';
import { MatIcon } from '@angular/material/icon';
import { Router } from '@angular/router';
import { keyHints, ScreenActionRegistry } from '@cf/ui/actions';
import {
  CF_KEYMAP, cellKey, CfPart, CfScreenError, CfScreenParts, CfScreenTemplate, Decimal, FieldMessage, formatNumber, Mode, RowKey, toDateOnly,
} from '@cf/ui/core';
import { formatDateOnly } from '@cf/ui/editors';
import { CfBanner, CfErrorItem, CfErrorSummary } from '@cf/ui/feedback';
import { CfForm } from '@cf/ui/form';
import { CfGrid } from '@cf/ui/grid';
import { CfStatusBar } from '@cf/ui/shell';
import { CfConfirm } from '@cf/ui/templates';
import { firstValueFrom } from 'rxjs';
import { Permission } from '../../../core/auth/permissions';
import { SessionService } from '../../../core/auth/session.service';
import { ApiMessage } from '../../../core/models/api.model';
import { AccountBrief, UdhaarApi } from '../../udhaar/udhaar-api';
import { MessageService } from '../../../core/services/message.service';
import { PageTitle } from '../../../core/services/page-title';
import { MsgPipe } from '../../../shared/pipes/msg.pipe';
import { HeldBills, HeldBillsData } from '../held-bills/held-bills';
import { newUuid } from '../../../core/data/uuid';
import { ApiFailure, failureOf, SalesApi, serverErrorText } from '../sales-api';
import { BillPrintService } from '../bill-print/bill-print.service';
import { PaperSize } from '../bill-print/print-model';
import {
  BillContent, billContent, BillOnAccount, contentOf, InvoiceDto, InvoiceRequest, InvoiceResponse, isWhatWeSent, num, priceInput, routeBillMessages, Row, RowIndex,
  samePrice, ScannedTag, VoidRequest,
} from './bill-model';
import { BillPricer } from './bill-pricer';
import { EstimateForBill, estimateRequest, EstimateRequest, fromEstimateTexts } from '../estimate/estimate-model';
import { BILL_CASH, BILL_CUSTOMER, BILL_CUSTOMER_LAYOUT, BILL_LINES, BILL_OLD_GOLD, BILL_PAYMENTS } from './bill.entity';
import { ScanQueue, ScanResult } from './scan-queue';
import { VoidPanel } from './void-panel/void-panel';

type Part = 'scan' | 'customer' | 'lines' | 'oldGold' | 'payments';
type SummaryError = CfScreenError & CfErrorItem;
type CellErrors = ReadonlyMap<string, FieldMessage>;

/**
 * A save whose answer never came, for a draft that already exists: what we sent, to compare with what is stored.
 * `forPost`: it was the save of an F9, so after Try again the cashier is told to press F9 (the confirm panel is gone).
 */
interface SentSave { id: number; rowVersion: number; content: BillContent; forPost: boolean }
/** The save of a NEW bill, sent again as it was: the same body, so the same save key. */
interface NewSave { body: InvoiceRequest; content: BillContent; index: RowIndex; forPost: boolean }

/** A write we don't know the result of. The bill stays locked until it is known. */
type Unknown = { kind: 'saveNew'; sent: NewSave } | { kind: 'saveCheck'; sent: SentSave } | { kind: 'post'; id: number; rowVersion: number }
  | { kind: 'void'; id: number; body: VoidRequest } | { kind: 'estimate'; sent: EstimateRequest; paid: string | null };

/** The result of tryAgain(): an answer, or the last failure (`refused`: a real refusal, not "no answer"). Null: the bill was left. */
type Tried<T> = { value: T } | { failure: ApiFailure; refused: boolean } | null;

/**
 * Keys of this screen only; the rest comes from CF_KEYMAP. Only Ctrl+P belongs to the browser, on purpose: on this
 * screen it prints the bill (or says why not), never the screen. F4 (void) belongs to no browser on its own: F3 finds,
 * F5 reloads, F7 is caret browsing, Alt+V opens Firefox's View menu. Alt+Q (quote), Alt+O and Alt+U (udhaar) belong to
 * no browser either.
 */
export const BILL_KEYS = {
  fillDue: 'F8', held: 'Alt+L', retry: 'Alt+R', acceptPrice: 'Alt+A', removeUnavailable: 'Alt+X', postedBills: 'Alt+P', print: 'Ctrl+P',
  void: 'F4', estimate: 'Alt+Q', estimates: 'Alt+O', udhaar: 'Alt+U',
};

const NO_ERRORS: CellErrors = new Map();
/** Buttons whose own action takes the text typed in the scan box: leaving the box for one of them must not add it too. */
const SCAN_TAKERS = '[data-cf-action="addTag"], [data-cf-action="post"], [data-cf-action="hold"], [data-cf-action="fillDue"], '
  + '[data-cf-action="saveEstimate"]';
/** The keys that first add a tag typed in the scan box (B3e). */
type TypedAction = 'post' | 'hold' | 'fillDue' | 'estimate';
const LINE_VALUES = ['purityCode', 'grossWt', 'stoneWt', 'netWt', 'ratePerGram', 'makingAmount', 'stoneAmount', 'lineTotal'];
const GOLD_VALUES = ['netWt', 'fineWt', 'ratePerGram', 'amount'];

/**
 * The billing counter: scan, customer, old gold, payment, post. A hand-built screen TEMPLATE (D8, docs §6a).
 *
 * Every price comes from the server (BillPricer). The browser does two exact subtractions, one addition and no rounding:
 * still due = net payable − paid, change = cash received − cash on the bill, and with the rest on udhaar (D24) what the
 * customer owes after this bill = what they owe + still due. The server checks the limit itself when it posts.
 *
 * Writes that may have happened are never guessed at: see save(), checkSave() and send().
 */
@Component({
  selector: 'app-bill',
  imports: [CfForm, CfGrid, CfErrorSummary, CfBanner, CfStatusBar, MatIcon, MsgPipe, NgTemplateOutlet, VoidPanel],
  templateUrl: './bill.html',
  styleUrl: './bill.scss',
  host: { '(window:beforeunload)': 'onBeforeUnload($event)' },
})
export class Bill implements CfScreenTemplate {
  /** Route parameter: 'new' or a bill id. */
  readonly id = input.required<string>();
  /** Query parameter: `bill/new?estimate=42` starts from that estimate (D19). Bound by withComponentInputBinding. */
  readonly estimate = input<string>();

  private readonly api = inject(SalesApi);
  private readonly accounts = inject(UdhaarApi);
  private readonly printer = inject(BillPrintService);
  private readonly messages = inject(MessageService);
  private readonly pageTitle = inject(PageTitle);
  private readonly router = inject(Router);
  private readonly injector = inject(Injector);
  private readonly confirm = inject(CfConfirm);
  private readonly dialog = inject(MatDialog);
  private readonly document = inject<ElementRef<HTMLElement>>(ElementRef).nativeElement.ownerDocument;
  readonly registry = inject(ScreenActionRegistry);
  readonly keys = inject(CF_KEYMAP);
  readonly billKeys = BILL_KEYS;
  private readonly session = inject(SessionService);
  readonly canBill = this.session.can(Permission.salesBill);
  /** May void a POSTED bill: the Void button and F4 exist only then. */
  readonly canVoid = this.session.can(Permission.salesVoid);
  /** May leave the rest of a bill on the customer's account (D24). */
  readonly canGive = this.canBill && this.session.can(Permission.udhaarGive);
  private readonly canSeeAccount = this.session.can(Permission.udhaarView);
  /** Confirming a post takes a second F9: Ctrl+Enter is left out, because a scanner sends Enter. */
  readonly confirmKeys = this.keys.run.filter((k) => !/enter/i.test(k));

  /** F-keys first: the first shortcut is the one shown on the button and in the status bar. */
  private readonly holdKeys = fKeysFirst(this.keys.save);
  readonly holdKey = this.holdKeys[0];
  readonly fillDueKey = BILL_KEYS.fillDue;
  private readonly postKey = fKeysFirst(this.keys.run)[0];

  readonly customerDef = BILL_CUSTOMER;
  readonly customerLayout = BILL_CUSTOMER_LAYOUT;
  readonly lineDef = BILL_LINES;
  readonly goldDef = BILL_OLD_GOLD;
  readonly paymentDef = BILL_PAYMENTS;
  readonly cashDef = BILL_CASH;

  readonly customer = viewChild.required<CfForm>('customer');
  readonly lines = viewChild.required<CfGrid>('lines');
  readonly gold = viewChild.required<CfGrid>('gold');
  readonly payments = viewChild.required<CfGrid>('payments');
  private readonly cash = viewChild<CfForm>('cash');
  private readonly work = viewChild.required<ElementRef<HTMLElement>>('work');
  private readonly scanInput = viewChild<ElementRef<HTMLInputElement>>('scan');
  /**
   * A scan with a Hindi or Gujarati keyboard on still types Latin tag numbers (shared/latin-keys.ts). Returns nothing on
   * purpose: Angular calls preventDefault() when a template listener returns false, and F9 would never reach the registry.
   */
  protected onScanKey(event: KeyboardEvent, box: HTMLInputElement): void {
    typeLatin(event, box);
  }
  private readonly promptPanel = viewChild<ElementRef<HTMLElement>>('promptPanel');
  private readonly postedPanel = viewChild<ElementRef<HTMLElement>>('postedPanel');
  private readonly postButton = viewChild<ElementRef<HTMLButtonElement>>('postButton');
  private readonly voidPanel = viewChild<VoidPanel>('voidPanel');

  /** F6 order. Empty lines and closed old gold are skipped; Alt+4 opens old gold. */
  readonly parts = new CfScreenParts<Part>({
    scan: () => this.scanPart,
    customer: this.customer,
    lines: () => this.linesPart,
    oldGold: () => this.goldPart,
    payments: this.payments,
  });
  readonly current = signal<Part | null>(null);

  // ---- the bill on the screen (loaded together in load())
  readonly mode = signal<Mode>('Detail');
  readonly billId = signal<number | null>(null);
  private readonly rowVersion = signal<number | null>(null);
  /** The bill as stored: what a posted bill and a user without sales.bill see. */
  readonly stored = signal<InvoiceDto | null>(null);
  readonly customerInitial = signal<Row>({});
  readonly customerValue = signal<Row>({});
  readonly lineRows = signal<readonly Row[]>([]);
  readonly goldRows = signal<readonly Row[]>([]);
  readonly paymentRows = signal<readonly Row[]>([]);
  readonly cashInitial = signal<Row>({});
  readonly cashValue = signal<Row>({});
  readonly goldOpen = signal(false);

  // ---- rest on udhaar (D24)
  /** What is not paid goes on the customer's account. Belongs to ONE customer: picking another one switches it off. */
  readonly udhaar = signal(false);
  private udhaarParty: number | null = null;
  /** What the picked customer owes, their limit, and other records with their phone. Null: not asked, or no answer (yet). */
  readonly account = signal<AccountBrief | null>(null);
  /** The account could not be read. Only shown: the server checks the limit when it posts. */
  readonly accountFailed = signal(false);
  private accountRequest = 0;
  /** The bill to void has a rest on udhaar: what becomes of the account. 'unknown': it could not be read. */
  readonly voidAccount = signal<BillOnAccount | 'unknown' | null>(null);

  // ---- printing (D18 "Printing")
  readonly papers: readonly PaperSize[] = ['A4', 'A5'];
  readonly paperSize = signal<PaperSize>(this.printer.size());
  /** From Ctrl+P until the print dialog has closed: one print at a time. */
  readonly printing = signal(false);
  /** Content as last saved (or empty): anything else is unsaved work. */
  private readonly savedKey = signal('');
  /**
   * The key every save of this NEW bill carries, made when the blank bill is shown; null once the bill has an id. A
   * repeated save with the same key gets the bill the server already stored (`alreadySaved`), never a second one.
   */
  private saveKey: string | null = null;
  /** The estimate THIS bill is made from (D19). load() drops it, so it never reaches another bill. */
  readonly fromEstimate = signal<EstimateForBill | null>(null);
  /** Raised for every bill shown, and on leaving: an answer meant for the previous bill is dropped. */
  private shown = 0;
  /** The work that set `busy`: work left behind on the previous bill must not unlock this one. */
  private busyWork: object | null = null;

  // ---- state
  readonly ready = signal(false);
  readonly busy = signal<'opening' | 'saving' | 'posting' | 'voiding' | 'estimating' | null>(null);
  readonly unknown = signal<Unknown | null>(null);
  /** The server's own words for that write, with the trace id to read out on the phone. */
  readonly unknownDetail = signal<string | null>(null);
  /**
   * A save or post without an answer is being sent again by itself: which try is under way, out of how many. Shown in
   * the status bar from the first lost answer on: a bill locked for over a minute with no word makes a cashier press F5.
   */
  readonly tries = signal<{ n: number; of: number } | null>(null);
  readonly openFailed = signal(false);
  readonly prompt = signal<{ net: string; customer: string; modes: string; udhaar: string | null } | null>(null);
  readonly priceChange = signal<{ oldNet: number; newNet: number } | null>(null);
  /** Net payable a reopened bill was held at, until its first price is compared with it. */
  private heldNet: number | null = null;
  /** The result of that one comparison. Gone for good once the cashier changes the bill. */
  readonly heldPrice = signal<{ held: string; now: string } | null>(null);
  /** The numbers for the old gold packets of a posted bill (D22): bill number and line, as migration 130 names them. */
  readonly packets = computed(() => {
    const s = this.stored();
    return s?.status === 'POSTED' ? s.oldGold.map((_, i) => `${s.invoiceNo}-${i + 1}`).join(', ') : '';
  });
  readonly given = signal<{ received: string; change: string } | null>(null);
  readonly editable = computed(() => this.mode() !== 'Detail');
  readonly gridMode = computed<Mode>(() => (this.editable() ? 'Edit' : 'Detail'));
  readonly locked = computed(() => !!this.busy() || !!this.unknown() || !!this.prompt() || this.voidOpen());
  private ownNavigation = false;
  private closePrompt: (() => void) | null = null;

  // ---- void (D18 "Void")
  /** The void panel is open (first F4). */
  readonly voidOpen = signal(false);
  /** The server's refusal of the last void, shown in the panel at its fields. */
  readonly voidMessages = signal<readonly ApiMessage[]>([]);
  /** Someone else voided this bill first: say so loudly, so the money is not given back twice. */
  readonly voidStop = signal<string | null>(null);
  /** Today in India, for the panel's "earlier month" warning (the counter PC runs on Indian time); read when it opens. */
  readonly todayIst = signal(toDateOnly(new Date())!);
  readonly voidKey = BILL_KEYS.void;
  private closeVoid: (() => void) | null = null;
  /** Waits between the automatic repeats of a post without an answer. */
  retryDelays: readonly number[] = [1000, 2000, 4000];

  // ---- messages
  readonly customerMessages = signal<readonly FieldMessage[]>([]);
  readonly lineErrors = signal<CellErrors>(NO_ERRORS);
  readonly goldErrors = signal<CellErrors>(NO_ERRORS);
  readonly paymentErrors = signal<CellErrors>(NO_ERRORS);
  readonly screenMessages = signal<readonly string[]>([]);
  readonly notices = signal<readonly string[]>([]);
  readonly scanMessage = signal<string | null>(null);
  /** What is typed in the scan box, not yet added (kept in step by its (input) event). */
  readonly scanText = signal('');
  /** F8 / F9 / F10 adding a typed tag: while one does, the other two do nothing. */
  readonly adding = signal<TypedAction | null>(null);
  readonly unavailable = signal<readonly RowKey[]>([]);
  /** Lines to look at: scanned twice, or repriced because their tag changed. */
  readonly highlight = signal<readonly RowKey[]>([]);
  /** What the user last tried to save: an estimate takes no payments, so it never complains about them. */
  private readonly attempted = signal<false | 'bill' | 'estimate'>(false);

  // ---- content and price
  private readonly content = computed(() => billContent(
    this.customerValue(), this.lines().rows(), this.gold().rows(), this.payments().rows(), this.udhaar()));
  private readonly index = computed<RowIndex>(() => ({
    lines: keysOf(this.lines()), oldGold: keysOf(this.gold()), payments: keysOf(this.payments()),
  }));
  readonly hasContent = computed(() => this.ready() && this.content().lines.length + this.content().oldGold.length > 0);
  private readonly dirty = computed(() =>
    this.ready() && this.editable() && this.busy() !== 'opening' && JSON.stringify(this.content()) !== this.savedKey());

  readonly pricer = new BillPricer({
    input: () => (this.ready() && this.editable() && this.busy() !== 'opening'
      ? priceInput(this.content(), this.index(), this.lines().rows(), this.gold().rows()) : null),
    calculate: (body) => this.api.calculate(body),
    onPriced: (response, index) => this.showPrices(response, index),
    onFailed: (failure, index) => this.priceRefused(failure, index),
  });
  readonly scans = new ScanQueue((tagNo) => this.scan(tagNo));

  /** Totals to show: the last answer while billing, the stored ones otherwise. */
  readonly bill = computed(() => (this.editable() ? (this.hasContent() ? this.pricer.answer()?.response.bill : null) : this.stored()) ?? null);
  readonly updating = computed(() => this.editable() && this.pricer.pending());
  readonly stale = computed(() => this.editable() && this.hasContent() && !this.pricer.fresh());
  readonly totals = computed(() => {
    const t = this.bill()?.totals;
    if (!t) return null;
    const due = this.due();
    return {
      interState: t.isInterState, hasOldGold: t.oldGoldTotal !== 0,
      taxable: money(t.taxableTotal), cgst: money(t.cgstTotal), sgst: money(t.sgstTotal), igst: money(t.igstTotal),
      invoice: money(t.invoiceTotal), oldGold: money(t.oldGoldTotal), roundOff: money(t.roundOff),
      net: money(t.netPayable), paid: money(t.paidTotal),
      due: due && !due.isZero() ? { over: due.compare(Decimal.ZERO) < 0, text: money(due.abs().toNumber()) } : null,
    };
  });
  /** Subtraction 1 of 2: both numbers come from the same server answer. */
  private readonly due = computed(() => {
    const t = this.bill()?.totals;
    return t ? Decimal.from(t.netPayable)!.minus(Decimal.from(t.paidTotal)!) : null;
  });
  /** The picked customer's account in the totals panel: owes (or has as credit), after this bill, limit. */
  readonly accountView = computed(() => {
    const account = this.account();
    if (!account || !this.editable()) return null;
    const balance = Decimal.from(account.balance)!;
    const limit = Decimal.from(account.creditLimit)!;
    const due = this.due();
    const rest = this.udhaar() && this.hasContent() && due && due.compare(Decimal.ZERO) > 0 ? due : null;
    const after = rest && balance.plus(rest);
    const over = after?.minus(limit);
    return {
      credit: balance.compare(Decimal.ZERO) < 0, balance: money(balance.abs().toNumber()), limit: money(limit.toNumber()),
      since: account.owesSince ? formatDateOnly(account.owesSince) : null,
      rest: rest && money(rest.toNumber()),
      after: after && { credit: after.compare(Decimal.ZERO) < 0, owes: after.compare(Decimal.ZERO) > 0, text: money(after.abs().toNumber()) },
      over: over && over.compare(Decimal.ZERO) > 0 ? money(over.toNumber()) : null,
    };
  });
  /** Subtraction 2 of 2: what to hand back. Too little cash is "short by", never a negative change. */
  readonly change = computed(() => {
    const cash = this.cashOnBill();
    const received = Decimal.from(num(this.cashValue()['cashReceived']));
    if (!cash || !received) return null;
    const change = received.minus(cash);
    return { short: change.compare(Decimal.ZERO) < 0, text: money(change.abs().toNumber()), received: money(received.toNumber()) };
  });
  readonly cashOnBill = computed(() => {
    if (!this.ready()) return null;
    const cash = this.content().payments.filter((p) => p.mode === 'CASH' && p.amount !== null);
    return cash.length ? cash.reduce((sum, p) => sum.plus(Decimal.from(p.amount)!), Decimal.ZERO) : null;
  });

  // ---- banners
  readonly warnings = computed(() => {
    const answer = this.editable() && this.hasContent() ? this.pricer.answer()?.response : null;
    if (!answer) return [];
    return [
      ...answer.warnings.map((m) => this.warningText(m)),
      ...(answer.bill.rateNotToday ? [this.text('BILL_RATE_NOT_TODAY')] : []),
      ...(answer.stateAssumed ? [this.text('BILL_STATE_ASSUMED')] : []),
      ...this.samePhoneWarnings(),
    ];
  });
  /** What the cashier must know about a bill made from an estimate; the new total follows the price on the screen. */
  readonly estimateTexts = computed(() => {
    const from = this.fromEstimate();
    const now = this.hasContent() && this.pricer.fresh() ? this.pricer.answer()!.response.bill.totals.netPayable : null;
    return from && fromEstimateTexts(from, now, (code, params) => this.text(code, params));
  });
  readonly changedPrice = computed(() => {
    const change = this.priceChange();
    if (!change) return null;
    const now = this.pricer.fresh() ? this.pricer.answer()!.response.bill.totals.netPayable : change.newNet;
    return { oldNet: money(change.oldNet), newNet: money(now) };
  });
  readonly noPrice = computed(() => this.pricer.failure()?.unknown ?? false);
  readonly noPriceDetail = computed(() => (this.noPrice() ? serverErrorText(this.pricer.failure()!) : null));

  readonly summaryErrors = computed<readonly SummaryError[]>(() => {
    if (!this.ready()) return [];
    // Before Hold or Post only the server's messages are listed: a half-typed payment is not a mistake yet.
    const fromServer = new Set([
      ...this.customerMessages().map((m) => m.field), ...this.lineErrors().keys(), ...this.goldErrors().keys(), ...this.paymentErrors().keys(),
    ]);
    return this.parts.errors()
      .filter((e) => this.attempted() !== 'estimate' || e.part !== 'payments')
      .filter((e) => this.attempted() || fromServer.has(e.rowKey === undefined ? e.field : cellKey(e.rowKey, e.field)))
      .map((e) => ({ ...e, context: this.where(e) }));
  });

  /** How many problems and warnings the totals panel lists. */
  readonly toCheck = computed(() =>
    this.summaryErrors().length + this.screenMessages().length + this.warnings().length + (this.noPrice() ? 1 : 0));

  // ---- actions
  private readonly idle = computed(() => this.ready() && !this.locked());
  /** A tag typed in the box: F8 / F9 / F10 are enabled, but only to add it first (they stop or go on after). */
  private readonly typedReady = computed(() => this.idle() && this.editable() && !!this.scanText().trim());
  private readonly mayHold = computed(() => this.idle() && this.editable() && this.hasContent() && !this.scans.busy());
  readonly canHold = computed(() => !this.adding() && (this.typedReady() || this.mayHold()));
  readonly canPost = computed(() => !this.adding() &&
    (this.typedReady() || (this.mayHold() && this.pricer.fresh() && !this.priceChange())));
  readonly canFillDue = computed(() => {
    if (this.adding()) return false;
    if (this.typedReady()) return true;
    const due = this.due();
    return this.idle() && this.editable() && this.pricer.fresh() && !!due && due.compare(Decimal.ZERO) > 0;
  });
  /** Alt+U: only for who may give udhaar. Without a customer it says to pick one. */
  readonly canUdhaar = computed(() => this.canGive && this.idle() && this.editable());
  readonly canRetry = computed(() => !this.busy() && !this.prompt() && !this.voidOpen() &&
    (this.scans.stopped() || this.noPrice() || this.openFailed() || !!this.unknown()));
  /** F4 opens the void panel: a POSTED bill shown as stored, nothing under way. */
  readonly mayVoid = computed(() => this.canVoid && this.ready() && !this.busy() && !this.unknown() && !this.prompt() &&
    !this.voidOpen() && !this.editable() && this.stored()?.status === 'POSTED');
  readonly actions = [
    'post', 'hold', 'saveEstimate', 'fillDue', 'nextBill', 'heldBills', 'nextPart', 'prevPart', 'removeLine', 'retry', 'acceptPrice', 'removeUnavailable',
    'print', 'void', 'udhaar',
  ];
  readonly statusKeys = computed(() => keyHints(this.registry.actions(), [
    ...(this.prompt() ? ['confirmPost', 'cancelPost'] : []),
    ...(this.voidOpen() ? ['confirmVoid', 'cancelVoid'] : []),
    'retry', 'post', 'hold', 'saveEstimate', 'fillDue', ...(this.canUdhaar() && this.customerValue()['partyId'] != null ? ['udhaar'] : []), ...(this.current() === 'lines' ? ['removeLine'] : []),
    ...(this.canBill && this.printable() ? ['print'] : []), ...(this.mayVoid() ? ['void'] : []), 'nextPart', 'heldBills', 'nextBill',
  ]));
  /** A VOID bill's void as shown: who, when (IST), why, and what went back. */
  readonly voidInfo = computed(() => {
    const v = this.stored()?.void;
    if (!v) return null;
    const refunds = v.refunds.map((r) => `${this.text(`PAY_MODE_${r.mode}`)} ₹${money(r.amount)}${r.reference ? ` (${r.reference})` : ''}`);
    return { by: v.voidedBy, at: istTime(v.voidedAt), reason: v.reason, refunds: refunds.join(' · ') || this.text('VOID_NO_REFUND') };
  });
  /** A bill that may go to paper: stored as POSTED or VOID and shown as stored. */
  private readonly printable = computed(() => {
    const status = this.stored()?.status;
    return !this.editable() && (status === 'POSTED' || status === 'VOID');
  });
  readonly statusText = computed(() => {
    const tries = this.tries();
    if (tries) return [this.text('BILL_TRYING_AGAIN', tries)];
    if (this.busy() === 'saving' || this.busy() === 'estimating') return [this.text('BILL_SAVING')];
    if (this.busy() === 'posting') return [this.text('BILL_POSTING')];
    if (this.busy() === 'voiding') return [this.text('BILL_VOIDING')];
    return this.ready() && this.dirty() ? [this.text('BILL_UNSAVED')] : [];
  });

  constructor() {
    const destroyRef = inject(DestroyRef);
    // The tab title follows the bill on screen: "Bill CF/25-26/0042 · CaratFlow" once it has an invoice number, the
    // route's "Bill · CaratFlow" otherwise. An effect, not the navigation: this ONE component lives from /bill/new to
    // /bill/42 and on to the next bill, so only the signal knows which bill is shown.
    effect(() => {
      const no = this.stored()?.invoiceNo;
      this.pageTitle.show(this, no ? this.text('BILL_TITLE_NO', { no }) : null);
    });
    destroyRef.onDestroy(() => this.pageTitle.clear(this));
    const always = computed(() => this.ready() && !this.busy() && !this.prompt() && !this.voidOpen());
    const udhaar = this.udhaar;
    this.registry.register([
      { id: 'post', label: 'BILL_POST', enabled: this.canPost, shortcut: fKeysFirst(this.keys.run), run: () => this.askPost() },
      { id: 'hold', label: 'BILL_HOLD', enabled: this.canHold, shortcut: this.holdKeys, run: () => this.hold() },
      // An estimate needs a price on the screen, as a post does, but no payment.
      { id: 'saveEstimate', label: 'BILL_SAVE_ESTIMATE', enabled: this.canPost, shortcut: BILL_KEYS.estimate, run: () => this.saveEstimate() },
      { id: 'estimates', label: 'ESTIMATES_TITLE', enabled: always, shortcut: BILL_KEYS.estimates,
        run: () => { void this.router.navigate(['/sales/estimates']); } },
      { id: 'fillDue', label: 'BILL_FILL_DUE', enabled: this.canFillDue, shortcut: BILL_KEYS.fillDue, run: () => this.fillDue() },
      // A getter: the status bar says what the key does NOW (keyHints reads it again when the signal changes).
      ...(this.canGive ? [{ id: 'udhaar', get label() { return udhaar() ? 'BILL_UDHAAR_TAKE_OFF' : 'BILL_UDHAAR'; }, enabled: this.canUdhaar, shortcut: BILL_KEYS.udhaar,
        run: () => this.toggleUdhaar() }] : []),
      { id: 'nextBill', label: 'BILL_NEXT', enabled: always, shortcut: this.keys.newRecord, run: () => this.nextBill() },
      { id: 'heldBills', label: 'HELD_TITLE', enabled: always, shortcut: BILL_KEYS.held, run: () => this.openHeld() },
      // Leaving asks through the route's mayLeave(), like F7 (next bill).
      { id: 'postedBills', label: 'BILLS_TITLE', enabled: always, shortcut: BILL_KEYS.postedBills,
        run: () => { void this.router.navigate(['/sales/bills']); } },
      { id: 'nextPart', label: 'ACTION_NEXT_PART', enabled: this.idle, shortcut: this.keys.nextPart,
        run: () => { this.parts.focusNext(this.current()); } },
      { id: 'prevPart', label: 'ACTION_PREV_PART', enabled: this.idle, shortcut: this.keys.prevPart,
        run: () => { this.parts.focusPrev(this.current()); } },
      ...this.parts.names.map((name, i) => ({
        id: `part${i + 1}`, label: PART_LABEL[name], enabled: this.idle, shortcut: this.keys.parts[i], run: () => this.goTo(name),
      })),
      // The grid handles this key itself while its cursor is in a row; listed here so the status bar can show it.
      { id: 'removeLine', label: 'BILL_REMOVE_LINE', enabled: computed(() => this.idle() && this.editable()), shortcut: this.keys.deleteRow,
        run: () => undefined },
      { id: 'retry', label: 'BILL_RETRY', enabled: this.canRetry, shortcut: BILL_KEYS.retry, run: () => this.retry() },
      { id: 'acceptPrice', label: 'BILL_ACCEPT_PRICE', shortcut: BILL_KEYS.acceptPrice,
        enabled: computed(() => this.idle() && !!this.priceChange() && this.pricer.fresh()), run: () => this.acceptPrice() },
      { id: 'removeUnavailable', label: 'BILL_REMOVE_UNAVAILABLE', shortcut: BILL_KEYS.removeUnavailable,
        enabled: computed(() => this.idle() && this.editable() && this.unavailable().length > 0), run: () => this.removeUnavailable() },
      // Always enabled, so the registry claims Ctrl+P on this screen in every state: print() itself says why it can't.
      // The registry runs one at a time (a second Ctrl+P while this one runs does nothing).
      { id: 'print', label: 'BILL_PRINT', enabled: signal(true), shortcut: BILL_KEYS.print, run: () => this.print() },
      // Only with sales.void: without it F4 is not this screen's key at all.
      ...(this.canVoid ? [{ id: 'void', label: 'BILL_VOID', enabled: this.mayVoid, shortcut: BILL_KEYS.void, run: () => this.askVoid() }] : []),
    ], { destroyRef });

    // What prints when the browser prints anything but the bill (its own menu, a Ctrl+P a dialog swallowed): one line,
    // never a blank page or the screen. The CSS is global (styles.scss), the text comes from here, as a CSS string.
    const body = this.document.body;
    body.classList.add('cf-bill-screen');
    effect(() => body.style.setProperty('--cf-print-fallback', JSON.stringify(this.text('BILL_PRINT_USE_BUTTON'))));
    destroyRef.onDestroy(() => {
      body.classList.remove('cf-bill-screen');
      body.style.removeProperty('--cf-print-fallback');
    });
    destroyRef.onDestroy(() => {
      this.shown++;
      this.busyWork = null;
      this.scans.clear();
      this.closePrompt?.();
      this.closeVoid?.();
    });

    afterNextRender(() => this.ready.set(true));
    effect(() => {
      const id = this.id();
      const estimate = this.estimate();
      untracked(() => this.route(id, estimate));
    });
    effect(() => {
      if (this.dirty()) untracked(() => this.forgetHeldPrice());
    });
    // A party that was forgotten (its text edited) takes its address along; the lookup clears the mapped fields only.
    let hadParty = false;
    effect(() => {
      const partyId = this.customerValue()['partyId'] ?? null;
      untracked(() => {
        if (hadParty && partyId === null && this.editable()) this.customer().set({ custAddress: null }, 'system');
        hadParty = partyId !== null;
      });
    });
    // The customer's account (D24): read beside everything else, so picking a customer waits for nothing.
    const party = computed(() => (this.editable() ? num(this.customerValue()['partyId']) : null));
    effect(() => {
      const partyId = party();
      untracked(() => {
        // Only while it can be changed: a posted bill has no picked party here, but its rest IS on udhaar.
        if (this.udhaar() && this.editable() && this.busy() !== 'opening' && partyId !== this.udhaarParty) {
          this.udhaar.set(false);
          this.notices.set([this.text('BILL_UDHAAR_OFF')]);
        }
        void this.readAccount(partyId);
      });
    });
  }

  describe() {
    return { mode: this.mode(), id: this.billId(), totals: this.bill()?.totals ?? null, parts: this.parts.describe(), actions: this.actions };
  }

  hasUnsavedChanges(): boolean {
    // A tag typed but not added, or scans still waiting in the queue, are work too.
    return !this.ownNavigation &&
      (!!this.unanswered() || this.dirty() || !!this.scanText().trim() || this.scans.waiting().length > 0);
  }

  /** A write whose result is not known (yet). Leaving the bill does not take it back. */
  private unanswered(): 'post' | 'save' | 'void' | 'estimate' | null {
    if (this.busy() === 'posting' || this.unknown()?.kind === 'post') return 'post';
    if (this.busy() === 'voiding' || this.unknown()?.kind === 'void') return 'void';
    if (this.busy() === 'estimating' || this.unknown()?.kind === 'estimate') return 'estimate';
    return this.busy() === 'saving' || this.unknown() ? 'save' : null;
  }

  /** The route's canDeactivate, and Next bill: asks the question that is true for this bill. */
  async mayLeave(): Promise<boolean> {
    if (!this.hasUnsavedChanges()) return true;
    const write = this.unanswered();
    if (!write) return this.confirm.discardChanges();
    return this.confirm.ask({
      title: 'BILL_LEAVE_TITLE', message: LEAVE_TEXT[write],
      confirm: 'BILL_LEAVE', cancel: 'BILL_STAY', danger: true,
    });
  }

  onBeforeUnload(event: BeforeUnloadEvent) {
    if (this.hasUnsavedChanges()) event.preventDefault();
  }

  // ------------------------------------------------------------------------------------------------ open a bill

  private route(id: string, estimate?: string) {
    if (id === 'new' && estimate && this.canBill) void this.openEstimate(Number(estimate));
    else if (id === 'new') this.startNew();
    else if (Number(id) !== this.billId()) void this.open(Number(id)); // equal: our own move after a save
  }

  private startNew() {
    this.load(null, this.canBill ? 'Add' : 'Detail');
    this.busyWork = null;
    this.busy.set(null);
    this.focusLater(() => this.scanInput()?.nativeElement.focus());
  }

  private async open(id: number) {
    this.load(null, 'Detail');
    const work = (this.busyWork = {});
    this.busy.set('opening');
    const mine = this.shown;
    try {
      const bill = await this.api.get(id);
      if (mine !== this.shown) return;
      this.showStored(bill);
      // Until the grids hold the new rows nothing may be priced: the request would mix two bills.
      await this.rendered();
    } catch (error) {
      if (mine !== this.shown) return;
      const failure = failureOf(error);
      this.openFailed.set(failure.unknown);
      this.screenMessages.set(this.textsOf(failure));
    } finally {
      if (this.busyWork === work) this.busy.set(null);
    }
    // A POSTED or VOID bill has no scan box: the cursor goes to its posted panel, so Tab, F4 and Ctrl+P start there.
    if (this.busyWork === work) this.focusLater(() => (this.scanInput() ?? this.postedPanel())?.nativeElement.focus());
  }

  /**
   * A new bill from an estimate (D19): its pieces still in stock, customer, discounts and old gold, priced at today's
   * rate like scanned ones. Nothing is written until Hold or F9.
   */
  private async openEstimate(id: number) {
    this.load(null, 'Detail');
    const work = (this.busyWork = {});
    this.busy.set('opening');
    const mine = this.shown;
    try {
      const from = await this.api.estimateForBill(id);
      if (mine !== this.shown) return;
      this.mode.set('Add');
      this.fromEstimate.set(from);
      const { partyId, custName, custPhone, custAddress, custStateCode, custGstin } = from;
      this.customerInitial.set({ partyId, partyName: partyId ? custName : null, custName, custPhone, custAddress, custStateCode, custGstin });
      this.lineRows.set(from.lines.map((l) => ({ ...l })));
      this.goldRows.set(from.oldGold.map((o) => ({ ...o })));
      this.goldOpen.set(from.oldGold.length > 0);
      await this.rendered(); // as in open(): nothing may be priced before the grids hold the rows
      if (mine !== this.shown) return;
      this.highlight.set(from.changed.map((piece) => this.lineOf(piece.tagNo)).filter((key) => key !== undefined));
    } catch (error) {
      if (mine !== this.shown) return;
      const failure = failureOf(error);
      this.openFailed.set(failure.unknown); // Alt+R opens it again
      if (!failure.unknown) this.mode.set('Add'); // not found: an ordinary blank bill, with no link
      this.screenMessages.set(this.textsOf(failure));
    } finally {
      if (this.busyWork === work) this.busy.set(null);
    }
    if (this.busyWork === work) this.focusLater(() => this.scanInput()?.nativeElement.focus());
  }

  /** A draft opens for billing (at today's rate); a posted bill, or any bill without sales.bill, is read-only. */
  private showStored(bill: InvoiceDto) {
    const draft = bill.status === 'DRAFT' && this.canBill;
    this.load(bill, draft ? 'Add' : 'Detail');
    if (draft) this.heldNet = bill.totals.netPayable;
  }

  private forgetHeldPrice() {
    this.heldNet = null;
    this.heldPrice.set(null);
  }

  /** The one place that puts a bill (or a blank one) on the screen: mode, initial values and rows change together. */
  private load(bill: InvoiceDto | null, mode: Mode) {
    this.shown++;
    this.scans.clear();
    this.takeScanText(); // a tag typed on the previous bill is not added to this one (leaving it asked first)
    this.pricer.reset();
    this.clearMessages();
    this.scanMessage.set(null);
    this.notices.set([]);
    this.highlight.set([]);
    this.unknown.set(null);
    this.tries.set(null);
    this.openFailed.set(false);
    this.priceChange.set(null);
    this.forgetHeldPrice();
    this.given.set(null);
    this.closeVoid?.();
    this.voidStop.set(null);
    this.udhaarParty = bill?.partyId ?? null;
    this.udhaar.set(bill?.restOnUdhaar ?? false);

    // A blank bill gets its own key; a stored one has an id and needs none.
    this.saveKey = bill ? null : newUuid();
    this.fromEstimate.set(null);
    this.billId.set(bill?.id ?? null);
    this.rowVersion.set(bill?.rowVersion ?? null);
    this.stored.set(bill);
    this.mode.set(mode);
    const { partyId, custName, custPhone, custAddress, custStateCode, custGstin } = bill ?? ({} as Partial<InvoiceDto>);
    this.customerInitial.set(bill ? { partyId, partyName: partyId ? custName : null, custName, custPhone, custAddress, custStateCode, custGstin } : {});
    this.lineRows.set([...(bill?.lines ?? [])]);
    this.goldRows.set([...(bill?.oldGold ?? [])]);
    this.paymentRows.set((bill?.payments ?? []).map((p, i) => ({ ...p, lineNo: i + 1 })));
    this.goldOpen.set(!!bill?.oldGold.length);
    this.cashInitial.set({});
    this.savedKey.set(JSON.stringify(bill ? contentOf(bill) : billContent({}, [], [], [])));
  }

  // ------------------------------------------------------------------------------------------------ scan

  /** Enter ends a scan. The box is emptied at once and keeps the focus, ready for the next tag. */
  onScanEnter(event: Event) {
    event.preventDefault();
    const tagNo = this.takeScanText();
    // Some scanners send Enter twice, so an empty box never moves the focus; it only tries waiting scans again.
    if (!tagNo) {
      if (this.scans.stopped()) void this.scans.retry();
      return;
    }
    void this.queueScan(tagNo);
  }

  /** The Add button: the same as Enter, then the cursor goes back to the box for the next tag. */
  addTyped() {
    const tagNo = this.takeScanText();
    this.scanInput()?.nativeElement.focus();
    if (tagNo) void this.queueScan(tagNo);
  }

  /** Esc in the box: forget what was typed. */
  onScanEscape(event: Event) {
    if (!this.scanText()) return; // nothing typed: Esc keeps its screen meaning
    event.preventDefault();
    event.stopPropagation();
    this.takeScanText();
  }

  /**
   * Leaving the box with text in it (Tab, a click) adds that tag, through the same queue; the focus stays where the
   * user went. Not when only the window or tab lost the focus (the user comes back to it), not while the bill is
   * locked or closing, and not when the focus went to Add, Post, Hold or Fill due: their own action takes the text,
   * exactly like their key. Never on a typing pause: a half-typed number would be looked up.
   */
  onScanBlur(event: FocusEvent) {
    const box = event.target as HTMLInputElement;
    if (!box.value.trim()) {
      this.takeScanText(); // only spaces: nothing to add
      return;
    }
    if (!this.document.hasFocus() || this.document.visibilityState === 'hidden') return;
    if (this.locked() || this.ownNavigation || !this.editable()) return;
    const to = event.relatedTarget;
    if (to instanceof Element && to.closest(SCAN_TAKERS)) return;
    void this.queueScan(this.takeScanText());
  }

  /** Empties the box and answers what was in it, trimmed. Taken once: the second of Enter + blur finds it empty. */
  private takeScanText(): string {
    const box = this.scanInput()?.nativeElement;
    const text = (box?.value ?? this.scanText()).trim();
    if (box) box.value = '';
    this.scanText.set('');
    return text;
  }

  private queueScan(tagNo: string) {
    this.scanMessage.set(null);
    this.highlight.set([]);
    return this.scans.push(tagNo);
  }

  /**
   * F8 / F9 / F10 with a tag typed in the box: add it and wait for its price. 'stop': the key ends here (F9 / F10
   * always; F8 when the tag was refused or got no answer; the scan message or the notice says why). 'go': F8 goes on
   * to fill what is due. 'none': nothing was typed. Never posts or holds in the same key press.
   */
  private async addTypedFirst(action: TypedAction): Promise<'none' | 'stop' | 'go'> {
    const tagNo = this.takeScanText();
    if (!tagNo) return 'none';
    const mine = this.shown;
    this.adding.set(action);
    try {
      const outcome = await this.queueScan(tagNo);
      if (mine !== this.shown || outcome !== 'added') return 'stop';
      await this.pricer.settled();
      if (mine !== this.shown) return 'stop';
      if (action === 'fillDue') return 'go';
      const key = action === 'post' ? this.confirmKeys[0] : action === 'estimate' ? BILL_KEYS.estimate : this.holdKey;
      this.notices.set([this.text('BILL_TAG_ADDED_CHECK', { tagNo, key })]);
      return 'stop';
    } finally {
      this.adding.set(null);
    }
  }

  private async scan(tagNo: string): Promise<ScanResult> {
    const mine = this.shown;
    if (this.isOnBill(this.lineOf(tagNo), tagNo)) return 'refused';
    let tag: ScannedTag;
    try {
      tag = await this.api.tagByNo(tagNo);
    } catch (error) {
      if (mine !== this.shown) return 'refused';
      const failure = failureOf(error);
      // Signed out or throttled: the tag itself was not refused, so the scan is kept too.
      if (failure.unknown || failure.status === 401 || failure.status === 429) {
        this.scanMessage.set(this.text('BILL_SCAN_NO_ANSWER', { n: this.scans.waiting().length }));
        return 'keep';
      }
      this.scanMessage.set(`${tagNo}: ${this.textsOf(failure).join(' ')}`);
      return 'refused';
    }
    if (mine !== this.shown || this.isOnBill(this.lineOf(String(tag.id)), tag.tagNo)) return 'refused';
    if (tag.status !== 'IN_STOCK') {
      this.scanMessage.set(this.text('BILL_TAG_NOT_IN_STOCK', { tagNo: tag.tagNo, status: this.text(`TAG_STATUS_${tag.status}`) }));
      return 'refused';
    }
    this.lines().addRow({ tagId: tag.id, tagNo: tag.tagNo, tagRowVersion: tag.rowVersion }, 'system');
    this.pricer.now();
    return 'added';
  }

  private isOnBill(line: RowKey | undefined, tagNo: string): boolean {
    if (line === undefined) return false;
    this.highlight.set([line]);
    this.scanMessage.set(this.text('BILL_ALREADY_ON_BILL', { tagNo }));
    return true;
  }

  /** The line of a tag, by number (any case) or id. */
  private lineOf(tag: string): RowKey | undefined {
    const row = this.lines().rows().find((r) =>
      String(r['tagNo']).toLowerCase() === tag.toLowerCase() || String(r['tagId']) === tag);
    return row && this.lines().keyOf(row);
  }

  // ------------------------------------------------------------------------------------------------ prices

  /** Writes the server's numbers into the rows the request was made from. */
  private showPrices({ bill }: InvoiceResponse, index: RowIndex) {
    const held = this.heldNet;
    this.heldNet = null;
    const now = bill.totals.netPayable;
    if (held !== null && held !== now && !this.dirty()) this.heldPrice.set({ held: money(held), now: money(now) });
    this.write(this.lines(), index.lines, bill.lines, LINE_VALUES);
    this.write(this.gold(), index.oldGold, bill.oldGold, GOLD_VALUES);
    if (bill.partyId !== null) this.customer().set({ custAddress: bill.custAddress }, 'system');
    this.clearMessages();
  }

  private write(grid: CfGrid, keys: readonly RowKey[], values: readonly Row[], fields: readonly string[]) {
    for (const row of grid.rows()) {
      const key = grid.keyOf(row)!;
      const at = keys.indexOf(key); // −1: a half-typed row that was not priced shows no numbers
      for (const field of fields) {
        const value = values[at]?.[field] ?? null;
        if ((row[field] ?? null) !== value) grid.setCell(key, field, value, 'system');
      }
    }
  }

  private priceRefused(failure: ApiFailure, index: RowIndex) {
    if (failure.unknown) return; // the "no price" banner offers to try again
    void this.refused(failure, index);
  }

  // ------------------------------------------------------------------------------------------------ server messages

  private clearMessages() {
    this.attempted.set(false);
    this.customerMessages.set([]);
    this.lineErrors.set(NO_ERRORS);
    this.goldErrors.set(NO_ERRORS);
    this.paymentErrors.set(NO_ERRORS);
    this.screenMessages.set([]);
    this.unavailable.set([]);
  }

  /** Each message to its field, the rest to the summary. A tag that changed is read again and its line repriced. */
  private async refused(failure: ApiFailure, index: RowIndex) {
    const routed = routeBillMessages(failure.messages, index, (tag) => this.lineOf(tag));
    this.customerMessages.set(routed.customer);
    this.lineErrors.set(routed.lines);
    this.goldErrors.set(routed.oldGold);
    this.paymentErrors.set(routed.payments);
    this.unavailable.set(routed.unavailable);
    this.screenMessages.set(routed.screen.map((m) => this.warningText(m)));
    if (routed.oldGold.size) this.goldOpen.set(true);
    if (routed.changed.length) await this.readAgain(routed.changed);
  }

  private async readAgain(keys: readonly RowKey[]) {
    const mine = this.shown;
    for (const key of keys) {
      const row = this.lines().rows().find((r) => this.lines().keyOf(r) === key);
      if (!row) continue;
      try {
        const tag = await this.api.tag(row['tagId'] as number);
        if (mine !== this.shown) return;
        if (tag.status === 'IN_STOCK' && tag.rowVersion !== row['tagRowVersion']) {
          this.lines().setCell(key, 'tagRowVersion', tag.rowVersion, 'system');
          this.highlight.update((list) => [...new Set([...list, key])]);
          this.notices.update((list) => [...list, this.text('BILL_TAG_REPRICED', { tagNo: tag.tagNo })]);
          this.pricer.now();
        } else if (tag.status !== 'IN_STOCK') {
          this.pricer.refresh(); // pricing now names it as not available
        }
      } catch {
        if (mine !== this.shown) return;
        // The line keeps its "tag changed" mark; the next price or post asks again.
      }
    }
  }

  removeUnavailable() {
    for (const key of this.unavailable()) this.lines().deleteRow(key);
    this.clearMessages();
    this.pricer.now();
    this.scanInput()?.nativeElement.focus();
  }

  // ------------------------------------------------------------------------------------------------ payment

  /** The row of the payments grid that has the cursor (a key as text), kept for F8. */
  private paymentRow: string | null = null;

  onPaymentsFocus(event: FocusEvent) {
    this.current.set('payments');
    this.paymentRow = (event.target as HTMLElement).closest<HTMLElement>('[data-cf-row]')?.dataset['cfRow'] ?? null;
  }

  /**
   * F8: puts what is still due on the payment under the cursor, else on the first one without an amount, else on a
   * new cash payment. A row that already has an amount gets the due amount ADDED (exact, no rounding).
   */
  async fillDue() {
    if ((await this.addTypedFirst('fillDue')) === 'stop') return;
    const due = this.due();
    if (!due || due.compare(Decimal.ZERO) <= 0) return;
    const priced = this.pricer.answer()!.index.payments;
    const grid = this.payments();
    grid.submit(); // ends an open cell edit
    const rows = grid.rows();
    const at = this.current() === 'payments' ? this.paymentRow : null;
    const row = at !== null ? rows.find((r) => String(grid.keyOf(r)) === at) : rows.find((r) => num(r['amount']) === null);
    let key = row ? grid.keyOf(row) : (at ?? undefined); // a key without a row: the blank last line
    if (key === undefined) {
      key = grid.addRow({ mode: 'CASH', amount: due.toNumber() })!;
    } else {
      // Only an amount that was part of this price is already taken off "still due".
      const paid = row && priced.includes(key) ? Decimal.from(num(row['amount'])) : null;
      grid.setCell(key, 'amount', (paid ? paid.plus(due) : due).toNumber());
    }
    this.pricer.now();
    const target = key;
    this.focusLater(() => {
      const mode = grid.rows().find((r) => grid.keyOf(r) === target)?.['mode'];
      if (mode === 'CASH') this.leavePayments();
      else grid.focusCell(target, 'reference');
    });
  }

  /** Alt+U: the rest of this bill on the customer's account, or not after all. Only for a saved customer. */
  private toggleUdhaar() {
    if (this.udhaar()) return this.udhaar.set(false);
    const partyId = num(this.customerValue()['partyId']);
    if (partyId === null) {
      this.screenMessages.set([this.text('UDHAAR_NEEDS_PARTY')]);
      this.focusLater(() => this.customer().focusField('partyId'));
      return;
    }
    this.udhaarParty = partyId;
    this.udhaar.set(true);
    if (this.accountFailed()) void this.readAccount(partyId);
  }

  /** What the customer owes and their limit. No answer never stops a bill: the server checks again when it posts. */
  private async readAccount(partyId: number | null): Promise<void> {
    const mine = ++this.accountRequest;
    if (this.account()?.partyId !== partyId) this.account.set(null);
    this.accountFailed.set(false);
    if (partyId === null || !this.canSeeAccount) return;
    try {
      const account = await this.accounts.brief(partyId);
      if (mine === this.accountRequest) this.account.set(account);
    } catch {
      if (mine !== this.accountRequest) return;
      this.account.set(null); // old figures would look like today's
      this.accountFailed.set(true);
    }
  }

  /** Another record with this phone has a limit of its own: said while udhaar is given, never a refusal. */
  private samePhoneWarnings(): string[] {
    if (!this.udhaar()) return [];
    return (this.account()?.samePhone ?? []).map((other) => {
      const balance = Decimal.from(other.balance)!;
      return this.text(balance.compare(Decimal.ZERO) < 0 ? 'UDHAAR_SAME_PHONE_CREDIT' : 'UDHAAR_SAME_PHONE', {
        who: other.name ? `${other.name} (${other.partyCode})` : this.text('UDHAAR_OTHER_BRANCH_CUSTOMER'), amount: money(balance.abs().toNumber()),
      });
    });
  }

  /** After the last payment: cash received when there is cash, else the Post button. */
  leavePayments() {
    if (!this.cashOnBill() || !this.cash()?.focusFirst()) void this.focusPost();
  }

  /** Post is disabled (and can't take the focus) until the bill is priced, so wait, unless the cashier moved on. */
  async focusPost() {
    const before = this.document.activeElement;
    await this.pricer.settled();
    await this.rendered();
    if (this.document.activeElement === before) this.postButton()?.nativeElement.focus();
  }

  // ------------------------------------------------------------------------------------------------ hold

  private async hold() {
    if ((await this.addTypedFirst('hold')) !== 'none') return;
    if (!(await this.checked())) return;
    // Not awaited: the action registry would refuse the NEXT bill's F10 until this answer came. `busy` is set before
    // whileBusy returns, so a second F10 on this bill finds Hold disabled.
    void this.whileBusy('saving', async () => {
      if (await this.save(false)) this.notices.set([this.text('BILL_HELD')]);
    });
  }

  // ------------------------------------------------------------------------------------------------ estimate

  /**
   * Alt+Q: saves what is on the screen as an estimate (D19) and shows it. Payments are left out, and the estimate's page
   * says so. A held bill stays as it was last held. No tag is claimed.
   */
  private async saveEstimate() {
    if ((await this.addTypedFirst('estimate')) !== 'none') return;
    const mine = this.shown;
    if (!(await this.checked('estimate'))) return;
    await this.pricer.settled();
    if (mine !== this.shown || !this.canPost() || !this.notNegative()) return;
    const totals = this.bill()!.totals;
    const paid = totals.paidTotal ? money(totals.paidTotal) : null;
    const sent = estimateRequest(this.content(), this.billId(), newUuid(), totals);
    void this.whileBusy('estimating', () => this.sendEstimate(sent, paid));
  }

  /** Like saveNew(): a lost answer is repeated with the same key, so there is never a second estimate. */
  private async sendEstimate(sent: EstimateRequest, paid: string | null) {
    const index = this.index();
    const tried = await this.tryAgain(() => this.api.saveEstimate(sent), (failure) => !failure.unknown);
    if (!tried) return;
    if ('value' in tried) return this.showEstimate(tried.value.estimate.id, tried.value.estimate.estimateNo, paid);
    if (!tried.refused) return this.setUnknown({ kind: 'estimate', sent, paid }, tried.failure);
    this.unknown.set(null);
    if (tried.failure.messages.some((m) => m.code === 'ESTIMATE_PRICE_CHANGED')) {
      // A notice, not a server message: the new price on its way clears those.
      this.notices.set(this.textsOf(tried.failure));
      this.pricer.refresh();
    } else {
      void this.refused(tried.failure, index);
    }
  }

  private async showEstimate(id: number, no: string, paid: string | null) {
    this.unknown.set(null);
    this.ownNavigation = true; // the work on the screen is in the estimate now: no "discard changes?"
    // state: kept by the browser with this history entry, never in the address.
    const shown = await this.router.navigate(['/sales/estimate', id], { state: { paidNotSaved: paid } }).catch(() => false);
    this.ownNavigation = false;
    // Its page didn't load: say that it is saved, or the cashier makes a second one.
    if (!shown) this.notices.set([this.text('ESTIMATE_SAVED', { no })]);
  }

  /** Shows what is missing (reference, description, unresolved customer). Server messages of the last try go first. */
  private async checked(what: 'bill' | 'estimate' = 'bill'): Promise<boolean> {
    this.clearMessages();
    this.notices.set([]);
    // A lookup whose text was typed but not resolved yet (e.g. the customer) resolves first; a failure stops here,
    // with the cursor in that field and its message.
    if (!(await this.parts.flushAll())) return false;
    await this.rendered(); // an old server message would still count as an error of its grid
    this.attempted.set(what);
    if (what === 'bill' ? this.parts.submitAll() : [this.customer(), this.lines(), this.gold()].map((part) => part.submit()).every(Boolean)) return true;
    if (!this.gold().valid()) this.goldOpen.set(true);
    await this.rendered();
    const first = this.summaryErrors()[0];
    if (first) this.jump(first);
    return false;
  }

  /**
   * Saves what is on the screen. Null: not saved, not known (then `unknown` says so and the bill is locked), or the
   * cashier left the bill meanwhile (then nothing on the screen may change).
   * @param forPost The save of an F9: a later Try again only holds the bill and says to press F9.
   */
  private async save(forPost: boolean): Promise<InvoiceDto | null> {
    const mine = this.shown;
    const content = this.content();
    const index = this.index();
    const id = this.billId();
    const rowVersion = this.rowVersion();
    if (id === null) {
      const estimateId = this.fromEstimate()?.id ?? null;
      return this.saveNew({ body: { ...content, id, rowVersion, saveKey: this.saveKey, estimateId }, content, index, forPost });
    }
    let bill: InvoiceDto;
    try {
      bill = (await this.api.save({ ...content, id, rowVersion })).bill;
    } catch (error) {
      if (mine !== this.shown) return null;
      const failure = failureOf(error);
      if (!failure.unknown) {
        void this.refused(failure, index);
        return null;
      }
      return this.checkSave({ id, rowVersion: rowVersion!, content, forPost });
    }
    if (mine !== this.shown) return null;
    await this.adopt(bill, content);
    return mine === this.shown ? bill : null;
  }

  /**
   * A NEW bill. Without an answer the SAME save, with the same key, is sent again by itself, like a post: the server
   * holds one bill per key and answers a repeat with that bill (`alreadySaved`). A refused save writes nothing; the bill
   * keeps its key, so the next Hold is just as safe.
   */
  private async saveNew(sent: NewSave): Promise<InvoiceDto | null> {
    const mine = this.shown;
    const tried = await this.tryAgain(() => this.api.save(sent.body), (failure) => !failure.unknown);
    if (!tried) return null;
    if ('failure' in tried) {
      if (!tried.refused) {
        this.setUnknown({ kind: 'saveNew', sent }, tried.failure);
        return null;
      }
      this.unknown.set(null);
      // The bill an earlier save of this key held was deleted while this one waited: the key is free again.
      if (tried.failure.messages.some((m) => m.code === 'CONCURRENCY_CONFLICT')) {
        this.clearMessages();
        this.screenMessages.set([this.text('BILL_SAVE_AGAIN', { key: this.holdKey })]);
      } else {
        void this.refused(tried.failure, sent.index);
      }
      return null;
    }
    this.unknown.set(null);
    const { bill, alreadySaved } = tried.value;
    if (alreadySaved) return this.adoptStored(bill, sent.content);
    await this.adopt(bill, sent.content);
    return mine === this.shown ? bill : null;
  }

  /**
   * An earlier save of this bill had arrived, and the server answers the bill AS STORED. Ours → go on (an F9 still
   * compares its price with what the cashier saw). Anything else is shown as stored, and the screen says so: a posted
   * bill, or other content (the last changes are dropped).
   */
  private async adoptStored(stored: InvoiceDto, content: BillContent): Promise<InvoiceDto | null> {
    const mine = this.shown;
    if (stored.status === 'DRAFT' && isWhatWeSent(content, contentOf(stored))) {
      await this.adopt(stored, content);
      return mine === this.shown ? stored : null;
    }
    this.showStored(stored);
    // A notice, not a server message: the stored draft is priced at once, and a price clears those.
    this.notices.set([this.text(stored.status === 'DRAFT' ? 'BILL_SAVED_DIFFERENT' : 'BILL_ALREADY_POSTED')]);
    this.scrollToTop();
    await this.moveUrl(stored.id!);
    return null;
  }

  /**
   * No answer for a draft that exists: not sent again, because if the first save did arrive its version has moved and
   * the repeat would fail with a conflict against ourselves. Read the bill instead and compare.
   */
  private async checkSave(sent: SentSave): Promise<InvoiceDto | null> {
    const mine = this.shown;
    let stored: InvoiceDto;
    try {
      stored = await this.api.get(sent.id);
    } catch (error) {
      if (mine !== this.shown) return null;
      const failure = failureOf(error);
      if (failure.unknown) {
        this.setUnknown({ kind: 'saveCheck', sent }, failure);
        return null;
      }
      this.unknown.set(null);
      this.screenMessages.set(this.textsOf(failure));
      return null;
    }
    if (mine !== this.shown) return null;
    this.unknown.set(null);
    if (stored.status !== 'DRAFT') {
      this.showStored(stored);
      return null;
    }
    if (stored.rowVersion !== sent.rowVersion && isWhatWeSent(sent.content, contentOf(stored))) {
      await this.adopt(stored, sent.content);
      return mine === this.shown ? stored : null;
    }
    // Same version: our save never arrived. Another version with other content: someone else changed the bill.
    this.screenMessages.set([this.text(stored.rowVersion === sent.rowVersion ? 'BILL_NOT_SAVED' : 'BILL_CHANGED_ELSEWHERE')]);
    return null;
  }

  /** The saved bill's id and version, and its URL: from now on a browser refresh opens the real bill. */
  private async adopt(bill: InvoiceDto, content: BillContent) {
    this.billId.set(bill.id);
    this.rowVersion.set(bill.rowVersion);
    this.saveKey = null; // it has an id now; the key stays with it on the server
    this.savedKey.set(JSON.stringify(content));
    this.attempted.set(false);
    this.forgetHeldPrice();
    await this.moveUrl(bill.id!);
  }

  /** The URL of the bill on the screen (route() sees its own id and opens nothing). */
  private async moveUrl(id: number) {
    if (this.id() === String(id)) return;
    this.ownNavigation = true;
    try {
      await this.router.navigate(['/sales/bill', id], { replaceUrl: true });
    } finally {
      this.ownNavigation = false;
    }
  }

  // ------------------------------------------------------------------------------------------------ post

  /** First F9: shows what will be posted. There is no void yet, and F9 sits between F8 and F10. */
  private async askPost() {
    if ((await this.addTypedFirst('post')) !== 'none') return;
    const mine = this.shown;
    if (!(await this.checked())) return;
    await this.pricer.settled(); // ending an open cell edit may have changed the bill
    if (mine !== this.shown || !this.canPost() || !this.paidExactly()) return;
    if (this.udhaar() && !this.due()!.isZero()) {
      // Another counter may have given or taken money since the customer was picked: the panel shows today's figures.
      await this.readAccount(this.udhaarParty);
      if (mine !== this.shown || !this.canPost() || !this.withinLimit()) return;
    }
    const bill = this.bill()!;
    this.prompt.set({
      udhaar: this.udhaarText(),
      net: money(bill.totals.netPayable),
      customer: bill.custName ?? this.text('BILL_WALK_IN'),
      modes: this.content().payments.map((p) => `${this.text(`PAY_MODE_${p.mode}`)} ₹${money(p.amount)}`).join(' · ') || this.text('BILL_NO_PAYMENT'),
    });
    // A modal scope hides every other shortcut: only F9 posts and only Esc goes back.
    const unregister = this.registry.register([
      // Not awaited, like in hold(). A second confirm of this bill finds the panel closed (confirmPost) and Post
      // disabled (busy), both set before the first one returns.
      // releaseFirst: the F9 that opened this panel may still be down, and some keyboards repeat it without the
      // `repeat` flag; only a fresh press posts (ScreenAction.releaseFirst).
      { id: 'confirmPost', label: 'BILL_POST', enabled: signal(true), shortcut: this.confirmKeys, releaseFirst: true,
        run: () => { void this.confirmPost(); } },
      { id: 'cancelPost', label: 'BILL_BACK', enabled: signal(true), shortcut: this.keys.cancel, run: () => this.cancelPost() },
      // The modal scope hides the screen's Ctrl+P: without this one the browser would print the screen.
      { id: 'print', label: 'BILL_PRINT', enabled: signal(true), shortcut: BILL_KEYS.print, run: () => this.print() },
    ], { modal: true });
    this.closePrompt = () => {
      unregister();
      this.closePrompt = null;
      this.prompt.set(null);
    };
    this.focusLater(() => this.promptPanel()?.nativeElement.focus());
  }

  /** Still due or overpaid: says so now instead of after a save. The server checks it again when it posts. */
  private paidExactly(): boolean {
    if (!this.notNegative()) return false;
    const due = this.due()!;
    if (due.isZero()) return true;
    const short = due.compare(Decimal.ZERO) > 0;
    if (short && this.content().restOnUdhaar) return true;
    const code = short ? 'BILL_STOP_DUE' : 'BILL_STOP_OVERPAID';
    this.screenMessages.set([
      this.text(code, { amount: money(due.abs().toNumber()) }),
      ...(short && this.canGive && this.content().partyId !== null ? [this.text('BILL_UDHAAR_HINT', { key: BILL_KEYS.udhaar })] : []),
    ]);
    this.focusLater(() => this.payments().focusFirst());
    return false;
  }

  /** Above the customer's limit: said now instead of after a save. Nobody can go over it at the counter. */
  private withinLimit(): boolean {
    const a = this.accountView();
    if (!a?.over) return true;
    this.screenMessages.set([this.text('BILL_STOP_OVER_LIMIT', { after: a.after!.text, limit: a.limit, over: a.over })]);
    this.focusLater(() => this.payments().focusFirst());
    return false;
  }

  /** The confirm panel's line about the account; null when everything is paid now. */
  private udhaarText(): string | null {
    const due = this.due()!;
    if (!this.udhaar() || due.isZero()) return null;
    const a = this.accountView();
    const rest = money(due.toNumber());
    if (!a?.after) return this.text('BILL_ASK_UDHAAR_NO_ACCOUNT', { rest });
    // Nothing owed after it: the customer's credit pays the rest, also when it is just enough.
    return this.text(a.after.owes ? 'BILL_ASK_UDHAAR' : 'BILL_ASK_UDHAAR_CREDIT', { rest, after: a.after.text, limit: a.limit });
  }

  /** Old gold worth more than the pieces: neither a bill nor an estimate. */
  private notNegative(): boolean {
    const net = Decimal.from(this.bill()!.totals.netPayable)!;
    if (net.compare(Decimal.ZERO) >= 0) return true;
    this.screenMessages.set([this.text('BILL_STOP_OLD_GOLD', { amount: money(net.abs().toNumber()) })]);
    this.focusLater(() => void this.goTo('oldGold'));
    return false;
  }

  cancelPost() {
    this.closePrompt?.();
    this.focusLater(() => this.focusPost());
  }

  /** Second F9: save, compare with what the cashier saw, post. */
  async confirmPost() {
    if (!this.closePrompt) return;
    const seen = this.bill()!;
    this.closePrompt();
    await this.whileBusy('posting', async () => {
      const saved = await this.save(true); // moves the URL to the bill's id before anything is posted
      if (!saved) return;
      // Saving prices again, and posting compares only with that price: a change in between would go unseen.
      if (!samePrice(seen, saved)) {
        this.priceChanged(seen.totals.netPayable, saved.totals.netPayable);
        return;
      }
      await this.send(saved.id!, saved.rowVersion!, false);
    });
  }

  /**
   * Posts the draft. Without a clear answer the SAME post is sent again: the server posts a bill once and answers
   * `alreadyPosted` after that, which is a success here. Leaving the bill ends the repeats, not a post already sent.
   * @param doubt An earlier post had no answer: then only an answer about this bill counts as a refusal.
   */
  private async send(id: number, rowVersion: number, doubt: boolean) {
    const tried = await this.tryAgain(() => this.api.post(id, rowVersion),
      (failure, again) => !failure.unknown && (!(doubt || again) || [404, 409, 422].includes(failure.status)));
    if (!tried) return;
    if ('value' in tried) {
      this.showPosted(tried.value.bill);
    } else if (tried.refused) {
      this.unknown.set(null);
      this.postRefused(tried.failure);
    } else {
      this.setUnknown({ kind: 'post', id, rowVersion }, tried.failure);
    }
  }

  /**
   * Sends a write until it is answered, refused, or the last of `retryDelays` has passed. Between the tries the status
   * bar says which try is under way. Leaving the bill ends the tries (not a request already sent) and gives null.
   * @param refused Whether a failure is a real refusal; `again` = an earlier try of this write got no answer.
   */
  private async tryAgain<T>(call: () => Promise<T>, refused: (failure: ApiFailure, again: boolean) => boolean): Promise<Tried<T>> {
    const mine = this.shown;
    const of = this.retryDelays.length + 1;
    try {
      for (let attempt = 0; ; attempt++) {
        try {
          const value = await call();
          return mine === this.shown ? { value } : null;
        } catch (error) {
          if (mine !== this.shown) return null;
          const failure = failureOf(error);
          const no = refused(failure, attempt > 0);
          if (no || attempt >= this.retryDelays.length) return { failure, refused: no };
          this.tries.set({ n: attempt + 2, of });
          await new Promise((resolve) => setTimeout(resolve, this.retryDelays[attempt]));
          if (mine !== this.shown) return null;
        }
      }
    } finally {
      if (mine === this.shown) this.tries.set(null);
    }
  }

  setPaper(size: PaperSize) {
    this.paperSize.set(size);
    this.printer.setSize(size);
  }

  /**
   * Ctrl+P and the Print button. Prints only a bill stored as POSTED or VOID, and never by itself after a post. Each
   * call to the server is one more copy, so a call without an answer is NOT repeated: the cashier is told and may try
   * again (that try may say "Reprint, copy 2"; D18 "Printing").
   */
  async print(): Promise<void> {
    if (!this.canBill) return this.messages.showCode('BILL_PRINT_NOT_ALLOWED');
    if (this.printing()) return;
    if (this.unanswered() === 'post') return this.messages.showCode('BILL_PRINT_WAIT_POST');
    // Which copy would print, POSTED or VOID, is not known until the void is answered.
    if (this.unanswered() === 'void') return this.messages.showCode('BILL_PRINT_WAIT_VOID');
    if (!this.ready() || this.busy() === 'opening') return; // nothing on the screen yet to speak of
    const stored = this.stored();
    if (!this.printable() || !stored?.id) return this.messages.showCode('BILL_PRINT_POST_FIRST');
    // Posted before migration 113: the server refuses it too, before it counts a copy.
    if (!stored.seller) return this.messages.showCode('INVOICE_NO_SELLER_DETAILS', { no: stored.invoiceNo });

    const back = this.document.activeElement as HTMLElement | null;
    const mine = this.shown;
    this.printing.set(true); // before the load: a second Ctrl+P during it does nothing
    try {
      // The print page first: if its chunk can't load, nothing is printed and the server counts no copy.
      try {
        await this.printer.load();
      } catch {
        if (mine === this.shown) this.messages.showCode('BILL_PRINT_LOAD_FAILED');
        return;
      }
      // The cashier went on to the next bill during the load: never count a copy of the old one.
      if (mine !== this.shown) return;
      let data;
      try {
        data = await this.api.print(stored.id);
      } catch (error) {
        const failure = failureOf(error);
        if (failure.unknown) this.messages.showCode('BILL_PRINT_NO_ANSWER');
        else if (!this.messages.dispatchMany(failure.messages)) this.messages.showCode('BILL_PRINT_REFUSED');
        return;
      }
      // The cashier went on to the next bill meanwhile: don't throw a print dialog over it.
      if (mine !== this.shown) return;
      try {
        await this.printer.print(data, this.paperSize());
      } catch {
        // The copy is counted already: say so, so the next "Reprint, copy N+1" is no surprise.
        this.messages.showCode('BILL_PRINT_FAILED', { n: data.copyNo });
      }
    } finally {
      this.printing.set(false);
      // Focus back where it was (or the posted panel), so Alt+N still starts the next bill at once.
      if (mine === this.shown) this.focusLater(() => (back?.isConnected ? back : this.postedPanel()?.nativeElement)?.focus());
    }
  }

  // ------------------------------------------------------------------------------------------------ void

  /**
   * First F4 (or the Void button): the panel. A modal scope hides every other shortcut: only F4 confirms, Esc goes back,
   * Ctrl+P still prints (the bill as it is: POSTED until the void is done).
   */
  askVoid() {
    if (!this.mayVoid()) return;
    this.voidMessages.set([]);
    this.voidStop.set(null);
    this.todayIst.set(toDateOnly(new Date())!); // read again: the counter may have been open since yesterday
    this.voidOpen.set(true);
    void this.readVoidAccount();
    const unregister = this.registry.register([
      // Not awaited, like confirmPost: busy guards a second press. releaseFirst: the F4 that opened the panel is still
      // down, and holding it can never open and confirm in one go, even where repeats come without the `repeat` flag.
      { id: 'confirmVoid', label: 'VOID_CONFIRM', enabled: signal(true), shortcut: BILL_KEYS.void, releaseFirst: true,
        run: () => { void this.confirmVoid(); } },
      { id: 'cancelVoid', label: 'BILL_BACK', enabled: signal(true), shortcut: this.keys.cancel, run: () => this.cancelVoid() },
      { id: 'print', label: 'BILL_PRINT', enabled: signal(true), shortcut: BILL_KEYS.print, run: () => this.print() },
    ], { modal: true });
    this.closeVoid = () => {
      unregister();
      this.closeVoid = null;
      this.voidOpen.set(false);
      this.voidMessages.set([]);
    };
    this.focusLater(() => this.voidPanel()?.focusFirst());
  }

  /** What the void does to the customer's account (D24): read when the panel opens, and only for a bill with a rest on it. */
  private async readVoidAccount() {
    const bill = this.stored()!;
    const mine = this.shown;
    this.voidAccount.set(null);
    if (!bill.restOnUdhaar || bill.totals.paidTotal >= bill.totals.netPayable) return;
    try {
      const account = await this.api.onAccount(bill.id!);
      if (mine === this.shown) this.voidAccount.set(account);
    } catch {
      if (mine === this.shown) this.voidAccount.set('unknown');
    }
  }

  cancelVoid() {
    if (this.busy()) return; // a void on its way can't be taken back by Esc
    this.closeVoid?.();
    this.focusLater(() => this.postedPanel()?.nativeElement.focus());
  }

  /** The panel's Void button: a click is a deliberate second action, as a fresh press of the key is. */
  clickVoid() {
    void this.registry.run('confirmVoid');
  }

  /** Second F4: send the void, once. Enter never gets here. */
  async confirmVoid() {
    if (!this.closeVoid || this.busy()) return;
    const stored = this.stored();
    const input = this.voidPanel()?.request();
    if (!stored?.id || stored.rowVersion === null || !input) return;
    this.voidMessages.set([]);
    await this.whileBusy('voiding', () => this.sendVoid(stored.id!, { ...input, rowVersion: stored.rowVersion! }, false));
  }

  /**
   * Sends the void until it is answered, like a post: a lost answer is repeated with the SAME body. Ours already done →
   * `alreadyVoided`, a success. Someone else's → 409 INVOICE_ALREADY_VOIDED: a loud stop, never a success.
   * @param doubt An earlier try had no answer: then only an answer about this bill counts as a refusal.
   */
  private async sendVoid(id: number, body: VoidRequest, doubt: boolean) {
    const tried = await this.tryAgain(() => this.api.void(id, body),
      (failure, again) => !failure.unknown && (!(doubt || again) || [403, 404, 409, 422].includes(failure.status)));
    if (!tried) return;
    if ('value' in tried) {
      this.unknown.set(null);
      this.showVoided(tried.value.bill);
    } else if (tried.refused) {
      this.unknown.set(null);
      await this.voidRefused(id, tried.failure);
    } else {
      // The panel closes: its content is in `body`, and Alt+R sends exactly that again.
      this.closeVoid?.();
      this.setUnknown({ kind: 'void', id, body }, tried.failure);
    }
  }

  private showVoided(bill: InvoiceDto) {
    this.load(bill, 'Detail'); // closes the panel
    this.focusLater(() => this.postedPanel()?.nativeElement.focus());
  }

  private async voidRefused(id: number, failure: ApiFailure) {
    const already = failure.messages.find((m) => m.code === 'INVOICE_ALREADY_VOIDED');
    if (!already) {
      // In the panel at their fields; without a panel (a repeat after Alt+R) or without words, at the top of the bill.
      if (this.voidOpen() && failure.messages.length) this.voidMessages.set(failure.messages);
      else this.screenMessages.set(this.textsOf(failure));
      return;
    }
    // Someone else voided it first: show the bill as it is now, with the server's words ("Do not give money back again").
    const mine = this.shown;
    try {
      const bill = await this.api.get(id);
      if (mine !== this.shown) return;
      this.load(bill, 'Detail');
    } catch {
      if (mine !== this.shown) return;
      this.closeVoid?.();
    }
    this.voidStop.set(already.text);
    this.scrollToTop();
  }

  private showPosted(bill: InvoiceDto) {
    const change = this.change();
    this.load(bill, 'Detail');
    if (change && !change.short) this.given.set({ received: change.received, change: change.text });
    // The heading, not a button: a second Enter from the scanner must not clear the invoice number.
    this.focusLater(() => this.postedPanel()?.nativeElement.focus());
  }

  private postRefused(failure: ApiFailure) {
    const change = failure.messages.find((m) => m.code === 'BILL_PRICE_CHANGED');
    if (change) {
      this.priceChanged(Number(change.params?.['oldNet']), Number(change.params?.['newNet']));
      return;
    }
    void this.refused(failure, this.index());
    if (this.udhaar()) void this.readAccount(this.udhaarParty); // over the limit: what they owe has moved
    // Posting stops at the first bad tag; pricing names them all.
    if (failure.messages.some((m) => m.code === 'TAG_NOT_AVAILABLE')) this.pricer.refresh();
    if (failure.messages.some((m) => m.field === 'payments')) this.focusLater(() => this.payments().focusFirst());
  }

  /** Never posts again by itself: the cashier tells the customer, accepts and corrects the payment. */
  private priceChanged(oldNet: number, newNet: number) {
    this.priceChange.set({ oldNet, newNet });
    this.pricer.refresh();
    this.scrollToTop();
  }

  private acceptPrice() {
    this.priceChange.set(null);
    this.forgetHeldPrice();
    this.focusLater(() => this.payments().focusFirst());
  }

  // ------------------------------------------------------------------------------------------------ other actions

  /** One key for everything that got no answer. Nothing is awaited, as in hold(): `busy` and the scan queue guard it. */
  private retry() {
    const unknown = this.unknown();
    if (unknown?.kind === 'post') {
      void this.whileBusy('posting', () => this.send(unknown.id, unknown.rowVersion, true));
    } else if (unknown?.kind === 'void') {
      // The SAME void again: the server answers a repeat of ours with alreadyVoided, never a second refund.
      void this.whileBusy('voiding', () => this.sendVoid(unknown.id, unknown.body, true));
    } else if (unknown?.kind === 'saveNew' || unknown?.kind === 'saveCheck') {
      // Only the save is repeated, also after an F9: its confirm panel is closed, so posting is the cashier's next F9.
      void this.whileBusy('saving', async () => {
        const held = unknown.kind === 'saveNew' ? await this.saveNew(unknown.sent) : await this.checkSave(unknown.sent);
        if (held) this.notices.set([unknown.sent.forPost ? this.text('BILL_HELD_POST_NOW', { key: this.postKey }) : this.text('BILL_HELD')]);
      });
    } else if (unknown?.kind === 'estimate') {
      void this.whileBusy('estimating', () => this.sendEstimate(unknown.sent, unknown.paid));
    } else if (this.openFailed()) {
      if (this.id() === 'new') this.route('new', this.estimate());
      else void this.open(Number(this.id()));
    } else {
      if (this.noPrice()) this.pricer.refresh();
      if (this.scans.stopped()) void this.scans.retry();
    }
  }

  private async nextBill() {
    // Also from `new?estimate=42`: the next bill must not carry that estimate, nor bring it back on a reload.
    if (this.id() !== 'new' || this.estimate()) {
      await this.router.navigate(['/sales/bill', 'new']); // the unsaved-changes guard asks
      return;
    }
    if (await this.mayLeave()) this.startNew();
  }

  private async openHeld() {
    const ref = this.dialog.open<HeldBills, HeldBillsData, number>(HeldBills, {
      data: { currentId: this.billId(), canDelete: this.canBill },
      width: '900px', maxWidth: '95vw', autoFocus: false, restoreFocus: true, ariaLabel: this.text('HELD_TITLE'),
    });
    const id = await firstValueFrom(ref.afterClosed());
    if (id === undefined) return;
    if (this.id() !== String(id)) await this.router.navigate(['/sales/bill', id]); // the guard asks
    else if (await this.mayLeave()) void this.open(id);
  }

  async goTo(part: Part) {
    if (part === 'oldGold' && !this.goldOpen()) {
      this.goldOpen.set(true);
      await this.rendered();
    }
    this.parts.focusPart(this.parts.names.indexOf(part));
  }

  afterCustomer() {
    if (!this.linesPart.focusFirst()) this.payments().focusFirst();
  }

  jump(error: SummaryError) {
    if (error.part === 'customer') this.customer().focusField(error.field);
    else if (error.rowKey !== undefined) {
      const grid = error.part === 'lines' ? this.lines() : error.part === 'oldGold' ? this.gold() : this.payments();
      grid.focusCell(error.rowKey, error.field);
    }
  }

  // ------------------------------------------------------------------------------------------------ helpers

  private readonly scanPart: CfPart = {
    valid: signal(true), dirty: signal(false), errors: signal([]),
    describe: () => ({ waiting: this.scans.waiting() }),
    submit: () => true,
    focusFirst: () => this.focusScan(),
    focusLast: () => this.focusScan(),
  };
  private readonly linesPart = this.skipUnless(this.lines, () => this.lines().rows().length > 0);
  private readonly goldPart = this.skipUnless(this.gold, () => this.goldOpen());

  private focusScan(): boolean {
    const box = this.scanInput()?.nativeElement;
    box?.focus();
    return !!box;
  }

  /** The grid as a screen part that F6 passes over while there is nothing to go to. */
  private skipUnless(grid: () => CfGrid, usable: () => boolean): CfPart {
    return {
      valid: computed(() => grid().valid()), dirty: computed(() => grid().dirty()), errors: computed(() => grid().errors()),
      describe: () => grid().describe(),
      submit: () => grid().submit(),
      focusFirst: () => usable() && grid().focusFirst(),
      focusLast: () => usable() && grid().focusLast(),
    };
  }

  /** Locks the bill while it is being saved or posted, then gives the focus back if nothing else took it. */
  private async whileBusy(kind: 'saving' | 'posting' | 'voiding' | 'estimating', work: () => Promise<void>) {
    const before = this.document.activeElement as HTMLElement | null;
    const mine = (this.busyWork = {});
    this.busy.set(kind);
    try {
      await work();
    } finally {
      if (this.busyWork === mine) this.busy.set(null);
    }
    if (this.busyWork !== mine) return; // another bill is on the screen
    this.focusLater(() => {
      const now = this.document.activeElement;
      if (now && now !== this.document.body) return;
      // The confirm panel is gone after a refused post: the scan box then, so that no scan is typed into nowhere.
      if (before?.isConnected) before.focus();
      else this.focusScan();
    });
  }

  private setUnknown(unknown: Unknown, failure: ApiFailure) {
    this.unknown.set(unknown);
    this.unknownDetail.set(serverErrorText(failure));
    this.scrollToTop();
  }

  /** The banners about the whole bill sit at the top, away from a cashier who is in Payments. */
  private scrollToTop() {
    this.focusLater(() => (this.work().nativeElement.scrollTop = 0));
  }

  private text(code: string, params?: Record<string, unknown>): string {
    return this.messages.resolve(code, params).text;
  }

  private textsOf(failure: ApiFailure): string[] {
    return failure.unknown || !failure.messages.length
      ? [serverErrorText(failure) ?? this.text('BILL_NO_ANSWER')] : failure.messages.map((m) => m.text);
  }

  /** A message without its own place on the screen: with its field's name, and for PAN what to do about it. */
  private warningText(m: ApiMessage): string {
    if (m.code === 'PAN_REQUIRED') {
      return `${m.text} ${this.text(this.customerValue()['partyId'] == null ? 'BILL_PAN_WALK_IN' : 'BILL_PAN_PARTY')}`;
    }
    const field = BILL_CUSTOMER.fields.find((f) => f.name === m.field);
    return field ? `${this.text(field.label)}: ${m.text}` : m.text;
  }

  /** "Line 2" for a row, else the part's name. */
  private where(error: SummaryError): string {
    const label = this.text(PART_LABEL[error.part as Part]);
    if (error.rowKey === undefined) return label;
    const grid = error.part === 'lines' ? this.lines() : error.part === 'oldGold' ? this.gold() : this.payments();
    return `${label} ${keysOf(grid).indexOf(error.rowKey) + 1}`;
  }

  private rendered(): Promise<void> {
    return new Promise((resolve) => afterNextRender(() => resolve(), { injector: this.injector }));
  }

  private focusLater(focus: () => void) {
    afterNextRender(focus, { injector: this.injector });
  }
}

const PART_LABEL: Record<Part, string> = {
  scan: 'BILL_SCAN', customer: 'BILL_CUSTOMER', lines: 'BILL_LINES', oldGold: 'BILL_OLD_GOLD', payments: 'BILL_PAYMENTS',
};

const LEAVE_TEXT = { post: 'BILL_LEAVE_POST', void: 'BILL_LEAVE_VOID', save: 'BILL_LEAVE_SAVE', estimate: 'BILL_LEAVE_ESTIMATE' };

const isFKey = (key: string) => /^F\d+$/.test(key);
const fKeysFirst = (keys: readonly string[]) => [...keys.filter(isFKey), ...keys.filter((k) => !isFKey(k))];
const keysOf = (grid: CfGrid): RowKey[] => grid.rows().map((row) => grid.keyOf(row)!);
const money = (value: unknown): string => formatNumber(value, 2);
/** An instant as Indian time, dd/MM/yyyy HH:mm (audit times are shown in IST). */
const IST_TIME = new Intl.DateTimeFormat('en-GB', {
  timeZone: 'Asia/Kolkata', day: '2-digit', month: '2-digit', year: 'numeric', hour: '2-digit', minute: '2-digit', hour12: false,
});
const istTime = (iso: string): string => IST_TIME.format(new Date(iso)).replace(',', '');
