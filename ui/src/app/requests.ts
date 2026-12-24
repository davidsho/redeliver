import { HttpClient, HttpErrorResponse } from '@angular/common/http';
import { inject, Injectable, WritableSignal } from '@angular/core';
import { catchError, EMPTY, Observable } from 'rxjs';
import { SessionEnded } from './session-ended';

/** Longer than the server takes to notice that its database doesn't answer. */
const MILLISECONDS_TO_ANSWER = 10000;

/** Reads from the server for someone who is signed in. */
@Injectable({ providedIn: 'root' })
export class Requests {
  private readonly http = inject(HttpClient);
  private readonly sessionEnded = inject(SessionEnded);

  /**
   * If it fails, says why in `problem`, or that the session has ended, and completes without a value. The server
   * doesn't count an automatic request as using the session, so that it can still end.
   */
  get<T>(
    url: string,
    problem: WritableSignal<string | undefined>,
    { params, isAutomatic }: { params?: Record<string, string>; isAutomatic?: boolean } = {},
  ): Observable<T> {
    const headers: Record<string, string> = isAutomatic ? { 'Redeliver-Automatic': 'true' } : {};
    return this.http.get<T>(url, { params, headers, timeout: MILLISECONDS_TO_ANSWER }).pipe(
      catchError((error: HttpErrorResponse) => {
        if (error.status === 401) {
          this.sessionEnded.next();
        } else {
          problem.set(error.error?.detail ?? "Redeliver didn't answer as expected.");
        }
        return EMPTY;
      }),
    );
  }
}
