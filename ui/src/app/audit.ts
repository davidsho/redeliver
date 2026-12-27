import { DatePipe } from '@angular/common';
import { Component, computed, inject, signal } from '@angular/core';
import { takeUntilDestroyed, toObservable, toSignal } from '@angular/core/rxjs-interop';
import { ActivatedRoute, Router, RouterLink } from '@angular/router';
import { EMPTY, startWith, Subject, switchMap } from 'rxjs';
import { toInstant, toLocalTime } from './address';
import { Requests } from './requests';
import { SignedInUser } from './signed-in-user';
import { FULL_TIME_FORMAT } from './time-format';

const ACTIONS = {
  setUp: 'Create the first Admin',
  signIn: 'Sign in',
  signOut: 'Sign out',
  changePassword: 'Change own password',
  replay: 'Replay',
  sendEditedCopy: 'Send edited copy',
  sendNewMessage: 'Send new message',
  startBulkReplay: 'Start bulk replay',
  cancelBulkReplay: 'Cancel bulk replay',
  resumeBulkReplay: 'Resume bulk replay',
  discard: 'Discard',
  reopen: 'Reopen',
  addUser: 'Add user',
  changeRole: 'Change role',
  resetPassword: 'Reset password',
  disableUser: 'Disable user',
  enableUser: 'Enable user',
};

const RESULTS = {
  unknown: 'Result unknown',
  succeeded: 'Succeeded',
  failed: 'Failed',
  refused: 'Refused',
  unconfirmed: 'Not confirmed',
  sent: 'Sent without confirmation',
  nobodyListening: 'Nobody was listening',
};

interface Entry {
  id: number;
  at: string;
  action: keyof typeof ACTIONS;
  /** Null if no user has it. */
  username: string | null;
  usesSingleSignOn: boolean;
  affectedUsername: string | null;
  failureId: number | null;
  isFailureKept: boolean;
  /** What was started, cancelled or resumed, or what a replay belongs to. */
  bulkReplayId: number | null;
  isBulkReplayKept: boolean;
  /** Where the original of an edited copy was read from, unless it was a failure's. */
  originalStream: string | null;
  originalSequence: number | null;
  subject: string | null;
  result: keyof typeof RESULTS;
  detail: string | null;
}

interface AuditPage {
  entries: Entry[];
  hasOlder: boolean;
}

/** Lets an Admin read who did what. The address holds the filters, so that Back returns to them from a failure. */
@Component({
  selector: 'app-audit',
  imports: [DatePipe, RouterLink],
  styleUrl: './audit.css',
  templateUrl: './audit.html',
})
export class Audit {
  private readonly requests = inject(Requests);
  private readonly router = inject(Router);
  private readonly reloads = new Subject<void>();
  private readonly params = toSignal(inject(ActivatedRoute).queryParams, { requireSync: true });

  protected readonly actions = ACTIONS;
  protected readonly actionNames = Object.keys(ACTIONS) as Entry['action'][];
  protected readonly results = RESULTS;
  protected readonly timeFormat = FULL_TIME_FORMAT;
  protected readonly toLocalTime = toLocalTime;
  protected readonly isAdmin = inject(SignedInUser).isAdmin;
  protected readonly filter = computed(() => {
    const { username, action, from, until } = this.params();
    return withoutEmpty({ username, action, from: toInstant(from), until: toInstant(until) });
  });
  protected readonly before = computed<string | undefined>(() => this.params()['before']);
  protected readonly isFiltered = computed(() => Object.keys(this.filter()).length > 0);
  /** Undefined until the first answer for this address. */
  protected readonly page = signal<AuditPage | undefined>(undefined);
  protected readonly problem = signal<string | undefined>(undefined);
  protected readonly older = computed(() => {
    const page = this.page();
    return page?.hasOlder ? { ...this.filter(), before: page.entries.at(-1)!.id } : undefined;
  });

  constructor() {
    const query = computed(() =>
      this.isAdmin() ? withoutEmpty({ ...this.filter(), before: this.before() }) : undefined,
    );
    toObservable(query)
      .pipe(
        switchMap((params) =>
          this.reloads.pipe(
            startWith(undefined),
            switchMap(() => {
              this.page.set(undefined);
              this.problem.set(undefined);
              return params
                ? this.requests.get<AuditPage>('/api/audit', this.problem, { params })
                : EMPTY;
            }),
          ),
        ),
        takeUntilDestroyed(),
      )
      .subscribe((page) => this.page.set(page));
  }

  protected apply(
    event: Event,
    username: string,
    action: string,
    from: string,
    until: string,
  ): void {
    event.preventDefault();
    const queryParams = withoutEmpty({
      username: username.trim(),
      action,
      from: toInstant(from),
      until: toInstant(until),
    });
    const address = this.router.createUrlTree(['/audit'], { queryParams });
    // The router ignores an address that is already open, but there can be new entries, or there was a problem.
    if (address.toString() === this.router.url) {
      this.reloads.next();
    } else {
      void this.router.navigateByUrl(address);
    }
  }
}

function withoutEmpty(values: Record<string, string | undefined>): Record<string, string> {
  return Object.fromEntries(
    Object.entries(values).filter((entry): entry is [string, string] => !!entry[1]),
  );
}
