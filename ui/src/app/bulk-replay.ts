import { DatePipe } from '@angular/common';
import { Component, computed, effect, inject, signal } from '@angular/core';
import { takeUntilDestroyed, toObservable, toSignal } from '@angular/core/rxjs-interop';
import { Title } from '@angular/platform-browser';
import { ActivatedRoute, RouterLink } from '@angular/router';
import { exhaustMap, finalize, startWith, Subject, switchMap, timer } from 'rxjs';
import { Choice, describeChoice, State, STATES } from './bulk-replay-job';
import { MILLISECONDS_BETWEEN_CHECKS } from './loaded-failures';
import { Requests } from './requests';
import { SignedInUser } from './signed-in-user';
import { FULL_TIME_FORMAT } from './time-format';

/** A failure that wasn't confirmed, or that someone has to know something about. */
interface Item {
  position: number;
  failureId: number;
  isFailureKept: boolean;
  /** Null once the failure has been deleted. */
  subject: string | null;
  outcome: 'sent' | 'failed' | 'skipped';
  detail: string | null;
}

interface Job {
  id: number;
  username: string;
  startedAt: string;
  endedAt: string | null;
  rate: number;
  filter: Choice;
  state: State;
  /** Why it was interrupted, also if it was cancelled after that. */
  problem: string | null;
  total: number;
  sent: number;
  failed: number;
  skipped: number;
  remaining: number;
  items: Item[];
  hasMore: boolean;
}

const OUTCOMES = { sent: 'Sent', failed: 'Failed', skipped: 'Skipped' };
const NO_ANSWER =
  "Redeliver didn't say whether it cancelled this. If it still runs, try again shortly.";

/** How far a bulk replay is, and what it couldn't send. */
@Component({
  selector: 'app-bulk-replay',
  imports: [DatePipe, RouterLink],
  styleUrl: './bulk-replay.css',
  templateUrl: './bulk-replay.html',
})
export class BulkReplay {
  private readonly requests = inject(Requests);
  private readonly route = inject(ActivatedRoute);
  private readonly params = toSignal(this.route.params, { requireSync: true });
  private readonly queryParams = toSignal(this.route.queryParams, { requireSync: true });
  private readonly reloads = new Subject<void>();

  protected readonly states = STATES;
  protected readonly outcomes = OUTCOMES;
  protected readonly timeFormat = FULL_TIME_FORMAT;
  protected readonly id = computed<string>(() => this.params()['id']);
  /** The list starts after the item at this position. */
  protected readonly after = computed<string | undefined>(() => this.queryParams()['after']);
  /** Undefined until the first answer for this address. */
  protected readonly job = signal<Job | undefined>(undefined);
  protected readonly problem = signal<string | undefined>(undefined);
  protected readonly cancelProblem = signal<string | undefined>(undefined);
  protected readonly isCancelling = signal(false);
  protected readonly choice = computed(() => describeChoice(this.job()?.filter ?? {}));
  protected readonly canCancel = computed(
    () => this.mayCancel() && ['running', 'interrupted'].includes(this.job()?.state ?? ''),
  );
  private readonly mayCancel = inject(SignedInUser).canReplayAndDiscard;

  constructor() {
    const title = inject(Title);
    effect(() => title.setTitle(`Bulk replay ${this.id()} | Redeliver`));
    const query = computed(() => ({ id: this.id(), after: this.after() }), {
      equal: (one, other) => one.id === other.id && one.after === other.after,
    });
    toObservable(query)
      .pipe(
        switchMap(({ id, after }) => {
          this.job.set(undefined);
          this.problem.set(undefined);
          this.cancelProblem.set(undefined);
          return this.reloads.pipe(
            startWith(undefined),
            // Also once it has ended, because a message can still have been on its way.
            switchMap(() =>
              timer(0, MILLISECONDS_BETWEEN_CHECKS).pipe(
                exhaustMap((checks) =>
                  this.requests.get<Job>(`/api/bulk-replays/${id}`, this.problem, {
                    params: after ? { after } : {},
                    isAutomatic: checks > 0,
                  }),
                ),
              ),
            ),
          );
        }),
        takeUntilDestroyed(),
      )
      .subscribe((job) => {
        this.problem.set(undefined);
        this.job.set(job);
      });
  }

  protected cancel(): void {
    this.isCancelling.set(true);
    this.cancelProblem.set(undefined);
    this.requests
      .post(`/api/bulk-replays/${this.id()}/cancel`, {}, this.cancelProblem, {
        noAnswer: NO_ANSWER,
      })
      .pipe(
        finalize(() => {
          this.isCancelling.set(false);
          // Also after a problem, because it may have ended by itself.
          this.reloads.next();
        }),
      )
      .subscribe();
  }
}
