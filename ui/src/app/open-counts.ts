import { inject, Injectable, signal } from '@angular/core';
import { takeUntilDestroyed } from '@angular/core/rxjs-interop';
import { exhaustMap, timer } from 'rxjs';
import { MILLISECONDS_BETWEEN_CHECKS } from './loaded-failures';
import { Requests } from './requests';

interface ConsumerFailures {
  stream: string;
  consumer: string;
  count: number;
}

/** How many open failures each consumer has, whatever the list is filtered by. Leaves out those without any. */
@Injectable()
export class OpenCounts {
  private readonly requests = inject(Requests);

  /** Undefined until the first answer. */
  readonly counts = signal<ConsumerFailures[] | undefined>(undefined);
  readonly problem = signal<string | undefined>(undefined);

  constructor() {
    timer(0, MILLISECONDS_BETWEEN_CHECKS)
      .pipe(
        exhaustMap((checks) =>
          this.requests.get<ConsumerFailures[]>('/api/failures/counts', this.problem, {
            isAutomatic: checks > 0,
          }),
        ),
        takeUntilDestroyed(),
      )
      .subscribe((counts) => {
        this.problem.set(undefined);
        this.counts.set(counts);
      });
  }
}
