import { computed, inject, Injectable, signal } from '@angular/core';
import { takeUntilDestroyed, toObservable } from '@angular/core/rxjs-interop';
import { EMPTY, exhaustMap, Observable, switchMap, timer } from 'rxjs';
import { CurrentView } from './current-view';
import { MILLISECONDS_BETWEEN_CHECKS } from './loaded-failures';
import { Requests } from './requests';

export interface Stream {
  name: string;
  /** How many messages it holds. */
  messages: number;
}

/** Every stream in the account, but only while the address asks for them. */
@Injectable()
export class AllStreams {
  private readonly requests = inject(Requests);
  private readonly view = inject(CurrentView);

  readonly isWanted = computed(() => this.view.address().streams === 'all');
  /** Undefined until the first answer, and while they aren't wanted. */
  readonly streams = signal<Stream[] | undefined>(undefined);
  readonly problem = signal<string | undefined>(undefined);

  constructor() {
    toObservable(this.isWanted)
      .pipe(
        switchMap((isWanted) => {
          this.streams.set(undefined);
          this.problem.set(undefined);
          return isWanted
            ? timer(0, MILLISECONDS_BETWEEN_CHECKS).pipe(
                exhaustMap((checks) => this.load(checks > 0)),
              )
            : EMPTY;
        }),
        takeUntilDestroyed(),
      )
      .subscribe((streams) => {
        this.problem.set(undefined);
        this.streams.set(streams);
      });
  }

  private load(isAutomatic: boolean): Observable<Stream[]> {
    return this.requests.get<Stream[]>('/api/streams', this.problem, { isAutomatic });
  }
}
