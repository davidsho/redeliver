import {
  Component,
  computed,
  DestroyRef,
  effect,
  ElementRef,
  inject,
  Injector,
  input,
  OnInit,
  signal,
  viewChild,
} from '@angular/core';
import { finalize } from 'rxjs';
import { Failure } from './failure';
import { keepFocus } from './keep-focus';
import { OpenedFailure } from './opened-failure';
import { Receivers } from './receivers';
import { Requests } from './requests';
import { MILLISECONDS_TO_SEND, SendResult, Stored } from './send-result';
import { SignedInUser } from './signed-in-user';
import { UnsentMessage } from './unsent-message';

/** The message to edit, as the server would send it if nothing were changed. A new one is empty. */
interface Draft {
  subject: string;
  headers: { name: string; value: string }[];
  /** The text is null if the body can't be edited. */
  body: { size: number; text: string | null };
  /** None until an administrator sets them. */
  allowedSubjects: string[];
}

interface HeaderField {
  /** Tells apart headers with the same name. */
  key: number;
  /** Its place in the draft. Undefined if the user added it. */
  original?: number;
  name: string;
  value: string;
}

const NEW_MESSAGE_URL = '/api/new-message';

const NO_ANSWER =
  "Redeliver didn't say what happened, so the message may or may not have been stored. Look for " +
  'it in its stream before you send it again.';

const NO_ANSWER_WITHOUT_STREAM =
  "Redeliver didn't say what happened, so the message may or may not have been sent.";

/** What the server answers if a stream has started or stopped storing the subject since the user saw the receivers. */
const RECEIVERS_CHANGED = 412;
/** What it answers if someone else has changed the failure. */
const FAILURE_CHANGED = 409;

/** Lets the user change a copy of a message, or write a new one, and send it after showing who would receive it. */
@Component({
  selector: 'app-message-editor',
  imports: [Receivers, SendResult],
  styleUrl: './message-editor.css',
  templateUrl: './message-editor.html',
})
export class MessageEditor implements OnInit {
  private readonly requests = inject(Requests);
  /** Null on the page for a new message, which shows no failures. */
  private readonly opened = inject(OpenedFailure, { optional: true });
  private readonly injector = inject(Injector);
  private readonly destroyRef = inject(DestroyRef);
  private readonly unsent = inject(UnsentMessage);
  private readonly heading = viewChild<ElementRef<HTMLElement>>('heading');
  private readonly start = viewChild<ElementRef<HTMLElement>>('start');
  private readonly receivers = viewChild(Receivers);
  private keys = 0;
  private readonly username = inject(SignedInUser).user()!.username;

  /** The address in the API of the message to copy. Without one, the user writes a new message. */
  readonly url = input<string>();
  /** The failure that the message is from, if any. */
  readonly failure = input<Failure>();
  /** When the message was stored, if it is from a stream. */
  readonly storedAt = input<string>();

  protected readonly step = signal<'closed' | 'editing' | 'confirming'>('closed');
  protected readonly isLoading = signal(false);
  protected readonly isSending = signal(false);
  protected readonly draft = signal<Draft | undefined>(undefined);
  protected readonly subject = signal('');
  protected readonly headers = signal<HeaderField[]>([]);
  /** With the line ends of a text field. */
  protected readonly body = signal('');
  protected readonly stored = signal<Stored | undefined>(undefined);
  protected readonly draftProblem = signal<string | undefined>(undefined);
  protected readonly problem = signal<string | undefined>(undefined);
  private readonly failedWith = signal<number | undefined>(undefined);
  /** Whether the user has confirmed that nothing can confirm the message. */
  protected readonly isUnconfirmedAccepted = signal(false);
  /** The failure's status when a copy of it was last sent, if no stream stored the subject. */
  private readonly statusWithoutStream = signal<Failure['status'] | undefined>(undefined);

  protected readonly isNew = computed(() => this.url() === undefined);
  protected readonly noun = computed(() => (this.isNew() ? 'message' : 'copy'));
  protected readonly startLabel = computed(() => {
    const newLabel = this.stored() ? 'Write another' : 'Try again';
    const label = this.isNew() ? newLabel : 'Edit and send';
    return this.isLoading() ? 'Loading…' : label;
  });
  protected readonly problemTitle = computed(() => {
    const noDraft = this.isNew()
      ? "A message can't be written now"
      : "This message can't be edited";
    const notSent = `The ${this.noun()} wasn't ${this.haveReceiversChanged() ? 'sent' : 'confirmed'}`;
    return this.draftProblem() ? noDraft : notSent;
  });
  private readonly haveReceiversChanged = computed(() => this.failedWith() === RECEIVERS_CHANGED);
  /** Says that a failure is as it was after a send that nothing could confirm. */
  protected readonly unchangedFailure = computed(() => {
    const wasTried = this.stored() ?? this.problem();
    const wasRefused = this.haveReceiversChanged() || this.failedWith() === FAILURE_CHANGED;
    const status = this.statusWithoutStream();
    // Someone can deal with the failure while this still shows the result.
    const isUnchanged = status !== undefined && status === this.failure()?.status;
    return isUnchanged && wasTried && !wasRefused
      ? `This failure is still ${status}, because nothing confirmed the copy.`
      : undefined;
  });
  protected readonly receiversUrl = computed(
    () => `/api/receivers?subject=${encodeURIComponent(this.subject())}`,
  );
  private readonly originalBody = computed(() => this.draft()?.body.text ?? '');
  private readonly isBodyEdited = computed(
    () => this.body() !== withFieldLineEnds(this.originalBody()),
  );
  /** A text field turns every line end into a line feed. */
  protected readonly losesLineEnds = computed(
    () => this.originalBody().includes('\r') && !hasOnlyCrLf(this.originalBody()),
  );
  private readonly wasJson = computed(() => isJson(this.originalBody()));
  protected readonly isBrokenJson = computed(
    () =>
      this.isBodyEdited() && (this.wasJson() || saysJson(this.headers())) && !isJson(this.body()),
  );

  /** Leaves out what wasn't changed, for the server to send it byte for byte. */
  private readonly headersToSend = computed(() =>
    this.headers().map(({ original, name, value }) => {
      const before = original === undefined ? undefined : this.draft()?.headers[original];
      return {
        original,
        name: name === before?.name ? undefined : name,
        value: value === before?.value ? undefined : value,
      };
    }),
  );
  private readonly areHeadersEdited = computed(
    () =>
      this.headers().length !== this.draft()?.headers.length ||
      this.headersToSend().some(({ name, value }) => (name ?? value) !== undefined),
  );
  private readonly isEdited = computed(
    () =>
      this.subject() !== this.draft()?.subject || this.areHeadersEdited() || this.isBodyEdited(),
  );
  /** What would be lost if the page left this message now. */
  private readonly unsentState = computed(() =>
    this.isSending() ? 'sending' : this.step() !== 'closed' && this.isEdited() ? 'changed' : 'none',
  );

  private readonly typedMessage = computed(() =>
    this.unsentState() !== 'none'
      ? {
          username: this.username,
          subject: this.subject(),
          headers: this.headers(),
          body: this.body(),
        }
      : undefined,
  );

  constructor() {
    effect(() => this.unsent.state.set(this.unsentState()));
    effect(() => {
      // Until then, what was typed before the session ended isn't back in the form.
      if (this.isNew() && this.draft()) {
        this.unsent.newMessage.set(this.typedMessage());
      }
    });
    this.destroyRef.onDestroy(() => this.unsent.state.set('none'));
  }

  /** A new message has a page of its own, so there is nothing else to do first. */
  ngOnInit(): void {
    if (this.isNew()) {
      this.edit();
    }
  }

  protected edit(): void {
    this.stored.set(undefined);
    this.problem.set(undefined);
    this.draftProblem.set(undefined);
    this.isLoading.set(true);
    this.requests
      .get<Draft>(`${this.url() ?? NEW_MESSAGE_URL}/draft`, this.draftProblem)
      .pipe(finalize(() => this.isLoading.set(false)))
      .subscribe((draft) => {
        this.draft.set(draft);
        this.subject.set(draft.subject);
        this.headers.set(
          draft.headers.map((header, original) => ({ ...header, original, key: this.keys++ })),
        );
        this.body.set(withFieldLineEnds(draft.body.text ?? ''));
        this.restoreTyped();
        this.goTo('editing');
      });
  }

  protected goTo(step: 'closed' | 'editing' | 'confirming'): void {
    this.step.set(step);
    this.isUnconfirmedAccepted.set(false);
    this.keepFocus();
  }

  protected review(event: Event): void {
    event.preventDefault();
    this.problem.set(undefined);
    this.goTo('confirming');
  }

  protected addHeader(): void {
    this.headers.update((headers) => [...headers, { key: this.keys++, name: '', value: '' }]);
  }

  protected changeHeader(key: number, change: Partial<HeaderField>): void {
    this.headers.update((headers) =>
      headers.map((header) => (header.key === key ? { ...header, ...change } : header)),
    );
  }

  protected removeHeader(key: number): void {
    this.headers.update((headers) => headers.filter((header) => header.key !== key));
    this.keepFocus();
  }

  protected send(withoutStream: boolean): void {
    // The button is disabled only once the page is drawn again, which a double click can be faster than.
    if (this.isSending()) {
      return;
    }

    const failure = this.failure();
    const seen = failure ? { version: failure.version } : { storedAt: this.storedAt() };
    const message = { ...this.describeMessage(), withoutStream };
    this.problem.set(undefined);
    this.failedWith.set(undefined);
    this.statusWithoutStream.set(withoutStream ? failure?.status : undefined);
    this.isSending.set(true);
    this.requests
      .post<Stored>(
        this.isNew() ? NEW_MESSAGE_URL : `${this.url()}/edited-copy`,
        this.isNew() ? message : { ...seen, message },
        this.problem,
        {
          timeout: MILLISECONDS_TO_SEND,
          noAnswer: withoutStream ? NO_ANSWER_WITHOUT_STREAM : NO_ANSWER,
          failedWith: this.failedWith,
        },
      )
      .pipe(
        finalize(() => {
          this.isSending.set(false);
          // Another message can have been opened meanwhile.
          if (!this.destroyRef.destroyed) {
            this.showResult();
          }
          if (failure) {
            // Also after a problem, because the failure's version has changed, or someone else changed it.
            this.opened?.reload();
          }
        }),
      )
      .subscribe((stored) => this.stored.set(stored));
  }

  private showResult(): void {
    if (this.haveReceiversChanged()) {
      this.goTo('confirming');
      this.receivers()?.reload();
    } else {
      // After a problem the form stays, so that what was typed isn't lost.
      this.goTo(this.stored() ? 'closed' : 'editing');
    }
  }

  /** Puts back what this user had typed when their session ended, if anything. */
  private restoreTyped(): void {
    const typed = this.unsent.newMessage();
    if (this.isNew() && typed?.username === this.username) {
      this.subject.set(typed.subject);
      this.headers.set(typed.headers.map(({ name, value }) => ({ name, value, key: this.keys++ })));
      this.body.set(typed.body);
    }
  }

  /** Leaves out the body too if it wasn't changed. */
  private describeMessage(): object {
    const text = this.body();
    return {
      subject: this.subject(),
      headers: this.headersToSend(),
      body: !this.isBodyEdited()
        ? undefined
        : hasOnlyCrLf(this.originalBody())
          ? text.replaceAll('\n', '\r\n')
          : text,
    };
  }

  private keepFocus(): void {
    keepFocus(() => this.heading() ?? this.start(), this.injector);
  }
}

function withFieldLineEnds(text: string): string {
  return text.replace(/\r\n?/g, '\n');
}

function hasOnlyCrLf(text: string): boolean {
  return text.includes('\r\n') && !/[\r\n]/.test(text.replaceAll('\r\n', ''));
}

function saysJson(headers: HeaderField[]): boolean {
  return headers.some(
    ({ name, value }) => name.toLowerCase() === 'content-type' && /[/+]json\b/i.test(value),
  );
}

function isJson(text: string): boolean {
  let isValid = true;
  try {
    JSON.parse(text);
  } catch {
    isValid = false;
  }
  return isValid;
}
