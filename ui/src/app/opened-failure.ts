import { computed, inject, Injectable, signal } from '@angular/core';
import { takeUntilDestroyed, toObservable } from '@angular/core/rxjs-interop';
import { EMPTY, startWith, Subject, switchMap } from 'rxjs';
import { CurrentView } from './current-view';
import { Failure } from './failure';
import { LoadedFailures } from './loaded-failures';
import { Content } from './message-content';
import { Requests } from './requests';

interface FailureWithMessage {
  failure: Failure;
  /** Null if it is no longer available. */
  message: Content | null;
}

/** The failure that the address asks for, and the ones next to it in the list. */
@Injectable()
export class OpenedFailure {
  private readonly requests = inject(Requests);
  private readonly view = inject(CurrentView);
  private readonly loaded = inject(LoadedFailures);
  private readonly reloads = new Subject<void>();

  readonly id = computed(() => {
    const { view, id } = this.view.address();
    return view === 'failures' ? id : undefined;
  });
  /** Undefined until the answer for this address. */
  readonly answer = signal<FailureWithMessage | undefined>(undefined);
  readonly problem = signal<string | undefined>(undefined);
  /** Undefined until it is known. */
  readonly subject = computed(() => {
    const failure = this.answer()?.failure;
    return failure && (failure.subject ?? 'Message no longer available');
  });
  readonly newer = computed(() => this.findNext(-1));
  readonly older = computed(() => this.findNext(1));
  /** Rises after each step, for the list to keep the failure in view. */
  readonly steps = signal(0);

  constructor() {
    toObservable(this.id)
      .pipe(
        switchMap((id) => {
          this.answer.set(undefined);
          this.problem.set(undefined);
          return id === undefined
            ? EMPTY
            : this.reloads.pipe(
                startWith(undefined),
                switchMap(() =>
                  this.requests.get<FailureWithMessage>(`/api/failures/${id}`, this.problem),
                ),
              );
        }),
        takeUntilDestroyed(),
      )
      .subscribe((answer) => {
        this.problem.set(undefined);
        this.answer.set(answer);
      });
  }

  /** Shows what has become of it, also in the list. Until then, both stay as they are. */
  reload(): void {
    this.reloads.next();
    this.loaded.reload();
  }

  /** Opens the failure if there is one. Back leaves out these steps. */
  async stepTo(id: number | undefined): Promise<void> {
    if (id !== undefined) {
      await this.view.goTo({ id }, { replace: true });
      this.steps.update((steps) => steps + 1);
    }
  }

  /** Goes by time if the open failure isn't on the loaded page, as when its link had another filter. */
  private findNext(by: 1 | -1): number | undefined {
    const listed = this.loaded.page()?.failures ?? [];
    const index = listed.findIndex(({ id }) => id === this.id());
    const opened = this.answer()?.failure;
    let next: Failure | undefined;
    if (index >= 0) {
      next = listed[index + by];
    } else if (opened) {
      next =
        by > 0
          ? listed.find((each) => isOlder(each, opened))
          : listed.filter((each) => isOlder(opened, each)).at(-1);
    }
    return next?.id;
  }
}

function isOlder(one: Failure, other: Failure): boolean {
  const difference = Date.parse(one.announcedAt) - Date.parse(other.announcedAt);
  return difference === 0 ? one.id < other.id : difference < 0;
}
