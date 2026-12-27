import { TitleCasePipe } from '@angular/common';
import { Component, computed, effect, inject, signal, untracked } from '@angular/core';
import { finalize, forkJoin, Subscription } from 'rxjs';
import { Requests } from './requests';
import { ROLES, SignedInUser, User } from './signed-in-user';

interface ListedUser extends User {
  id: string;
  isDisabled: boolean;
}

const NO_ANSWER =
  "Redeliver didn't say whether it saved this. Check the list before you try again.";

/** Lets an Admin add and change users. */
@Component({
  selector: 'app-users',
  imports: [TitleCasePipe],
  styleUrl: './users.css',
  templateUrl: './users.html',
  // Someone may have changed the users, or turned single sign-on on, while the page was in the background.
  host: { '(window:focus)': 'refresh()' },
})
export class Users {
  private readonly requests = inject(Requests);
  private readonly signedIn = inject(SignedInUser);
  private isSending = false;
  private loading?: Subscription;

  protected readonly roles = ROLES;
  protected readonly isAdmin = this.signedIn.isAdmin;
  protected readonly me = computed(() => this.signedIn.user()?.username);
  /** Undefined until Redeliver has said so. */
  private readonly isSingleSignOnOn = signal<boolean | undefined>(undefined);
  /** While single sign-on is on, only Admins can use a password. The server checks this too. */
  protected readonly addsOnlyAdmins = computed(() => this.isSingleSignOnOn() === true);
  protected readonly rolesToAdd = computed(() => (this.addsOnlyAdmins() ? ['admin'] : ROLES));
  protected readonly users = signal<ListedUser[] | undefined>(undefined);
  /** Roles that were chosen in the list, by the user's ID. They may not be saved yet. */
  protected readonly chosenRoles = signal<Record<string, string>>({});
  /** The ID of the user whose password is about to be reset. */
  protected readonly resetting = signal<string | undefined>(undefined);
  protected readonly problem = signal<string | undefined>(undefined);
  protected readonly loadProblem = signal<string | undefined>(undefined);
  protected readonly notice = signal<string | undefined>(undefined);

  constructor() {
    effect(() => {
      if (this.isAdmin()) {
        untracked(() => this.load());
      }
    });
  }

  protected refresh(): void {
    if (this.isAdmin() && !this.isSending) {
      this.load();
    }
  }

  protected add(
    event: Event,
    form: HTMLFormElement,
    username: string,
    role: string,
    password: string,
  ): void {
    event.preventDefault();
    this.send('', { username, role, password }, `Added ${username.trim()}.`, () => form.reset());
  }

  protected choose(user: ListedUser, role: string): void {
    this.chosenRoles.update((chosen) => ({ ...chosen, [user.id]: role }));
  }

  protected changeRole(event: Event, user: ListedUser, select: HTMLSelectElement): void {
    event.preventDefault();
    const role = select.value;
    this.send(`/${user.id}/role`, { role }, `${user.username} now has the role ${role}.`, () =>
      // The button that had the focus goes away.
      select.focus(),
    );
  }

  /** Whether saving the chosen role would stop someone who can use their password now from doing so. */
  protected wouldLockOut(user: ListedUser): boolean {
    const role = this.chosenRoles()[user.id] ?? user.role;
    return this.addsOnlyAdmins() && !user.isDisabled && user.role === 'admin' && role !== 'admin';
  }

  /** Why the user can't sign in although they aren't disabled, if so. */
  protected lockOut(user: ListedUser): string | undefined {
    const isOn = this.isSingleSignOnOn();
    let reason: string | undefined;
    if (isOn === true && !user.usesSingleSignOn && user.role !== 'admin') {
      reason = "Can't sign in while single sign-on is on";
    } else if (isOn === false && user.usesSingleSignOn) {
      reason = "Can't sign in while single sign-on is off";
    }
    return reason;
  }

  protected toggleReset(user: ListedUser): void {
    this.resetting.update((id) => (id === user.id ? undefined : user.id));
  }

  protected resetPassword(
    event: Event,
    user: ListedUser,
    password: string,
    button: HTMLElement,
  ): void {
    event.preventDefault();
    this.send(
      `/${user.id}/password`,
      { password },
      `Reset the password of ${user.username}.`,
      () => {
        this.resetting.set(undefined);
        button.focus();
      },
    );
  }

  protected toggleDisabled(user: ListedUser): void {
    const [action, done] = user.isDisabled ? ['enable', 'Enabled'] : ['disable', 'Disabled'];
    this.send(`/${user.id}/${action}`, {}, `${done} ${user.username}.`);
  }

  /** Loads both together, so that the list is never shown without knowing who can use a password. */
  private load(): void {
    this.loading?.unsubscribe();
    this.loading = forkJoin({
      setup: this.requests.get<{ offersSingleSignOn: boolean }>('/api/setup', this.loadProblem),
      users: this.requests.get<ListedUser[]>('/api/users', this.loadProblem),
    }).subscribe(({ setup, users }) => {
      this.loadProblem.set(undefined);
      this.isSingleSignOnOn.set(setup.offersSingleSignOn);
      this.forgetChoices(users);
      this.users.set(users);
    });
  }

  /** Keeps only the choices that aren't saved yet, of users whose role is still the one that was shown. */
  private forgetChoices(users: ListedUser[]): void {
    const shown = new Map(this.users()?.map((user) => [user.id, user.role]));
    const unchanged = users.filter((user) => shown.get(user.id) === user.role);
    this.chosenRoles.update((chosen) =>
      Object.fromEntries(
        unchanged.filter(({ id }) => id in chosen).map(({ id }) => [id, chosen[id]]),
      ),
    );
  }

  /** Ignores a second click. Disabling the buttons meanwhile would take the focus away from them. */
  private send(path: string, body: object, notice: string, whenDone?: () => void): void {
    if (!this.isSending) {
      this.isSending = true;
      this.problem.set(undefined);
      this.notice.set(undefined);
      this.requests
        .post(`/api/users${path}`, body, this.problem, { noAnswer: NO_ANSWER })
        .pipe(
          finalize(() => {
            this.isSending = false;
            // Also after a problem, because someone else may have changed the user.
            this.load();
          }),
        )
        .subscribe(() => {
          this.notice.set(notice);
          whenDone?.();
        });
    }
  }
}
