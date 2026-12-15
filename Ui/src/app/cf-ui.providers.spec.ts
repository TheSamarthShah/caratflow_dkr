import { provideHttpClient } from '@angular/common/http';
import { provideHttpClientTesting } from '@angular/common/http/testing';
import { TestBed } from '@angular/core/testing';
import { DateAdapter } from '@angular/material/core';
import { CF_ERROR_LOGGER, CF_TEXT_RESOLVER, CfRegistry, FieldDef } from '@cf/ui/core';
import { DateOnlyAdapter } from '@cf/ui/date';
import { beforeEach, describe, expect, it, vi } from 'vitest';
import { provideCfUi } from './cf-ui.providers';
import { ClientLogService } from './core/services/client-log.service';
import { MessageService } from './core/services/message.service';
import { HuidEditor } from './shared/editors/huid-editor/huid-editor';
import { cleanHuid } from './shared/editors/huid-editor/huid.validator';

describe('provideCfUi', () => {
  const logError = vi.fn();

  beforeEach(() => {
    logError.mockReset();
    TestBed.configureTestingModule({
      providers: [
        provideHttpClient(),
        provideHttpClientTesting(),
        // Stub: the real service hooks console.error and posts to the server.
        { provide: ClientLogService, useValue: { logError } },
        provideCfUi(),
      ],
    });
  });

  it('resolves library text through MessageService, with params', () => {
    TestBed.inject(MessageService).dictionary.set({
      FIELD_MAX: { severity: 'ERROR', displayType: 'INLINE', text: 'Max {{max}}' },
    });
    const resolve = TestBed.inject(CF_TEXT_RESOLVER);
    expect(resolve('FIELD_MAX', { max: 5 })).toBe('Max 5');
    expect(resolve('UNKNOWN_CODE')).toBe('UNKNOWN_CODE');
  });

  it('sends library errors to ClientLogService', () => {
    const err = new Error('boom');
    TestBed.inject(CF_ERROR_LOGGER)(err, 'cf-grid');
    expect(logError).toHaveBeenCalledWith(err, 'cf-grid');
  });

  it('installs the business-date adapter', () => {
    expect(TestBed.inject(DateAdapter)).toBeInstanceOf(DateOnlyAdapter);
  });

  it('registers the HUID editor (lazy) and validator next to the built-ins', async () => {
    const registry = TestBed.inject(CfRegistry);
    const huid: FieldDef = { name: 'huid', label: 'HUID', type: 'huid', storage: 'text', validators: ['huid'] };
    expect(await registry.editorFor(huid)!()).toBe(HuidEditor);
    expect(registry.editorFor({ name: 'n', label: 'N', type: 'number' })).toBeTruthy(); // built-ins still there
    const validate = registry.validators['huid'];
    expect(validate('AB12CD', huid)).toBeNull();
    expect(validate(null, huid)).toBeNull(); // empty is the 'required' rule's job
    expect(validate('AB12C', huid)).toEqual({ code: 'HUID_INVALID' });
    expect(validate('ab12cd', huid)).toEqual({ code: 'HUID_INVALID' });
  });

  it('cleans typed HUIDs: uppercase, A–Z/0–9 only, 6 characters', () => {
    expect(cleanHuid('ab-12 cd9')).toBe('AB12CD');
    expect(cleanHuid('')).toBe('');
  });
});
