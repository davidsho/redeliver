import { HttpClient, HttpErrorResponse } from '@angular/common/http';
import { inject, Injectable, WritableSignal } from '@angular/core';
import { catchError, EMPTY, MonoTypeOperatorFunction, Observable, tap } from 'rxjs';
import { SessionEnded } from './session-ended';

/** Longer than the server takes to notice that its database doesn't answer. */
const MILLISECONDS_TO_ANSWER = 10000;

/** Sends requests to the server for someone who is signed in. */
@Injectable({ providedIn: 'root' })
export class Requests {
  private readonly http = inject(HttpClient);
  private readonly sessionEnded = inject(SessionEnded);

  /**
   * If it fails, says why in `problem`, or that the session has ended, and completes without a value. The server
   * doesn't count an automatic request as using the session, so that it can still end. Sets `isRefused` if trying
   * again wouldn't help.
   */
  get<T>(
    url: string,
    problem: WritableSignal<string | undefined>,
    {
      params,
      isAutomatic,
      isRefused,
    }: {
      params?: Record<string, string>;
      isAutomatic?: boolean;
      isRefused?: WritableSignal<boolean>;
    } = {},
  ): Observable<T> {
    const headers: Record<string, string> = isAutomatic ? { 'Redeliver-Automatic': 'true' } : {};
    return this.http
      .get<T>(url, { params, headers, timeout: MILLISECONDS_TO_ANSWER })
      .pipe(this.explain(problem, "Redeliver didn't answer as expected.", isRefused));
  }

  /**
   * Does the same for a change. If the server gives no reason, the problem is `noAnswer`. Sets `failedWith` to the
   * answer's status, or to 0 if there was none.
   */
  post<T>(
    url: string,
    body: object,
    problem: WritableSignal<string | undefined>,
    {
      timeout = MILLISECONDS_TO_ANSWER,
      noAnswer,
      failedWith,
    }: { timeout?: number; noAnswer: string; failedWith?: WritableSignal<number | undefined> },
  ): Observable<T> {
    return this.http.post<T>(url, body, { timeout }).pipe(
      tap({
        error: (error) => failedWith?.set(error instanceof HttpErrorResponse ? error.status : 0),
      }),
      this.explain(problem, noAnswer),
    );
  }

  private explain<T>(
    problem: WritableSignal<string | undefined>,
    noAnswer: string,
    isRefused?: WritableSignal<boolean>,
  ): MonoTypeOperatorFunction<T> {
    return catchError((error: HttpErrorResponse) => {
      isRefused?.set(error.status >= 400 && error.status < 500);
      if (error.status === 401) {
        this.sessionEnded.next();
      } else if (error.status === 403 && !error.error?.detail) {
        // The page offers only what the role allows, so an Admin has changed the role.
        this.sessionEnded.next();
        problem.set("Your role doesn't allow this any more.");
      } else {
        problem.set(error.error?.detail ?? noAnswer);
      }
      return EMPTY;
    });
  }
}
