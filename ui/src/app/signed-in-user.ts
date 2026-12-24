import { computed, Injectable, signal } from '@angular/core';

const ROLES = ['viewer', 'operator', 'publisher', 'admin'] as const;

export interface User {
  username: string;
  role: (typeof ROLES)[number];
}

/** Who is signed in, for the page to leave out what they may not do. The server checks every request itself. */
@Injectable({ providedIn: 'root' })
export class SignedInUser {
  readonly user = signal<User | undefined>(undefined);
  /** Each role includes the ones before it. */
  readonly canReplayAndDiscard = computed(() => {
    const user = this.user();
    return user !== undefined && ROLES.indexOf(user.role) >= ROLES.indexOf('operator');
  });
}
