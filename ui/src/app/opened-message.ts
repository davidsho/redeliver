import { computed, inject, Injectable, signal } from '@angular/core';
import { takeUntilDestroyed, toObservable } from '@angular/core/rxjs-interop';
import { EMPTY, switchMap } from 'rxjs';
import { CurrentView } from './current-view';
import { LoadedMessages, StoredMessage, streamUrl } from './loaded-messages';
import { Content } from './message-content';
import { Requests } from './requests';

interface MessageWithContent {
  message: StoredMessage;
  content: Content;
}

/** The message of a stream that the address asks for, and the ones next to it in the list. */
@Injectable()
export class OpenedMessage {
  private readonly requests = inject(Requests);
  private readonly view = inject(CurrentView);
  private readonly loaded = inject(LoadedMessages);

  /** Its sequence. */
  readonly id = computed(() => {
    const { view, id } = this.view.address();
    return view === 'messages' ? id : undefined;
  });
  readonly url = computed(() => {
    const { stream } = this.view.address();
    return this.id() === undefined || !stream
      ? undefined
      : `${streamUrl(stream)}/messages/${this.id()}`;
  });
  /** Undefined until the answer for this address. */
  readonly answer = signal<MessageWithContent | undefined>(undefined);
  readonly problem = signal<string | undefined>(undefined);
  /** Undefined until it is known. */
  readonly subject = computed(() => this.answer()?.message.subject);
  /** The open message doesn't have to be on the loaded page, as when its link had another filter. */
  readonly newer = computed(() =>
    this.listed()
      .filter((sequence) => sequence > this.id()!)
      .at(-1),
  );
  readonly older = computed(() => this.listed().find((sequence) => sequence < this.id()!));
  /** Rises after each step, for the list to keep the message in view. */
  readonly steps = signal(0);

  private readonly listed = computed(() =>
    this.id() === undefined
      ? []
      : (this.loaded.page()?.messages.map(({ sequence }) => sequence) ?? []),
  );

  constructor() {
    toObservable(this.url)
      .pipe(
        switchMap((url) => {
          this.answer.set(undefined);
          this.problem.set(undefined);
          return url === undefined
            ? EMPTY
            : this.requests.get<MessageWithContent>(url, this.problem);
        }),
        takeUntilDestroyed(),
      )
      .subscribe((answer) => this.answer.set(answer));
  }

  /** Opens the message if there is one. Back leaves out these steps. */
  async stepTo(id: number | undefined): Promise<void> {
    if (id !== undefined) {
      await this.view.goTo({ id }, { replace: true });
      this.steps.update((steps) => steps + 1);
    }
  }
}
