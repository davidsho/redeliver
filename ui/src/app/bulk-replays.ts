import { DatePipe } from '@angular/common';
import { Component, computed, inject, signal } from '@angular/core';
import { takeUntilDestroyed, toObservable, toSignal } from '@angular/core/rxjs-interop';
import { ActivatedRoute, RouterLink } from '@angular/router';
import { exhaustMap, switchMap, timer } from 'rxjs';
import { State, STATES } from './bulk-replay-job';
import { MILLISECONDS_BETWEEN_CHECKS } from './loaded-failures';
import { Requests } from './requests';
import { FULL_TIME_FORMAT } from './time-format';

interface ListedJob {
  id: number;
  username: string;
  startedAt: string;
  state: State;
  total: number;
}

interface JobPage {
  bulkReplays: ListedJob[];
  hasOlder: boolean;
}

/** Every bulk replay that is still kept, newest first, so that anyone can find one after its page was closed. */
@Component({
  selector: 'app-bulk-replays',
  imports: [DatePipe, RouterLink],
  styleUrl: './bulk-replay.css',
  templateUrl: './bulk-replays.html',
})
export class BulkReplays {
  private readonly params = toSignal(inject(ActivatedRoute).queryParams, { requireSync: true });

  protected readonly states = STATES;
  protected readonly timeFormat = FULL_TIME_FORMAT;
  protected readonly before = computed<string | undefined>(() => this.params()['before']);
  /** Undefined until the first answer for this address. */
  protected readonly page = signal<JobPage | undefined>(undefined);
  protected readonly problem = signal<string | undefined>(undefined);

  constructor() {
    const requests = inject(Requests);
    toObservable(this.before)
      .pipe(
        switchMap((before) => {
          this.page.set(undefined);
          this.problem.set(undefined);
          return timer(0, MILLISECONDS_BETWEEN_CHECKS).pipe(
            exhaustMap((checks) =>
              requests.get<JobPage>('/api/bulk-replays', this.problem, {
                params: before ? { before } : {},
                isAutomatic: checks > 0,
              }),
            ),
          );
        }),
        takeUntilDestroyed(),
      )
      .subscribe((page) => {
        this.problem.set(undefined);
        this.page.set(page);
      });
  }
}
