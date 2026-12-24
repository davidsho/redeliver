import { Component, computed, inject, input, signal } from '@angular/core';
import { takeUntilDestroyed, toObservable } from '@angular/core/rxjs-interop';
import { switchMap } from 'rxjs';
import { Requests } from './requests';

/** A stream that would store the message, and those of its consumers that would receive it. */
interface Receiver {
  stream: string;
  consumers: string[];
}

/** Who would receive a failure's message if it were sent again. */
@Component({
  selector: 'app-receivers',
  templateUrl: './receivers.html',
})
export class Receivers {
  private readonly requests = inject(Requests);

  readonly failureId = input.required<number>();
  /** Undefined until the answer for this failure. */
  protected readonly receivers = signal<Receiver[] | undefined>(undefined);
  protected readonly problem = signal<string | undefined>(undefined);
  /** Whether it shows them, or why it can't. */
  readonly isAnswered = computed(() => (this.receivers() ?? this.problem()) !== undefined);

  constructor() {
    toObservable(this.failureId)
      .pipe(
        switchMap((id) => {
          this.receivers.set(undefined);
          this.problem.set(undefined);
          return this.requests.get<Receiver[]>(`/api/failures/${id}/receivers`, this.problem);
        }),
        takeUntilDestroyed(),
      )
      .subscribe((receivers) => this.receivers.set(receivers));
  }
}
