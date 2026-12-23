import { ChangeDetectionStrategy, Component, computed, inject } from '@angular/core';
import { RouterLink } from '@angular/router';
import { Decimal, formatNumber } from '@cf/ui/core';
import { TodayRates } from '../../core/rates/today-rates';
import { MsgPipe } from '../../shared/pipes/msg.pipe';

/** One chip as shown. `value` null: no rate of today, so the chip asks for one. */
interface Chip {
  code: string;
  label: string;
  unit: string;
  value: string | null;
}

/** Gold is quoted per 10 g, silver per kg (how a counter reads them out). */
const TEN = Decimal.from(10)!;
const THOUSAND = Decimal.from(1000)!;

/** The time of day in India, 24-hour (the shop's clock, whatever the PC's time zone). */
const IST_TIME = new Intl.DateTimeFormat('en-IN', { timeZone: 'Asia/Kolkata', hour: '2-digit', minute: '2-digit', hourCycle: 'h23' });

/**
 * Today's rates in the top bar (M3, design system AppShell): 22K, 18K and silver. Display only, never read by a
 * bill. A purity without a rate that started today shows "Set today's rate" in the error colour, so nobody sells on
 * yesterday's rate without noticing. A click opens the rate screen. After a failed refresh every number carries
 * the time it was read at.
 */
@Component({
  selector: 'app-rate-chips',
  imports: [RouterLink, MsgPipe],
  templateUrl: './rate-chips.html',
  styleUrl: './rate-chips.scss',
  changeDetection: ChangeDetectionStrategy.OnPush,
})
export class RateChips {
  protected readonly rates = inject(TodayRates);

  protected readonly chips = computed<Chip[]>(() =>
    (this.rates.current()?.rates ?? []).map((r) => {
      const silver = r.metalType === 'SILVER';
      const perGram = Decimal.from(r.ratePerGram);
      // Exact (Decimal, no rounding): a rate has 4 decimals, so ×10 / ×1000 needs no more than it has.
      const quoted = perGram && r.startedToday ? perGram.times(silver ? THOUSAND : TEN) : null;
      return {
        code: r.purityCode,
        label: `RATE_CHIP_${r.purityCode}`,
        unit: silver ? 'RATE_CHIP_PER_KG' : 'RATE_CHIP_PER_10G',
        value: quoted ? formatNumber(quoted, quoted.fractionDigits()) : null,
      };
    }),
  );

  /** Set after a failed refresh: the time the numbers were read at (IST). */
  protected readonly asOf = computed(() => {
    const at = this.rates.current()?.at;
    return this.rates.stale() && at ? IST_TIME.format(new Date(at)) : null;
  });
}
