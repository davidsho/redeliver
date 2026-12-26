import {
  Component,
  DestroyRef,
  ElementRef,
  inject,
  Injector,
  input,
  signal,
  viewChild,
} from '@angular/core';
import { finalize } from 'rxjs';
import { Failure } from './failure';
import { keepFocus } from './keep-focus';
import { OpenedFailure } from './opened-failure';
import { Requests } from './requests';

const NO_ANSWER =
  "Redeliver didn't say whether it saved this. Check the failure's status before you try again.";

/** Discards the open failure, after asking for an optional reason, or reopens it if it was discarded. */
@Component({
  selector: 'app-discard',
  styleUrl: './discard.css',
  templateUrl: './discard.html',
})
export class Discard {
  private readonly requests = inject(Requests);
  private readonly opened = inject(OpenedFailure);
  private readonly injector = inject(Injector);
  private readonly destroyRef = inject(DestroyRef);
  private readonly reason = viewChild<ElementRef<HTMLElement>>('reason');
  private readonly start = viewChild<ElementRef<HTMLElement>>('start');

  readonly failure = input.required<Failure>();

  protected readonly isAsking = signal(false);
  protected readonly isSending = signal(false);
  protected readonly problem = signal<string | undefined>(undefined);

  protected ask(): void {
    this.problem.set(undefined);
    this.isAsking.set(true);
    this.keepFocus();
  }

  protected close(): void {
    this.isAsking.set(false);
    this.keepFocus();
  }

  protected discard(event: Event, reason: string): void {
    event.preventDefault();
    this.send('discard', { reason });
  }

  protected reopen(): void {
    this.send('reopen');
  }

  private send(action: 'discard' | 'reopen', details: object = {}): void {
    const { id, version } = this.failure();
    this.problem.set(undefined);
    this.isSending.set(true);
    this.requests
      .post(`/api/failures/${id}/${action}`, { version, ...details }, this.problem, {
        noAnswer: NO_ANSWER,
      })
      .pipe(
        finalize(() => {
          this.isSending.set(false);
          // Another failure can have been opened meanwhile.
          if (!this.destroyRef.destroyed) {
            this.keepFocus();
          }
          // Also after a problem, because someone else may have changed the failure.
          this.opened.reload();
        }),
      )
      // After a problem the form stays, so that the reason isn't lost.
      .subscribe(() => this.isAsking.set(false));
  }

  private keepFocus(): void {
    keepFocus(() => this.reason() ?? this.start(), this.injector);
  }
}
