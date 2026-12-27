import { inject, Injectable, signal } from '@angular/core';
import { CanDeactivateFn } from '@angular/router';
import { Address } from './address';
import { CurrentView } from './current-view';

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
  readonly state = signal<'none' | 'changed' | 'sending'>('none');
  /** Outlives the form, which the page removes without asking when the session ends. */
  readonly newMessage = signal<TypedMessage | undefined>(undefined);

  /** Asks the user only if there is something to lose. */
  mayLeave(): boolean {
    const state = this.state();
    const mayLeave = state === 'none' || confirm(QUESTIONS[state]);
    if (mayLeave) {
      this.newMessage.set(undefined);
    }
    return mayLeave;
  }
}

/** Asks before the user leaves the page that holds the message. */
export const keepUnsentMessage: CanDeactivateFn<unknown> = () => inject(UnsentMessage).mayLeave();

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
