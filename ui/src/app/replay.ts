import {
  afterNextRender,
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
import { OpenedFailure } from './opened-failure';
import { Receivers } from './receivers';
import { Requests } from './requests';

/** Where JetStream stored the message. */
export interface Stored {
  stream: string;
  sequence: number;
  /** False if Redeliver couldn't save that it was replayed. */
  isRecorded: boolean;
}

/** Longer than the server takes to say that JetStream didn't confirm the message. */
export const MILLISECONDS_TO_SEND = 20000;

const NO_ANSWER =
  "Redeliver didn't say what happened, so the message may or may not have been stored. Look for " +
  'it in its stream before you replay it again.';

/** Sends the open failure's message again, after showing who would receive it. */
@Component({
  selector: 'app-replay',
  imports: [Receivers],
  styleUrl: './replay.css',
  templateUrl: './replay.html',
})
export class Replay {
  private readonly requests = inject(Requests);
  private readonly opened = inject(OpenedFailure);
  private readonly injector = inject(Injector);
  private readonly destroyRef = inject(DestroyRef);
  private readonly heading = viewChild<ElementRef<HTMLElement>>('heading');
  private readonly start = viewChild<ElementRef<HTMLElement>>('start');

  readonly failure = input.required<Failure>();

  protected readonly isAsking = signal(false);
  protected readonly isSending = signal(false);
  protected readonly stored = signal<Stored | undefined>(undefined);
  protected readonly problem = signal<string | undefined>(undefined);

  protected ask(): void {
    this.stored.set(undefined);
    this.problem.set(undefined);
    this.isAsking.set(true);
    this.keepFocus();
  }

  protected close(): void {
    this.isAsking.set(false);
    this.keepFocus();
  }

  protected send(): void {
    const { id, version } = this.failure();
    this.isSending.set(true);
    this.requests
      .post<Stored>(`/api/failures/${id}/replay`, { version }, this.problem, {
        timeout: MILLISECONDS_TO_SEND,
        noAnswer: NO_ANSWER,
      })
      .pipe(
        finalize(() => {
          this.isSending.set(false);
          // Another failure can have been opened meanwhile.
          if (!this.destroyRef.destroyed) {
            this.close();
          }
          // Also after a problem, because the failure's version has changed, or someone else changed it.
          this.opened.reload();
        }),
      )
      .subscribe((stored) => this.stored.set(stored));
  }

  /** The button that had the focus is gone, so moves it to what took its place, unless the user went elsewhere. */
  private keepFocus(): void {
    afterNextRender(
      () => {
        if (document.activeElement === document.body) {
          (this.heading() ?? this.start())?.nativeElement.focus();
        }
      },
      { injector: this.injector },
    );
  }
}
