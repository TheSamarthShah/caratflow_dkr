import { Component, signal } from '@angular/core';
import { TestBed } from '@angular/core/testing';
import { CF_TEXT_RESOLVER } from '@cf/ui/core';
import { describe, expect, it } from 'vitest';
import { CfTextPipe } from './cf-text.pipe';

describe('CfTextPipe', () => {
  it('falls back to the code itself when the app wires no resolver', () => {
    const pipe = TestBed.runInInjectionContext(() => new CfTextPipe());
    expect(pipe.transform('SAVE')).toBe('SAVE');
    expect(pipe.transform(null)).toBe('');
  });

  it('uses CF_TEXT_RESOLVER and re-resolves when the dictionary changes (impure)', async () => {
    const dict = signal<Record<string, string>>({ GREETING: 'Hello {{name}}' });
    TestBed.configureTestingModule({
      providers: [
        {
          provide: CF_TEXT_RESOLVER,
          useValue: (code: string, params?: Record<string, unknown>) =>
            (dict()[code] ?? code).replace('{{name}}', String(params?.['name'] ?? '')),
        },
      ],
    });

    @Component({ imports: [CfTextPipe], template: `{{ 'GREETING' | cfText: { name: 'Asha' } }}` })
    class Host {}

    const fixture = TestBed.createComponent(Host);
    await fixture.whenStable();
    expect(fixture.nativeElement.textContent).toBe('Hello Asha');

    dict.set({ GREETING: 'Namaste {{name}}' }); // e.g. language switched
    fixture.detectChanges();
    expect(fixture.nativeElement.textContent).toBe('Namaste Asha');
  });
});
