import { DatePipe, formatDate, TitleCasePipe } from '@angular/common';
import { HttpClient, HttpErrorResponse } from '@angular/common/http';
import { Component, computed, inject, signal } from '@angular/core';
import { takeUntilDestroyed, toSignal } from '@angular/core/rxjs-interop';
import { ActivatedRoute, ParamMap, Router, RouterLink } from '@angular/router';
import { catchError, EMPTY, exhaustMap, map, Observable, switchMap, timer } from 'rxjs';
import { describeCause, Failure } from './failure';
import { SessionEnded } from './session-ended';

interface FailurePage {
  capture: {
    state: 'starting' | 'running' | 'notRunning' | 'blockedByStream';
    stream: string | null;
  };
  failures: Failure[];
  hasOlder: boolean;
}

/** What the address says to show. The server takes the same names. */
interface Address {
  stream?: string;
  consumer?: string;
  subject?: string;
  from?: string;
  until?: string;
  status?: string;
  /** Shows the failures older than the one with this ID, or the newest without it. */
  before?: string;
}

/** A failure must be in the list within 5 seconds of NATS announcing it. */
const MILLISECONDS_BETWEEN_REFRESHES = 3000;

/** Longer than the server takes to notice that its database doesn't answer. */
const MILLISECONDS_TO_ANSWER = 10000;

/** Lists the messages that consumers gave up on, newest first, and keeps the list up to date. */
@Component({
  selector: 'app-failures',
  imports: [DatePipe, RouterLink, TitleCasePipe],
  styleUrl: './failures.css',
  templateUrl: './failures.html',
})
export class FailureList {
  private readonly http = inject(HttpClient);
  private readonly router = inject(Router);
  private readonly sessionEnded = inject(SessionEnded);
  private readonly addresses = inject(ActivatedRoute).queryParamMap.pipe(map(readAddress));

  protected readonly address = toSignal(this.addresses, { requireSync: true });
  protected readonly isFiltered = computed(() => {
    const { stream, consumer, subject, from, until, status } = this.address();
    return [stream, consumer, subject, from, until, status].some((value) => value !== undefined);
  });

  /** Undefined until the first answer for this address. */
  protected readonly page = signal<FailurePage | undefined>(undefined);
  protected readonly problem = signal<string | undefined>(undefined);
  protected readonly describeCause = describeCause;
  protected readonly toLocalTime = toLocalTime;

  constructor() {
    this.addresses
      .pipe(
        switchMap((address) => {
          this.page.set(undefined);
          return timer(0, MILLISECONDS_BETWEEN_REFRESHES).pipe(
            exhaustMap((refreshes) => this.load(address, refreshes > 0)),
          );
        }),
        takeUntilDestroyed(),
      )
      .subscribe((page) => {
        this.problem.set(undefined);
        this.page.set(page);
      });
  }

  /** Puts the form in the address, which loads the list. Leaves out empty fields, and starts from the newest. */
  protected filter(event: Event): void {
    event.preventDefault();
    const form = new FormData(event.target as HTMLFormElement);
    const read = (name: string) => (form.get(name) as string).trim() || undefined;
    this.goTo({
      stream: read('stream'),
      consumer: read('consumer'),
      subject: read('subject'),
      from: toInstant(read('from')),
      until: toInstant(read('until')),
      status: read('status'),
    });
  }

  protected goTo(address: Address): void {
    this.router.navigate([], { queryParams: address });
  }

  /** The server doesn't count an automatic request as using the session, so that it can still end. */
  private load(address: Address, isAutomatic: boolean): Observable<FailurePage> {
    return this.http
      .get<FailurePage>('/api/failures', {
        params: { ...address },
        headers: isAutomatic ? { 'Redeliver-Automatic': 'true' } : {},
        timeout: MILLISECONDS_TO_ANSWER,
      })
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

/** Leaves out what is missing, and a time that isn't one, which the form couldn't show. */
function readAddress(params: ParamMap): Address {
  const values = {
    stream: params.get('stream'),
    consumer: params.get('consumer'),
    subject: params.get('subject'),
    from: toInstant(params.get('from')),
    until: toInstant(params.get('until')),
    status: params.get('status'),
    before: params.get('before'),
  };
  return Object.fromEntries(Object.entries(values).filter(([, value]) => value));
}

/** The address holds UTC, so that it means the same to someone in another time zone. */
function toInstant(time: string | null | undefined): string | undefined {
  const date = new Date(time ?? '');
  return Number.isNaN(date.getTime()) ? undefined : date.toISOString();
}

/** What a date and time field needs. */
function toLocalTime(instant: string | undefined): string {
  return instant ? formatDate(instant, "yyyy-MM-dd'T'HH:mm:ss", 'en-US') : '';
}
