import { Component, signal } from '@angular/core';
import { TestBed } from '@angular/core/testing';
import { describe, expect, it } from 'vitest';
import { CfBanner } from './banner/banner';
import { CfErrorItem, CfErrorSummary } from './error-summary/error-summary';

interface Err extends CfErrorItem { field: string }

@Component({
  imports: [CfBanner, CfErrorSummary],
  template: `
    <cf-banner kind="info" icon="history" heading="Unsaved bill found">
      from 10:42
      <button cfBannerActions class="restore">Restore</button>
    </cf-banner>
    <cf-error-summary [errors]="errors()" [messages]="messages()" (jump)="jumped.set($event)" />`,
})
class Host {
  readonly errors = signal<Err[]>([]);
  readonly messages = signal<string[]>([]);
  readonly jumped = signal<Err | null>(null);
}

async function setup() {
  const fixture = TestBed.createComponent(Host);
  await fixture.whenStable();
  return { fixture, host: fixture.componentInstance, el: fixture.nativeElement as HTMLElement };
}

describe('cf-banner', () => {
  it('renders kind, icon, heading, body and projected actions', async () => {
    const { el } = await setup();
    const banner = el.querySelector('cf-banner')!;
    expect(banner.getAttribute('role')).toBe('status');
    expect(banner.querySelector('.cf-banner')?.classList).toContain('cf-banner--info');
    expect(banner.querySelector('mat-icon')?.textContent?.trim()).toBe('history');
    expect(banner.querySelector('.cf-banner__title')?.textContent).toBe('Unsaved bill found');
    expect(banner.querySelector('.cf-banner__body')?.textContent).toContain('from 10:42');
    expect(banner.querySelector('.cf-banner__actions .restore')).not.toBeNull();
  });
});

describe('cf-error-summary', () => {
  it('renders nothing without errors', async () => {
    const { el } = await setup();
    expect(el.querySelector('cf-error-summary .cf-banner')).toBeNull();
  });

  it('counts errors and messages, lists "Context · Field: message", and emits the item on jump', async () => {
    const { el, host, fixture } = await setup();
    const making: Err = { field: 'making', label: 'Making / g', text: 'must be at least 0', context: 'Line 4' };
    host.errors.set([making, { field: 'pan', label: 'PAN', text: 'required' }]);
    host.messages.set(['Someone else changed this bill']);
    await fixture.whenStable();

    const summary = el.querySelector('cf-error-summary')!;
    expect(summary.querySelector('cf-banner')?.getAttribute('role')).toBe('alert');
    // The default CF_TEXT_RESOLVER returns the code: the title key got { count: 3 }.
    expect(summary.querySelector('.cf-banner__title')?.textContent).toBe('CF_ERRORS_TITLE');
    const links = [...summary.querySelectorAll<HTMLButtonElement>('.cf-banner__link')];
    expect(links.map((l) => l.textContent?.replace(/\s+/g, ' ').trim())).toEqual([
      'Line 4 · Making / g: must be at least 0',
      'PAN: required',
    ]);
    expect(summary.querySelector('.cf-error-summary__message')?.textContent).toBe('Someone else changed this bill');

    links[0].click();
    expect(host.jumped()).toBe(making);
  });
});
