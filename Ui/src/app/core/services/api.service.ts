import { HttpClient, HttpParams } from '@angular/common/http';
import { Injectable, inject } from '@angular/core';
import { Observable, tap } from 'rxjs';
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

  post<TResponse, TBody = unknown>(
    endpoint: string,
    body: TBody
  ): Observable<ApiResponse<TResponse>> {
    return this.http
      .post<ApiResponse<TResponse>>(`${this.baseUrl}/${endpoint}`, body)
      .pipe(tap((res) => this.handleResponseMessages(res)));
  }

  private handleResponseMessages<T>(res: ApiResponse<T>): void {
    if (res.messages?.length) {
      this.messages.dispatchMany(res.messages);
    }
  }
}