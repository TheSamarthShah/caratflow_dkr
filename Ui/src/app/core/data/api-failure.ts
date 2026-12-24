import { ApiMessage } from '../models/api.model';
import { apiResponseOf } from './api-error';

/** A failed call, sorted by the one question that matters after a write: did the server refuse it, or don't we know? */
export interface ApiFailure {
  status: number;
  messages: readonly ApiMessage[];
  /**
   * No answer, a gateway error, or ANY 5xx, also one with our own error envelope: the write may have been committed
   * and only what came after it failed (posting reads the bill again after COMMIT).
   */
  unknown: boolean;
}

export function failureOf(error: unknown): ApiFailure {
  const response = apiResponseOf(error);
  const status = response?.status ?? 0;
  return { status, messages: response?.messages ?? [], unknown: status === 0 || status === 408 || status >= 500 };
}

/** The server failed and gave a trace id for support ("Tell support this number: …"). Null when there was no answer. */
export const serverErrorText = (failure: ApiFailure): string | null =>
  failure.messages.find((m) => m.code === 'INTERNAL_ERROR')?.text ?? null;
