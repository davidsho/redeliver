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
  throwError,
} from 'rxjs';
import { SessionEnded } from './session-ended';
import { SignedInUser, User } from './signed-in-user';

type Account = { state: 'setUp' } | { state: 'signIn' } | { state: 'signedIn'; user: User };

const MILLISECONDS_BETWEEN_TRIES = 3000;

/** Longer than the server takes to notice that its database doesn't answer. */
const MILLISECONDS_TO_ANSWER = 10000;

const OPTIONS = { timeout: MILLISECONDS_TO_ANSWER };

/** Creates the first Admin and signs in. Also signs out, for the page's header. */
@Component({
  selector: 'app-account',
  styleUrl: './account.css',
  templateUrl: './account.html',
})
export class AccountPanel {
  private readonly http = inject(HttpClient);
  private readonly reloads = new Subject<void>();

  /** Undefined until Redeliver has said who is signed in. */
  protected readonly account = signal<Account | undefined>(undefined);
  /** Who is signed in, if anyone. */
  readonly user = computed(() => {
    const account = this.account();
    return account?.state === 'signedIn' ? account.user : undefined;
  });
  protected readonly problem = signal<string | undefined>(undefined);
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
  private reload(): void {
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
    this.send(
      event,
      this.http.delete('/api/session', OPTIONS).pipe(
        // The session had ended already, which is what the user wanted.
        catchError((error: HttpErrorResponse) =>
          error.status === 401 ? of(null) : throwError(() => error),
        ),
        map((): Account => ({ state: 'signIn' })),
      ),
    );
  }

  private send(event: Event, request: Observable<Account>): void {
    event.preventDefault();
    this.problem.set(undefined);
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
      .pipe(map((user): Account => ({ state: 'signedIn', user })));
  }

  /** Keeps trying while Redeliver or its database can't be reached. */
  private load(): Observable<Account> {
    return defer(() => this.http.get<User>('/api/session', OPTIONS)).pipe(
      map((user): Account => ({ state: 'signedIn', user })),
      catchError((error: HttpErrorResponse) =>
        error.status === 401 ? this.loadSignedOut() : throwError(() => error),
      ),
      retry({ delay: MILLISECONDS_BETWEEN_TRIES }),
    );
  }

  private loadSignedOut(): Observable<Account> {
    return this.http
      .get<{ needed: boolean }>('/api/setup', OPTIONS)
      .pipe(map(({ needed }): Account => ({ state: needed ? 'setUp' : 'signIn' })));
  }
}
