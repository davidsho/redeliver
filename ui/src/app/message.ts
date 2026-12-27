import { DatePipe, TitleCasePipe } from '@angular/common';
import { Component, computed, inject, signal } from '@angular/core';
import { RouterLink } from '@angular/router';
import { CurrentView } from './current-view';
import { Discard } from './discard';
import { describeCause } from './failure';
import { MessageContent } from './message-content';
import { MessageEditor } from './message-editor';
import { OpenedFailure } from './opened-failure';
import { OpenedMessage } from './opened-message';
import { Replay } from './replay';
import { SectionPanel } from './section-panel';
import { SignedInUser } from './signed-in-user';
import { FULL_TIME_FORMAT } from './time-format';

const COPY_LABEL = 'Copy link';
const MILLISECONDS_TO_SAY_COPIED = 1500;

/** The section that shows one failure with its message, or one message of a stream. */
@Component({
  selector: 'app-message',
  imports: [
    DatePipe,
    Discard,
    MessageContent,
    MessageEditor,
    Replay,
    RouterLink,
    SectionPanel,
    TitleCasePipe,
  ],
  styleUrl: './message.css',
  templateUrl: './message.html',
})
export class Message {
  private readonly view = inject(CurrentView);
  protected readonly failure = inject(OpenedFailure);
  protected readonly message = inject(OpenedMessage);
  protected readonly canEditAndSend = inject(SignedInUser).canEditAndSend;
  protected readonly canReplayAndDiscard = inject(SignedInUser).canReplayAndDiscard;

  protected readonly address = this.view.address;
  protected readonly kind = computed(() =>
    this.address().view === 'messages' ? 'message' : 'failure',
  );
  protected readonly opened = computed(() => this[this.kind()]);
  protected readonly describeCause = describeCause;
  protected readonly timeFormat = FULL_TIME_FORMAT;
  protected readonly copyLabel = signal(COPY_LABEL);
  protected readonly summary = computed(() => {
    const id = this.opened().id();
    const name = this.kind() === 'message' ? 'Message' : 'Failure';
    return this.opened().subject() ?? (id === undefined ? 'None selected' : `${name} #${id}`);
  });

  /** Browsers allow this only over HTTPS and on localhost. */
  protected async copyLink(): Promise<void> {
    try {
      await navigator.clipboard.writeText(location.href);
      this.copyLabel.set('Copied');
    } catch {
      this.copyLabel.set("Couldn't copy");
    }
    setTimeout(() => this.copyLabel.set(COPY_LABEL), MILLISECONDS_TO_SAY_COPIED);
  }
}
