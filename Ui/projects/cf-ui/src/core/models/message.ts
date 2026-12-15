/**
 * The library's view of a server message: only what the engine needs to show an
 * error under a field. Any app message type with these properties fits
 * (TypeScript compares shapes, not names), so the app passes its own messages straight in.
 */
export interface FieldMessage {
  code: string;
  /** Already-resolved text, shown as-is. */
  text: string;
  /** Field the message belongs to: the property name or its server name (e.g. 'gross_wt'). */
  field?: string | null;
  /** Only 'INLINE' messages are mapped to fields; the app handles toasts, dialogs, banners. */
  displayType?: string | null;
}
