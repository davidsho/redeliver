import { HttpClient, HttpErrorResponse } from '@angular/common/http';
import { Component, computed, effect, inject, signal } from '@angular/core';
import { takeUntilDestroyed } from '@angular/core/rxjs-interop';
import {
  catchError,
  defer,
  map,
  merge,
  Observable,
  of,
  retry,
  Subject,
  switchMap,
  tap,
  throwError,
} from 'rxjs';
import { ChangePassword } from './change-password';
import { SessionEnded } from './session-ended';
import { SignedInUser, User } from './signed-in-user';
import { singleSignOnAddress, takeSignInProblem } from './single-sign-on';
import { UnsentMessage } from './unsent-message';

type Account =
  | { state: 'setUp' }
  | { state: 'signIn'; offersSingleSignOn: boolean }
  | { state: 'changePassword' }
  | { state: 'signedIn'; user: User };

const MILLISECONDS_BETWEEN_TRIES = 3000;

/** Longer than the server takes to notice that its database doesn't answer. */
const MILLISECONDS_TO_ANSWER = 10000;

const OPTIONS = { timeout: MILLISECONDS_TO_ANSWER };

/**
 * Creates the first Admin and signs in, and makes users change a temporary password first. Also signs out, for the
 * page's header.
 */
@Component({
  imports: [ChangePassword],
  selector: 'app-account',
  styleUrl: './account.css',
  templateUrl: './account.html',
})
export class AccountPanel {
  private readonly http = inject(HttpClient);
  protected readonly unsentMessage = inject(UnsentMessage);
  private readonly reloads = new Subject<void>();

  /** Undefined until Redeliver has said who is signed in. */
  protected readonly account = signal<Account | undefined>(undefined);
  /** Who is signed in, if anyone, and can use the page. */
  readonly user = computed(() => {
    const account = this.account();
    return account?.state === 'signedIn' ? account.user : undefined;
  });
  protected readonly problem = signal<string | undefined>(undefined);
  /** Shown only on the sign-in form, because someone who is signed in after all needn't do anything. */
  protected readonly signInProblem = signal(takeSignInProblem());
  protected readonly singleSignOnAddress = singleSignOnAddress;
  readonly busy = signal(false);

  constructor() {
    const signedIn = inject(SignedInUser);
    effect(() => signedIn.user.set(this.user()));
    merge(this.reloads, inject(SessionEnded))
      .pipe(
        switchMap(() => this.load()),
        takeUntilDestroyed(),
      )
      .subscribe((account) => this.account.set(account));
    this.reload();
  }

  /** Asks again who is signed in. */
  protected reload(): void {
    this.reloads.next();
  }

  protected setUp(event: Event, code: string, username: string, password: string): void {
    this.send(
      event,
      this.http
        .post('/api/setup', { code, username, password }, OPTIONS)
        .pipe(switchMap(() => this.postSession(username, password))),
    );
  }

  protected signIn(event: Event, username: string, password: string): void {
    this.send(event, this.postSession(username, password));
  }

  signOut(event: Event): void {
    event.preventDefault();
    if (!this.unsentMessage.mayLeave()) {
      return;
    }

    this.send(
      event,
      this.http.delete('/api/session', OPTIONS).pipe(
        // The session had ended already, which is what the user wanted.
        catchError((error: HttpErrorResponse) =>
          error.status === 401 ? of(null) : throwError(() => error),
        ),
        tap(() => {
          this.unsentMessage.discard();
          // Before the next answer, which can take a while.
          this.account.set(undefined);
        }),
        switchMap(() => this.loadSignedOut().pipe(retry({ delay: MILLISECONDS_BETWEEN_TRIES }))),
      ),
    );
  }

  private send(event: Event, request: Observable<Account>): void {
    event.preventDefault();
    this.problem.set(undefined);
    this.signInProblem.set(undefined);
    this.busy.set(true);
    request.subscribe({
      next: (account) => {
        this.busy.set(false);
        this.account.set(account);
      },
      error: (error: HttpErrorResponse) => {
        this.busy.set(false);
        this.problem.set(error.error?.detail ?? "Redeliver didn't answer as expected. Try again.");
        // Someone else created the Admin first, so the page should ask to sign in instead.
        if (error.status === 409) {
          this.reload();
        }
      },
    });
  }

  private postSession(username: string, password: string): Observable<Account> {
    return this.http
      .post<User>('/api/session', { username, password }, OPTIONS)
      .pipe(map(accountOf));
  }

  /** Keeps trying while Redeliver or its database can't be reached. */
  private load(): Observable<Account> {
    return defer(() => this.http.get<User>('/api/session', OPTIONS)).pipe(
      map(accountOf),
      catchError((error: HttpErrorResponse) =>
        error.status === 401 ? this.loadSignedOut() : throwError(() => error),
      ),
      retry({ delay: MILLISECONDS_BETWEEN_TRIES }),
    );
  }

  private loadSignedOut(): Observable<Account> {
    return this.http
      .get<{ needed: boolean; offersSingleSignOn: boolean }>('/api/setup', OPTIONS)
      .pipe(
        map(({ needed, offersSingleSignOn }): Account =>
          needed ? { state: 'setUp' } : { state: 'signIn', offersSingleSignOn },
        ),
      );
  }
}

function accountOf(user: User): Account {
  return user.mustChangePassword ? { state: 'changePassword' } : { state: 'signedIn', user };
}
