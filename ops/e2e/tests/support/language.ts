import { Page } from '@playwright/test';
import { Desk, expect } from './fixtures';

export const LANG_LABEL = { en: 'Language', hi: 'भाषा', gu: 'ભાષા' } as const;
export type Lang = keyof typeof LANG_LABEL;

/** The texts of `lang` are in place: the language box is labelled in that language, the page says its language. */
export async function inLanguage(page: Page, lang: Lang) {
  await expect(page.locator('html')).toHaveAttribute('lang', lang);
  await expect(page.locator('[data-cf-field=language]')).toHaveAttribute('aria-label', LANG_LABEL[lang]);
}

/** The language picker in the top bar (signed in). */
export async function switchTo(d: Desk, lang: Lang) {
  await d.page.locator('select[data-cf-field=language]').selectOption(lang);
  await inLanguage(d.page, lang);
}

