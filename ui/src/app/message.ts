import { DatePipe, DecimalPipe, TitleCasePipe } from '@angular/common';
import { Component, computed, inject, signal } from '@angular/core';
import { RouterLink } from '@angular/router';
import { CurrentView } from './current-view';
import { describeCause } from './failure';
import { OpenedFailure } from './opened-failure';
import { Receivers } from './receivers';
import { SectionPanel } from './section-panel';

const COPY_LABEL = 'Copy link';
const MILLISECONDS_TO_SAY_COPIED = 1500;

/** The section that shows one failure with its message. */
@Component({
  selector: 'app-message',
  imports: [DatePipe, DecimalPipe, Receivers, RouterLink, SectionPanel, TitleCasePipe],
  styleUrl: './message.css',
  templateUrl: './message.html',
})
export class Message {
  private readonly view = inject(CurrentView);
  protected readonly opened = inject(OpenedFailure);

  protected readonly address = this.view.address;
  protected readonly describeCause = describeCause;
  protected readonly copyLabel = signal(COPY_LABEL);
  protected readonly bodyTab = computed(() => this.view.linkTo({ tab: 'body' }));
  protected readonly headersTab = computed(() => this.view.linkTo({ tab: 'headers' }));
  protected readonly receiversTab = computed(() => this.view.linkTo({ tab: 'receivers' }));
  protected readonly summary = computed(() => {
    const id = this.opened.id();
    const failure = this.opened.answer()?.failure;
    const words = id === undefined ? 'None selected' : `Failure #${id}`;
    return failure ? (failure.subject ?? 'Message no longer available') : words;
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
