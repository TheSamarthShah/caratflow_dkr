import { HttpClient, HttpContext, HttpParams } from '@angular/common/http';
import { Injectable, inject } from '@angular/core';
import { Observable, tap } from 'rxjs';
import { HANDLES_OWN_MESSAGES } from '../interceptors/handles-own-messages';
import { ApiResponse } from '../models/api.model';
import { MessageService } from './message.service';
import { environment } from '../../../environments/environment';

@Injectable({ providedIn: 'root' })
export class ApiService {
  private readonly http = inject(HttpClient);
  private readonly messages = inject(MessageService);
  private readonly baseUrl = environment.apiBaseUrl;

  get<T>(
    endpoint: string,
    params?: Record<string, string | number | boolean | null | undefined>
  ): Observable<ApiResponse<T>> {
    let httpParams = new HttpParams();
    if (params) {
      for (const [key, value] of Object.entries(params)) {
        if (value !== undefined && value !== null && value !== '') {
          httpParams = httpParams.set(key, String(value));
        }
      }
    }

    return this.http
      .get<ApiResponse<T>>(`${this.baseUrl}/${endpoint}`, { params: httpParams })
      .pipe(tap((res) => this.handleResponseMessages(res)));
  }

  /** `ownMessages`: the caller shows every failure message itself, so none of them also becomes a toast or dialog. */
  post<TResponse, TBody = unknown>(
    endpoint: string,
    body: TBody,
    options: { ownMessages?: boolean } = {}
  ): Observable<ApiResponse<TResponse>> {
    const context = new HttpContext().set(HANDLES_OWN_MESSAGES, options.ownMessages ?? false);
    return this.http
      .post<ApiResponse<TResponse>>(`${this.baseUrl}/${endpoint}`, body, { context })
      .pipe(tap((res) => this.handleResponseMessages(res)));
  }

  private handleResponseMessages<T>(res: ApiResponse<T>): void {
    if (res.messages?.length) {
      this.messages.dispatchMany(res.messages);
    }
  }
}