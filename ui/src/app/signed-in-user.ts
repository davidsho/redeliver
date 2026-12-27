import { computed, Injectable, signal } from '@angular/core';

/** Each role includes the ones before it. */
export const ROLES = ['viewer', 'operator', 'publisher', 'admin'] as const;

export interface User {
  username: string;
  role: (typeof ROLES)[number];
  /** An Admin chose the password, and the server refuses everything else until the user has changed it. */
  mustChangePassword: boolean;
  /** Has no password here, and gets the role from the company's identity provider. */
  usesSingleSignOn: boolean;
}

/** Who is signed in, for the page to leave out what they may not do. The server checks every request itself. */
@Injectable({ providedIn: 'root' })
export class SignedInUser {
  readonly user = signal<User | undefined>(undefined);
  readonly isAdmin = computed(() => this.user()?.role === 'admin');
  readonly canReplayAndDiscard = computed(() => this.hasRole('operator'));
  readonly canEditAndSend = computed(() => this.hasRole('publisher'));

  private hasRole(role: User['role']): boolean {
    const user = this.user();
    return user !== undefined && ROLES.indexOf(user.role) >= ROLES.indexOf(role);
  }
}
