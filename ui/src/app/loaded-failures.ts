import { computed, inject, Injectable, signal } from '@angular/core';
import { takeUntilDestroyed, toObservable } from '@angular/core/rxjs-interop';
import { exhaustMap, Observable, startWith, Subject, switchMap, tap, timer } from 'rxjs';
import { CurrentView } from './current-view';
import { Failure } from './failure';
import { Requests } from './requests';

interface Capture {
  state: 'starting' | 'running' | 'notRunning' | 'blockedByStream';
  stream: string | null;
}

interface FailurePage {
  capture: Capture;
  failures: Failure[];
  hasOlder: boolean;
  /** How many match, on all pages. */
  count: number;
  /** The last failure saved before this was read. */
  lastId: number;
}

interface Changes {
  capture: Capture;
  count: number;
  /** How many match that were saved since the page was read. */
  new: number;
}

/** The page must show that there are new failures within 5 seconds of NATS announcing them. */
export const MILLISECONDS_BETWEEN_CHECKS = 3000;

/**
 * The page of the list that the address asks for. New failures are only counted until someone asks for them, so that
 * the rows don't move while they are being read.
 */
@Injectable()
export class LoadedFailures {
  private readonly requests = inject(Requests);
  private readonly view = inject(CurrentView);
  private readonly reloads = new Subject<void>();
  private readonly changes = signal<Changes | undefined>(undefined);
  private readonly query = computed(
    () => {
      const address = this.view.address();
      const { stream, consumer, subject, from, until, status = 'open' } = address;
      // For messages it is a sequence.
      const before = address.view === 'failures' ? address.before : undefined;
      const values = { stream, consumer, subject, from, until, status, before };
      return Object.fromEntries(
        Object.entries(values).filter((entry): entry is [string, string] => !!entry[1]),
      );
    },
    { equal: (one, other) => JSON.stringify(one) === JSON.stringify(other) },
  );

  /** Undefined until the first answer for this address. */
  readonly page = signal<FailurePage | undefined>(undefined);
  readonly problem = signal<string | undefined>(undefined);
  readonly count = computed(() => this.changes()?.count ?? this.page()?.count);
  readonly capture = computed(() => this.changes()?.capture ?? this.page()?.capture);
  /** None on an older page, because they don't belong there. */
  readonly newCount = computed(() => (this.view.address().before ? 0 : (this.changes()?.new ?? 0)));

  constructor() {
    toObservable(this.query)
      .pipe(
        switchMap((query) => {
          this.page.set(undefined);
          this.changes.set(undefined);
          return this.reloads.pipe(
            startWith(undefined),
            switchMap(() => this.follow(query)),
          );
        }),
        takeUntilDestroyed(),
      )
      .subscribe(() => this.problem.set(undefined));
  }

  /** Lists the new ones too. */
  reload(): void {
    this.reloads.next();
  }

  private follow(query: Record<string, string>): Observable<unknown> {
    return timer(0, MILLISECONDS_BETWEEN_CHECKS).pipe(
      exhaustMap((checks) => {
        const page = this.page();
        return page && checks > 0
          ? this.check({ ...query, after: `${page.lastId}` })
          : this.load(query, checks > 0);
      }),
    );
  }

  private load(params: Record<string, string>, isAutomatic: boolean): Observable<FailurePage> {
    return this.requests
      .get<FailurePage>('/api/failures', this.problem, { params, isAutomatic })
      .pipe(
        tap((page) => {
          this.page.set(page);
          this.changes.set(undefined);
        }),
      );
  }

  private check(params: Record<string, string>): Observable<Changes> {
    return this.requests
      .get<Changes>('/api/failures/changes', this.problem, { params, isAutomatic: true })
      .pipe(tap((changes) => this.changes.set(changes)));
  }
}
