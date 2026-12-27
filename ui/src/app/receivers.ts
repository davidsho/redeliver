import { Component, computed, inject, input, signal } from '@angular/core';
import { takeUntilDestroyed, toObservable } from '@angular/core/rxjs-interop';
import { map, startWith, Subject, switchMap } from 'rxjs';
import { Requests } from './requests';

/** A stream that would store the message, and those of its consumers that would receive it. */
interface Receiver {
  stream: string;
  consumers: string[];
}

/** Who would receive a message if it were sent now. */
@Component({
  selector: 'app-receivers',
  templateUrl: './receivers.html',
})
export class Receivers {
  private readonly requests = inject(Requests);

  /** The address in the API that says who. */
  readonly url = input.required<string>();
  /** Undefined until the answer for this address. */
  protected readonly receivers = signal<Receiver[] | undefined>(undefined);
  protected readonly problem = signal<string | undefined>(undefined);
  /** Whether it shows them, or why it can't. */
  readonly isAnswered = computed(() => (this.receivers() ?? this.problem()) !== undefined);

  private readonly reloads = new Subject<void>();
  /** Whether Redeliver would refuse to send the message to this subject. */
  readonly isRefused = signal(false);
  /** Whether nobody would receive the message but those who are listening when it is sent. */
  readonly hasNoStream = computed(() => this.receivers()?.length === 0);

  constructor() {
    toObservable(this.url)
      .pipe(
        switchMap((url) =>
          this.reloads.pipe(
            startWith(undefined),
            map(() => url),
          ),
        ),
        switchMap((url) => {
          this.receivers.set(undefined);
          this.problem.set(undefined);
          this.isRefused.set(false);
          return this.requests.get<Receiver[]>(url, this.problem, { isRefused: this.isRefused });
        }),
        takeUntilDestroyed(),
      )
      .subscribe((receivers) => this.receivers.set(receivers));
  }

  /** Asks again, because the streams have changed. */
  reload(): void {
    this.reloads.next();
  }
}
