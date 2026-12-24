import { DatePipe } from '@angular/common';
import { HttpClient, HttpErrorResponse } from '@angular/common/http';
import { Component, inject, output, signal } from '@angular/core';
import { takeUntilDestroyed } from '@angular/core/rxjs-interop';
import { BehaviorSubject, catchError, EMPTY, exhaustMap, Observable, switchMap, timer } from 'rxjs';

interface Failure {
  id: number;
  kind: 'deliveryLimit' | 'terminated';
  stream: string;
  consumer: string;
  sequence: number;
  deliveries: number;
  reason: string | null;
  announcedAt: string;
  subject: string | null;
  isMessageAvailable: boolean;
}

interface FailurePage {
  capture: {
    state: 'starting' | 'running' | 'notRunning' | 'blockedByStream';
    stream: string | null;
  };
  failures: Failure[];
  hasOlder: boolean;
}

/** A failure must be in the list within 5 seconds of NATS announcing it. */
const MILLISECONDS_BETWEEN_REFRESHES = 3000;

/** Longer than the server takes to notice that its database doesn't answer. */
const MILLISECONDS_TO_ANSWER = 10000;

/** Lists the messages that consumers gave up on, newest first, and keeps the list up to date. */
@Component({
  selector: 'app-failures',
  imports: [DatePipe],
  styleUrl: './failures.css',
  templateUrl: './failures.html',
})
export class FailureList {
  private readonly http = inject(HttpClient);

  /** Shows the failures older than the one with this ID, or the newest if it is undefined. */
  protected readonly before = new BehaviorSubject<number | undefined>(undefined);

  readonly sessionEnded = output<void>();

  /** Undefined until the first answer. */
  protected readonly page = signal<FailurePage | undefined>(undefined);
  protected readonly problem = signal<string | undefined>(undefined);

  constructor() {
    this.before
      .pipe(
        switchMap((before) =>
          timer(0, MILLISECONDS_BETWEEN_REFRESHES).pipe(
            exhaustMap((refreshes) => this.load(before, refreshes > 0)),
          ),
        ),
        takeUntilDestroyed(),
      )
      .subscribe((page) => {
        this.problem.set(undefined);
        this.page.set(page);
      });
  }

  /** The server doesn't count an automatic request as using the session, so that it can still end. */
  private load(before: number | undefined, isAutomatic: boolean): Observable<FailurePage> {
    return this.http
      .get<FailurePage>('/api/failures', {
        params: before === undefined ? {} : { before },
        headers: isAutomatic ? { 'Redeliver-Automatic': 'true' } : {},
        timeout: MILLISECONDS_TO_ANSWER,
      })
      .pipe(
        catchError((error: HttpErrorResponse) => {
          if (error.status === 401) {
            this.sessionEnded.emit();
          } else {
            this.problem.set(error.error?.detail ?? "Redeliver didn't answer as expected.");
          }
          return EMPTY;
        }),
      );
  }
}
