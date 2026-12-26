import { inject, Injectable, signal } from '@angular/core';
import { CanDeactivateFn } from '@angular/router';
import { Address } from './address';
import { CurrentView } from './current-view';

const QUESTIONS = {
  changed: "Discard your changes? The edited copy hasn't been sent.",
  sending: 'Leave without seeing the result? The edited copy is still being sent.',
};

/** Knows whether the user is editing or sending a copy of the open message, and asks before that is lost. */
@Injectable({ providedIn: 'root' })
export class UnsentCopy {
  readonly state = signal<'none' | 'changed' | 'sending'>('none');

  /** Asks the user only if there is something to lose. */
  mayLeave(): boolean {
    const state = this.state();
    return state === 'none' || confirm(QUESTIONS[state]);
  }
}

/** Asks before the page opens another message or leaves the open one. */
export const keepUnsentCopy: CanDeactivateFn<unknown> = (_page, _route, _current, next) => {
  const view = inject(CurrentView);
  return isSameMessage(view.address(), view.read(next.url)) || inject(UnsentCopy).mayLeave();
};

function isSameMessage(one: Address, other: Address): boolean {
  // A failure's ID is enough. The stream only filters the list.
  const isSameStream = one.view === 'failures' || one.stream === other.stream;
  return one.view === other.view && one.id === other.id && isSameStream;
}
