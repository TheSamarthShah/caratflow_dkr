import { afterNextRender, Component, computed, DestroyRef, ElementRef, inject, input, OnInit, output, signal } from '@angular/core';
import { MatButtonModule } from '@angular/material/button';
import { MatCheckboxModule } from '@angular/material/checkbox';
import { MatInputModule } from '@angular/material/input';
import { MatSelectModule } from '@angular/material/select';
import { ColumnFilter, Decimal, FieldDef, GridQuery, isOptionField, isValidDateOnly, storageOf } from '@cf/ui/core';
import { formatDateOnly, injectOptions, provideCfFormFieldDefaults } from '@cf/ui/editors';
import { CfTextPipe } from '@cf/ui/text';

type Op = ColumnFilter['op'];
export interface FilterChange {
  filter?: ColumnFilter;
  match: GridQuery['match'];
  close: boolean;
}

@Component({
  selector: 'cf-grid-filter',
  imports: [MatButtonModule, MatCheckboxModule, MatInputModule, MatSelectModule, CfTextPipe],
  // Outlined fields with a dynamic hint line (see provideCfFormFieldDefaults: kept out of the initial bundle).
  viewProviders: [provideCfFormFieldDefaults()],
  templateUrl: './grid-filter.html',
  styleUrl: './grid-filter.scss',
})
export class GridFilter implements OnInit {
  readonly field = input.required<FieldDef>();
  readonly initial = input<ColumnFilter>();
  readonly match = input.required<GridQuery['match']>();
  readonly server = input(false);
  readonly changed = output<FilterChange>();
  protected readonly operators = computed<Op[]>(() => {
    const f = this.field();
    if (f.options || isOptionField(f)) return ['in'];
    return this.date() || this.numeric() ? ['eq', 'ne', 'gt', 'lt', 'between', 'empty']
      : ['contains', 'startsWith', 'endsWith', 'eq', 'ne', 'between', 'empty'];
  });
  protected readonly date = computed(() => storageOf(this.field()) === 'date');
  protected readonly numeric = computed(() => !this.field().lookup && storageOf(this.field()) === 'number');
  protected readonly op = signal<Op>('eq');
  protected readonly any = signal(false);
  protected readonly first = signal('');
  protected readonly second = signal('');
  private readonly selected = signal<unknown[]>([]);
  private readonly options = injectOptions(computed(() => ({ def: this.field() })));
  protected readonly choices = computed(() => this.options().map(o => ({
    ...o, checked: this.selected().some(v => String(v) === String(o.code)),
  })));
  private timer?: ReturnType<typeof setTimeout>;

  constructor() {
    inject(DestroyRef).onDestroy(() => clearTimeout(this.timer));
    const host = inject<ElementRef<HTMLElement>>(ElementRef);
    // Lazy menu content only exists after render. Start typing immediately after Alt+Down.
    afterNextRender(() => {
      const panel = host.nativeElement;
      (panel.querySelector<HTMLInputElement>('input[matInput]') ?? panel.querySelector<HTMLElement>('mat-select'))?.focus();
    });
  }

  ngOnInit() {
    const filter = this.initial();
    this.any.set(this.match() === 'any');
    this.op.set(filter?.op ?? this.operators()[0]);
    const display = (v: unknown) => this.date() ? formatDateOnly(v) : String(v ?? '');
    this.first.set(display(filter?.value));
    this.second.set(display(filter?.value2));
    if (Array.isArray(filter?.value)) this.selected.set(filter.value);
  }

  protected toggle(code: unknown, checked: boolean) {
    this.selected.update(values => checked ? [...values, code] : values.filter(v => String(v) !== String(code)));
  }

  private parse(text: string) {
    if (!text.trim()) return null;
    if (this.date()) {
      const iso = text.split('/').reverse().join('-');
      return isValidDateOnly(iso) ? iso : null;
    }
    if (!this.numeric()) return text;
    const number = text.replaceAll(',', '').trim();
    return /^[+-]?\d*(?:\.\d+)?$/.test(number) && Decimal.parse(number) ? number : null;
  }

  protected readonly draft = computed<ColumnFilter | null>(() => {
    const op = this.op();
    if (op === 'empty') return { op };
    if (op === 'in') return this.selected().length ? { op, value: this.selected() } : null;
    const value = this.parse(this.first());
    if (value === null) return null;
    if (op !== 'between') return { op, value };
    const value2 = this.parse(this.second());
    return value2 === null ? null : { op, value, value2 };
  });

  protected typing() {
    clearTimeout(this.timer);
    if (this.server()) this.timer = setTimeout(() => this.apply(false), 300);
  }

  protected apply(close = true, clear = false) {
    clearTimeout(this.timer);
    const filter = this.draft();
    if (!clear && !filter) return;
    this.changed.emit({ filter: clear ? undefined : filter!, match: this.any() ? 'any' : 'all', close });
  }
}
