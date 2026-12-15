import { JsonPipe } from '@angular/common';
import {
  afterNextRender,
  ChangeDetectionStrategy,
  Component,
  computed,
  DestroyRef,
  effect,
  ElementRef,
  inject,
  Injector,
  signal,
  untracked,
  viewChild,
} from '@angular/core';
import { MatButton } from '@angular/material/button';
import { MatButtonToggle, MatButtonToggleGroup } from '@angular/material/button-toggle';
import { ScreenAction, ScreenActionRegistry } from '@cf/ui/actions';
import {
  CF_KEYMAP,
  CfFormApi,
  CfScreenError,
  CfScreenParts,
  CfScreenTemplate,
  EntityDef,
  FieldMessage,
  Mode,
  toDateOnly,
} from '@cf/ui/core';
import { CfForm } from '@cf/ui/form';
import { MessageService } from '../../../core/services/message.service';
import { MsgPipe } from '../../../shared/pipes/msg.pipe';
import { DraftStore, ScreenDraft } from './draft-store';
import { TAG_DETAILS_ENTITY, TAG_DETAILS_LAYOUT, TAG_HEADER_ENTITY, TAG_HEADER_LAYOUT } from './tag.entity';

type Row = Record<string, unknown>;
type PartName = 'header' | 'details';

/** The simulated server rejects heavier tags, to exercise INLINE server errors. */
const MAX_GROSS_WT = 1000;
const DRAFT_DEBOUNCE_MS = 1000;

const SAMPLE_HEADER: Row = {
  id: 101,
  tagNo: 'GR-000101',
  tagDate: '2026-12-01',
  partyId: 2,
  partyName: 'Mahalaxmi Jewellers', // records arrive WITH display text: no lookup call on load
  partyPhone: '9825000002',
  stateCode: '27',
  category: 'GOLD',
  // Sent back exactly as received: never parsed into a Date (microseconds would be lost).
  updatedAt: '2026-12-01T06:30:12.123456+00:00',
};
const SAMPLE_DETAILS: Row = {
  tagId: 101, grossWt: 12.345, stoneWt: 0.45, netWt: 11.895, purity: 91.6, fineWt: 10.896,
  huid: 'AB12CD', stoneTypes: ['CZ'], costCode: 'KXR-77', receivedAt: null, remarks: '',
};

/**
 * /dev/tag-playground: a mini DOCUMENT TEMPLATE (docs/cf-ui-design.md §6a).
 *
 * The forms are presenters. This template is the container: it owns mode, the Save / Cancel / F6
 * ScreenActions, saving one combined payload, routing server messages to each part, focus between
 * parts and a local draft. CfScreenParts does the cross-part bookkeeping.
 */
@Component({
  selector: 'app-form-playground',
  imports: [CfForm, MatButton, MatButtonToggleGroup, MatButtonToggle, MsgPipe, JsonPipe],
  templateUrl: './form-playground.html',
  styleUrl: './form-playground.scss',
  changeDetection: ChangeDetectionStrategy.OnPush,
})
export class FormPlayground implements CfScreenTemplate {
  private readonly messageService = inject(MessageService);
  private readonly injector = inject(Injector);
  protected readonly registry = inject(ScreenActionRegistry);
  protected readonly keymap = inject(CF_KEYMAP);

  protected readonly headerEntity = TAG_HEADER_ENTITY;
  protected readonly headerLayout = TAG_HEADER_LAYOUT;
  protected readonly detailsEntity = TAG_DETAILS_ENTITY;
  protected readonly detailsLayout = TAG_DETAILS_LAYOUT;
  protected readonly modes: readonly Mode[] = ['Add', 'Edit', 'Copy', 'Detail'];

  // ---------------------------------------------------------------- state owned by the TEMPLATE
  // mode and initial always change TOGETHER (one reset per form, never a half-switched state).
  protected readonly mode = signal<Mode>('Add');
  protected readonly headerInitial = signal<Row>(this.newHeader());
  protected readonly detailsInitial = signal<Row>({});
  protected readonly headerValue = signal<Row>({});
  protected readonly detailsValue = signal<Row>({});
  protected readonly headerMessages = signal<readonly FieldMessage[]>([]);
  protected readonly detailsMessages = signal<readonly FieldMessage[]>([]);
  /** Messages for the whole screen (toasts, unknown paths) after routing. */
  protected readonly screenMessages = signal<readonly FieldMessage[]>([]);
  protected readonly lastPayload = signal<unknown>(null);
  protected readonly lastSaved = signal<{ header: Row; details: Row } | null>(null);
  protected readonly saving = signal(false);

  // ---------------------------------------------------------------- parts
  // viewChild.required: signal queries. CfScreenParts reads them lazily, so creating it here is safe.
  private readonly header = viewChild.required<CfForm>('header');
  private readonly details = viewChild.required<CfForm>('details');
  private readonly saveButton = viewChild.required('saveButton', { read: ElementRef<HTMLButtonElement> });
  protected readonly parts = new CfScreenParts<PartName>({ header: this.header, details: this.details });
  /** The part that has focus (F6 moves on from here). */
  private readonly currentPart = signal<PartName | null>(null);
  /**
   * True after the first render. Before that a viewChild may already hold the cf-form instance while its
   * inputs are not bound yet: reading its state then throws NG0950 ("required input ... no value yet").
   * So the template and the autosave effect read `parts.*` only once this is true.
   */
  protected readonly viewReady = signal(false);

  // ---------------------------------------------------------------- draft
  private readonly drafts = new DraftStore('cf.dev.formPlayground.draft');
  /** A draft found at startup, offered to the user (never restored silently). */
  protected readonly draftOffer = signal<ScreenDraft | null>(this.drafts.load());
  private draftTimer: ReturnType<typeof setTimeout> | undefined;

  private readonly actionList: ScreenAction[] = [
    {
      id: 'save',
      label: 'ACTION_SAVE',
      shortcut: this.keymap.save,
      enabled: computed(() => this.mode() !== 'Detail' && !this.saving()),
      run: () => this.save(),
    },
    {
      id: 'cancel',
      label: 'ACTION_CANCEL',
      shortcut: this.keymap.cancel,
      enabled: computed(() => this.mode() !== 'Detail'),
      run: () => this.cancel(),
    },
    {
      id: 'nextPart',
      label: 'ACTION_NEXT_PART',
      shortcut: this.keymap.nextPart,
      enabled: signal(true),
      run: () => {
        this.parts.focusNext(this.currentPart());
      },
    },
    {
      id: 'prevPart',
      label: 'ACTION_PREV_PART',
      shortcut: this.keymap.prevPart,
      enabled: signal(true),
      run: () => {
        this.parts.focusPrev(this.currentPart());
      },
    },
    // Alt+1 / Alt+2: jump straight to a part.
    ...this.parts.names.map<ScreenAction>((_, i) => ({
      id: `part${i + 1}`,
      label: 'ACTION_GO_TO_PART',
      shortcut: this.keymap.parts[i],
      enabled: signal(true),
      run: () => {
        this.parts.focusPart(i);
      },
    })),
  ];
  /** CfScreenTemplate: the actions an AI agent may see (it runs them through ScreenActionRegistry). */
  readonly actions = this.actionList.map((a) => a.id);

  constructor() {
    const destroyRef = inject(DestroyRef);
    this.registry.register(this.actionList, { destroyRef });
    // afterNextRender: runs once, after Angular has created AND bound the whole view (all cf-form inputs set).
    afterNextRender(() => this.viewReady.set(true));

    // Draft autosave: debounced, only for real unsaved work, never in Detail.
    effect(() => {
      const mode = this.mode();
      const values = { header: this.headerValue(), details: this.detailsValue() };
      const dirty = this.viewReady() && this.parts.dirty();
      untracked(() => this.scheduleDraft(mode, values, dirty));
    });
    destroyRef.onDestroy(() => clearTimeout(this.draftTimer));
  }

  // ---------------------------------------------------------------- CfScreenTemplate

  describe(): unknown {
    return {
      screen: 'dev.formPlayground',
      mode: this.mode(),
      valid: this.parts.valid(),
      parts: this.parts.describe(),
      actions: this.actions,
    };
  }

  // ---------------------------------------------------------------- template events

  protected switchMode(mode: Mode): void {
    this.clearMessages();
    const saved = this.lastSaved();
    if (mode === 'Add') this.load(mode, this.newHeader(), {});
    else this.load(mode, saved?.header ?? SAMPLE_HEADER, saved?.details ?? SAMPLE_DETAILS);
  }

  protected onPartFocus(part: PartName): void {
    this.currentPart.set(part);
  }

  /** Enter past the header's last field → first field of the details (docs §6a "focus between parts"). */
  protected headerDone(): void {
    this.parts.part('details').focusFirst();
  }

  /** Enter past the last detail field → the Save button, so the next Enter saves. */
  protected detailsDone(): void {
    this.saveButton().nativeElement.focus();
  }

  protected detailsBack(): void {
    this.parts.part('header').focusLast();
  }

  /** Error summary: Enter/click jumps to the field. */
  protected goToError(error: CfScreenError): void {
    this.form(error.part as PartName).focusField(error.field);
  }

  /** Dev: pretend an AI read a supplier's packing slip. Values stay marked until a person confirms them. */
  protected aiFill(): void {
    this.form('details').set({ grossWt: '15.120', stoneWt: '0.320', purity: 91.6, huid: 'HM45ZQ' }, 'ai');
  }

  /** Dev: pretend the weighing scale sent a stable reading. */
  protected scaleRead(): void {
    this.form('details').set({ grossWt: '10.482' }, 'scale');
  }

  /** Dev: a server answer with INLINE errors for both parts plus one screen-level message. */
  protected simulateServerErrors(): void {
    this.applyServerMessages([
      this.inline('header.tag_no', 'DEV_TAG_NO_TAKEN'),
      this.inline('details.gross_wt', 'DEV_GROSS_WT_LIMIT', { max: MAX_GROSS_WT }),
      this.inline('details.huid', 'DEV_HUID_IN_USE'),
      { ...this.text('DEV_SAVE_REJECTED'), displayType: 'BANNER' },
    ]);
    this.parts.focusFirstInvalid();
  }

  protected restoreDraft(): void {
    const draft = this.draftOffer();
    this.draftOffer.set(null);
    if (!draft) return;
    this.load(draft.mode, draft.base['header'] ?? {}, draft.base['details'] ?? {});
    // The forms reset in their own effects during the next render; apply the edits after that.
    afterNextRender(
      () => {
        // 'system': a restore writes back what this same screen held, incl. read-only / lookup-filled fields.
        this.form('header').set(draft.values['header'] ?? {}, 'system');
        this.form('details').set(draft.values['details'] ?? {}, 'system');
      },
      { injector: this.injector },
    );
  }

  protected discardDraft(): void {
    this.draftOffer.set(null);
    this.drafts.clear();
  }

  // ---------------------------------------------------------------- actions

  private async save(): Promise<void> {
    this.clearMessages();
    if (!this.parts.submitAll()) {
      this.parts.focusFirstInvalid();
      return;
    }
    const payload = this.parts.saveObj(); // { header: {...}, details: {...} }: ONE request per document
    this.lastPayload.set(payload);
    console.info('[form-playground] save payload', payload);

    this.saving.set(true);
    try {
      const result = await this.fakeServerSave(payload.header as Row, payload.details as Row);
      if (!result.ok) {
        this.applyServerMessages(result.messages);
        this.parts.focusFirstInvalid();
        return;
      }
      clearTimeout(this.draftTimer);
      this.drafts.clear(); // saved: the draft is obsolete
      this.lastSaved.set(result.saved);
      this.load('Edit', result.saved.header, result.saved.details); // Save & Stay: new key + row version
    } finally {
      this.saving.set(false);
    }
  }

  /** Back to what this mode started from. */
  private cancel(): void {
    this.clearMessages();
    this.load(this.mode(), this.headerInitial(), this.detailsInitial());
  }

  // ---------------------------------------------------------------- helpers

  /** mode + initial of EVERY part change together. A fresh object makes each form reset, even for the same data. */
  private load(mode: Mode, header: Row, details: Row): void {
    this.headerInitial.set({ ...header });
    this.detailsInitial.set({ ...details });
    this.mode.set(mode);
  }

  private form(name: PartName): CfFormApi {
    return this.parts.part(name) as CfFormApi;
  }

  private applyServerMessages(messages: readonly FieldMessage[]): void {
    const routed = this.parts.routeMessages(messages);
    this.headerMessages.set(routed.parts['header'] ?? []);
    this.detailsMessages.set(routed.parts['details'] ?? []);
    this.screenMessages.set(routed.screen);
  }

  private clearMessages(): void {
    this.headerMessages.set([]);
    this.detailsMessages.set([]);
    this.screenMessages.set([]);
  }

  private text(code: string, params?: Record<string, unknown>): FieldMessage {
    const m = this.messageService.resolve(code, params);
    return { code: m.code, text: m.text };
  }

  private inline(field: string, code: string, params?: Record<string, unknown>): FieldMessage {
    return { ...this.text(code, params), field, displayType: 'INLINE' };
  }

  private scheduleDraft(mode: Mode, values: Record<PartName, Row>, dirty: boolean): void {
    clearTimeout(this.draftTimer);
    if (mode === 'Detail' || !dirty) return;
    this.draftTimer = setTimeout(() => {
      this.drafts.save({
        version: 1,
        savedAt: new Date().toISOString(),
        mode,
        base: { header: this.headerInitial(), details: this.detailsInitial() },
        // Secret fields (cost code) never go to localStorage: anyone at this PC could read them.
        values: {
          header: withoutSecrets(TAG_HEADER_ENTITY, values.header),
          details: withoutSecrets(TAG_DETAILS_ENTITY, values.details),
        },
      });
    }, DRAFT_DEBOUNCE_MS);
  }

  private newHeader(): Row {
    // toDateOnly: local calendar date as 'YYYY-MM-DD' (toISOString() would give yesterday before 05:30 IST).
    return { tagDate: toDateOnly(new Date()) };
  }

  /** Stand-in for POST/PUT /api/tags: the real server recomputes netWt/fineWt and saves both parts in ONE transaction. */
  private async fakeServerSave(
    header: Row,
    details: Row,
  ): Promise<{ ok: true; saved: { header: Row; details: Row } } | { ok: false; messages: FieldMessage[] }> {
    await new Promise((resolve) => setTimeout(resolve, 300));
    if (Number(details['grossWt']) > MAX_GROSS_WT) {
      return { ok: false, messages: [this.inline('details.gross_wt', 'DEV_GROSS_WT_LIMIT', { max: MAX_GROSS_WT })] };
    }
    const id = header['id'] ?? Math.floor(1000 + Math.random() * 9000);
    return {
      ok: true,
      saved: {
        header: { ...header, id, updatedAt: new Date().toISOString() }, // audit timestamp, not a business date
        details: { ...details, tagId: id },
      },
    };
  }
}

function withoutSecrets(entity: EntityDef, value: Row): Row {
  const secret = new Set(entity.fields.filter((f) => f.secret).map((f) => f.name));
  return Object.fromEntries(Object.entries(value).filter(([k]) => !secret.has(k)));
}
