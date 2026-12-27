import { DatePipe } from '@angular/common';
import { Component, inject, signal } from '@angular/core';
import { takeUntilDestroyed } from '@angular/core/rxjs-interop';
import { RouterLink } from '@angular/router';
import { exhaustMap, timer } from 'rxjs';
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

/** The newest bulk replays, so that anyone can find one after its page was closed. */
@Component({
  selector: 'app-bulk-replays',
  imports: [DatePipe, RouterLink],
  styleUrl: './bulk-replay.css',
  templateUrl: './bulk-replays.html',
})
export class BulkReplays {
  protected readonly states = STATES;
  protected readonly timeFormat = FULL_TIME_FORMAT;
  protected readonly jobs = signal<ListedJob[] | undefined>(undefined);
  protected readonly problem = signal<string | undefined>(undefined);

  constructor() {
    const requests = inject(Requests);
    timer(0, MILLISECONDS_BETWEEN_CHECKS)
      .pipe(
        exhaustMap((checks) =>
          requests.get<ListedJob[]>('/api/bulk-replays', this.problem, { isAutomatic: checks > 0 }),
        ),
        takeUntilDestroyed(),
      )
      .subscribe((jobs) => {
        this.problem.set(undefined);
        this.jobs.set(jobs);
      });
  }
}
