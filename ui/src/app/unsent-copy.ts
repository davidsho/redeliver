import { inject, Injectable, signal } from '@angular/core';
import { CanDeactivateFn } from '@angular/router';
import { Address } from './address';
import { CurrentView } from './current-view';

/** Whether the user has changed a copy of the open message and not sent it. */
@Injectable({ providedIn: 'root' })
export class UnsentCopy {
  readonly hasChanges = signal(false);
}

/** Asks before the page leaves the open message, however that happens, if it would lose a copy that isn't sent. */
export const keepUnsentCopy: CanDeactivateFn<unknown> = (_page, _route, _current, next) => {
  const view = inject(CurrentView);
  const staysOpen = isSameMessage(view.address(), view.read(next.url));
  return (
    staysOpen ||
    !inject(UnsentCopy).hasChanges() ||
    confirm("Discard your changes? The edited copy hasn't been sent.")
  );
};

function isSameMessage(one: Address, other: Address): boolean {
  // A failure's ID is enough. The stream only filters the list.
  const isSameStream = one.view === 'failures' || one.stream === other.stream;
  return one.view === other.view && one.id === other.id && isSameStream;
}
