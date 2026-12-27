import { Component, computed, inject, signal } from '@angular/core';
import { takeUntilDestroyed, toObservable, toSignal } from '@angular/core/rxjs-interop';
import { ActivatedRoute, Router, RouterLink } from '@angular/router';
import { EMPTY, finalize, startWith, Subject, switchMap } from 'rxjs';
import { describeChoice } from './bulk-replay-job';
import { Receiver, ReceiverTable } from './receiver-table';
import { Requests } from './requests';
import { SignedInUser } from './signed-in-user';

interface Preview {
  /** How many would be sent, of which `willFail` have a subject that can't be sent to. */
  count: number;
  willFail: number;
  /** How many of them were sent before, without Redeliver learning whether they were stored. */
  maybeStored: number;
  /** How many more match, but have no message to send. */
  unavailable: number;
  /** Both are sent back, so that nothing starts that the user hasn't seen. */
  lastId: number;
  lastAuditId: number;
  receivers: Receiver[];
}

const FILTERS = ['stream', 'consumer', 'subject', 'from', 'until'];
const NO_ANSWER =
  "Redeliver didn't say whether it started. Look under Bulk replays before you try again.";
/** Something changed since the preview, so it has to be shown again. */
const PRECONDITION_FAILED = 412;

/** Shows an Operator what replaying every open failure that the address chooses would do, and starts it. */
@Component({
  selector: 'app-new-bulk-replay',
  imports: [ReceiverTable, RouterLink],
  styleUrl: './bulk-replay.css',
  templateUrl: './new-bulk-replay.html',
})
export class NewBulkReplay {
  private readonly requests = inject(Requests);
  private readonly router = inject(Router);
  private readonly params = toSignal(inject(ActivatedRoute).queryParams, { requireSync: true });
  private readonly reloads = new Subject<void>();
  private readonly failedWith = signal<number | undefined>(undefined);

  protected readonly highestRate = 50;
  /** Kept while the preview is loaded again. */
  protected readonly rate = signal(10);
  protected readonly canReplay = inject(SignedInUser).canReplayAndDiscard;
  protected readonly filter = computed<Record<string, string>>(() =>
    Object.fromEntries(Object.entries(this.params()).filter(([name]) => FILTERS.includes(name))),
  );
  protected readonly choice = computed(() => describeChoice(this.filter()));
  /** Undefined until the answer for this address. */
  protected readonly preview = signal<Preview | undefined>(undefined);
  protected readonly previewProblem = signal<string | undefined>(undefined);
  protected readonly startProblem = signal<string | undefined>(undefined);
  protected readonly isStarting = signal(false);

  constructor() {
    const wanted = computed(() => (this.canReplay() ? this.filter() : undefined));
    toObservable(wanted)
      .pipe(
        switchMap((params) =>
          this.reloads.pipe(
            startWith(undefined),
            switchMap(() => {
              this.preview.set(undefined);
              this.previewProblem.set(undefined);
              return params
                ? this.requests.get<Preview>('/api/bulk-replays/preview', this.previewProblem, {
                    params,
                  })
                : EMPTY;
            }),
          ),
        ),
        takeUntilDestroyed(),
      )
      .subscribe((preview) => this.preview.set(preview));
  }

  protected checkAgain(): void {
    this.startProblem.set(undefined);
    this.reloads.next();
  }

  protected start(event: Event, { lastId, lastAuditId }: Preview): void {
    event.preventDefault();
    this.isStarting.set(true);
    this.startProblem.set(undefined);
    this.failedWith.set(undefined);
    this.requests
      .post<{ id: number }>(
        `/api/bulk-replays?${new URLSearchParams(this.filter())}`,
        { rate: this.rate(), lastId, lastAuditId },
        this.startProblem,
        { noAnswer: NO_ANSWER, failedWith: this.failedWith },
      )
      .pipe(
        finalize(() => {
          this.isStarting.set(false);
          if (this.failedWith() === PRECONDITION_FAILED) {
            this.reloads.next();
          }
        }),
      )
      // Back then returns to the list of failures, and not to a preview of what has been sent.
      .subscribe(({ id }) => this.router.navigate(['/bulk-replays', id], { replaceUrl: true }));
  }
}
