import { DatePipe, DecimalPipe, TitleCasePipe } from '@angular/common';
import { HttpClient, HttpErrorResponse } from '@angular/common/http';
import { Component, inject, input, signal } from '@angular/core';
import { takeUntilDestroyed, toObservable } from '@angular/core/rxjs-interop';
import { RouterLink } from '@angular/router';
import { catchError, EMPTY, Observable, switchMap } from 'rxjs';
import { describeCause, Failure } from './failure';
import { SessionEnded } from './session-ended';

interface OpenedFailure {
  failure: Failure;
  /** Null if it is no longer available. */
  message: {
    headers: { name: string; value: string }[];
    body: { size: number; format: 'json' | 'text' | 'binary'; text: string; isCut: boolean };
  } | null;
}

/** Longer than the server takes to notice that its database doesn't answer. */
const MILLISECONDS_TO_ANSWER = 10000;

/** Shows one failure with its message. */
@Component({
  selector: 'app-failure-details',
  imports: [DatePipe, DecimalPipe, RouterLink, TitleCasePipe],
  styleUrl: './failure-details.css',
  templateUrl: './failure-details.html',
})
export class FailureDetails {
  private readonly http = inject(HttpClient);
  private readonly sessionEnded = inject(SessionEnded);

  /** From the address. */
  readonly id = input.required<string>();

  /** Undefined until the first answer. */
  protected readonly opened = signal<OpenedFailure | undefined>(undefined);
  protected readonly problem = signal<string | undefined>(undefined);
  protected readonly describeCause = describeCause;

  constructor() {
    toObservable(this.id)
      .pipe(
        switchMap((id) => this.load(id)),
        takeUntilDestroyed(),
      )
      .subscribe((opened) => this.opened.set(opened));
  }

  private load(id: string): Observable<OpenedFailure> {
    this.opened.set(undefined);
    this.problem.set(undefined);
    return this.http
      .get<OpenedFailure>(`/api/failures/${id}`, { timeout: MILLISECONDS_TO_ANSWER })
      .pipe(
        catchError((error: HttpErrorResponse) => {
          if (error.status === 401) {
            this.sessionEnded.next();
          } else {
            this.problem.set(error.error?.detail ?? "Redeliver didn't answer as expected.");
          }
          return EMPTY;
        }),
      );
  }
}
