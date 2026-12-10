export type MessageSeverity = 'SUCCESS' | 'INFO' | 'WARNING' | 'ERROR';
export type MessageDisplayType = 'TOAST' | 'DIALOG' | 'INLINE' | 'BANNER';

export interface ApiMessage {
  code: string;
  severity: MessageSeverity;
  displayType: MessageDisplayType;
  title?: string | null;
  text: string;
  field?: string | null;
  params?: Record<string, unknown> | null;
}

export interface PaginationMeta {
  page: number;
  pageSize: number;
  totalCount: number;
  totalPages: number;
}

export interface ApiResponse<T> {
  success: boolean;
  data: T | null;
  messages: ApiMessage[];
  pagination?: PaginationMeta | null;
  traceId: string;
  timestamp: string;
}

export interface ClientMessageItem {
  severity: MessageSeverity;
  displayType: MessageDisplayType;
  title?: string | null;
  text: string;
}

export interface ClientMessageBundle {
  lang: string;
  version: string;
  messages: Record<string, ClientMessageItem>;
}