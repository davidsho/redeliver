import { computed, DestroyRef, effect, inject, Injectable, signal } from '@angular/core';
import { CanDeactivateFn } from '@angular/router';
import { Address } from './address';
import { CurrentView } from './current-view';
import { SignedInUser } from './signed-in-user';

const QUESTIONS = {
  changed: "Discard your changes? The message hasn't been sent.",
  sending: 'Leave without seeing the result? The message is still being sent.',
};

/** A new message as its writer left it. */
export interface TypedMessage {
  username: string;
  subject: string;
  headers: { name: string; value: string }[];
  body: string;
}

/** Knows whether the user is writing or sending a message, and asks before that is lost. */
@Injectable({ providedIn: 'root' })
export class UnsentMessage {
  private readonly signedIn = inject(SignedInUser);

  /** What the open form holds. */
  readonly state = signal<'none' | 'changed' | 'sending'>('none');
  /** Outlives the form, which the page removes when the session ends, until its writer has it back. */
  readonly newMessage = signal<TypedMessage | undefined>(undefined);

  private readonly atRisk = computed(() =>
    this.state() === 'none' && this.newMessage() ? 'changed' : this.state(),
  );

  constructor() {
    effect(() => {
      const user = this.signedIn.user();
      if (user && user.username !== this.newMessage()?.username) {
        this.discard();
      }
    });
    // The browser then asks, when the user closes or reloads the page.
    const warn = (event: Event) => {
      if (this.atRisk() !== 'none') {
        event.preventDefault();
      }
    };
    window.addEventListener('beforeunload', warn);
    inject(DestroyRef).onDestroy(() => window.removeEventListener('beforeunload', warn));
  }

  /** Asks the user only if there is something to lose. Whoever leaves then calls `discard`. */
  mayLeave(): boolean {
    const atRisk = this.atRisk();
    return atRisk === 'none' || confirm(QUESTIONS[atRisk]);
  }

  /** Forgets the new message, so that it doesn't come back. */
  discard(): void {
    this.newMessage.set(undefined);
  }
}

/** Asks before the user leaves the page that holds the message. */
export const keepUnsentMessage: CanDeactivateFn<unknown> = () => {
  const unsent = inject(UnsentMessage);
  const mayLeave = unsent.mayLeave();
  if (mayLeave) {
    unsent.discard();
  }
  return mayLeave;
};

/** Asks before the page opens another message or leaves the open one. */
export const keepUnsentCopy: CanDeactivateFn<unknown> = (_page, _route, _current, next) => {
  const view = inject(CurrentView);
  return isSameMessage(view.address(), view.read(next.url)) || inject(UnsentMessage).mayLeave();
};

function isSameMessage(one: Address, other: Address): boolean {
  // A failure's ID is enough. The stream only filters the list.
  const isSameStream = one.view === 'failures' || one.stream === other.stream;
  return one.view === other.view && one.id === other.id && isSameStream;
}
