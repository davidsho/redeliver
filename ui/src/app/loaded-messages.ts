import { computed, inject, Injectable, signal } from '@angular/core';
import { takeUntilDestroyed, toObservable } from '@angular/core/rxjs-interop';
import {
  EMPTY,
  exhaustMap,
  map,
  Observable,
  startWith,
  Subject,
  switchMap,
  tap,
  timer,
} from 'rxjs';
import { Stream } from './all-streams';
import { CurrentView } from './current-view';
import { MILLISECONDS_BETWEEN_CHECKS } from './loaded-failures';
import { Requests } from './requests';

export interface StoredMessage {
  sequence: number;
  subject: string;
  storedAt: string;
  /** Of the body, in bytes. */
  size: number;
}

interface MessagePage {
  stream: Stream;
  /** The newest comes first. */
  messages: StoredMessage[];
  /** The sequence of the message that was jumped to. Null if there was none that late. */
  target: number | null;
  hasNewer: boolean;
  hasOlder: boolean;
}

/** The address of a stream in the API. */
export function streamUrl(stream: string): string {
  return `/api/streams/${encodeURIComponent(stream)}`;
}

/**
 * The messages of the chosen stream that the address asks for. They stay as they are until someone asks for others,
 * but the stream's count is kept up to date, which also shows that the stream is still there.
 */
@Injectable()
export class LoadedMessages {
  private readonly requests = inject(Requests);
  private readonly view = inject(CurrentView);
  private readonly reloads = new Subject<void>();
  private readonly query = computed(
    () => {
      const { view, stream, subject, before, after, at, time } = this.view.address();
      const params = Object.fromEntries(
        Object.entries({ subject, before, after, at, time }).filter(
          (entry): entry is [string, string] => !!entry[1],
        ),
      );
      return view === 'messages' && stream ? { url: streamUrl(stream), params } : undefined;
    },
    { equal: (one, other) => JSON.stringify(one) === JSON.stringify(other) },
  );

  /** Undefined until the first answer for this address. */
  readonly page = signal<MessagePage | undefined>(undefined);
  /** How many messages the stream holds, whatever the list is filtered by. */
  readonly count = signal<number | undefined>(undefined);
  readonly problem = signal<string | undefined>(undefined);

  constructor() {
    toObservable(this.query)
      .pipe(
        switchMap((query) => {
          this.page.set(undefined);
          this.count.set(undefined);
          this.problem.set(undefined);
          return query
            ? this.reloads.pipe(
                startWith(undefined),
                switchMap(() => this.follow(query.url, query.params)),
              )
            : EMPTY;
        }),
        takeUntilDestroyed(),
      )
      .subscribe((stream) => {
        this.problem.set(undefined);
        this.count.set(stream.messages);
      });
  }

  /** Reads the same place in the stream again. */
  reload(): void {
    this.reloads.next();
  }

  private follow(url: string, params: Record<string, string>): Observable<Stream> {
    return timer(0, MILLISECONDS_BETWEEN_CHECKS).pipe(
      exhaustMap((checks) => {
        const isAutomatic = checks > 0;
        // After a problem it may be another stream with the same name, and an empty page has no rows that could move.
        const canKeepPage = isAutomatic && !this.problem() && this.page()?.messages.length;
        return canKeepPage
          ? this.requests.get<Stream>(url, this.problem, { isAutomatic })
          : this.load(`${url}/messages`, params, isAutomatic);
      }),
    );
  }

  private load(
    url: string,
    params: Record<string, string>,
    isAutomatic: boolean,
  ): Observable<Stream> {
    return this.requests.get<MessagePage>(url, this.problem, { params, isAutomatic }).pipe(
      tap((page) => this.page.set(page)),
      map(({ stream }) => stream),
    );
  }
}
