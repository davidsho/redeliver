import { DatePipe, DecimalPipe } from '@angular/common';
import {
  afterRenderEffect,
  Component,
  computed,
  ElementRef,
  inject,
  untracked,
  viewChild,
} from '@angular/core';
import { RouterLink } from '@angular/router';
import { Address, FIRST_PAGE, toInstant, toLocalTime } from './address';
import { CurrentView } from './current-view';
import { LoadedMessages } from './loaded-messages';
import { OpenedMessage } from './opened-message';
import { Popup } from './popup';
import { SectionPanel } from './section-panel';
import { readStep } from './step-keys';
import { TypedText } from './typed-text';
import { ViewSwitch } from './view-switch';

/** The section that lists what the chosen stream holds, newest first. It takes the place of the failures. */
@Component({
  selector: 'app-message-list',
  imports: [DatePipe, DecimalPipe, Popup, RouterLink, SectionPanel, TypedText, ViewSwitch],
  host: { '(document:keydown)': 'stepByKey($event)' },
  styleUrls: ['./list.css', './message-list.css'],
  templateUrl: './message-list.html',
})
export class MessageList {
  private readonly view = inject(CurrentView);
  private readonly opened = inject(OpenedMessage);
  protected readonly loaded = inject(LoadedMessages);

  private readonly jump = viewChild.required(Popup);
  private readonly scroller = viewChild.required<ElementRef<HTMLElement>>('scroller');
  /** Not affected by the other sections, so that opening one doesn't move the list. */
  private readonly isShown = computed(() => this.view.shown().includes('failures'));

  protected readonly address = this.view.address;
  protected readonly toLocalTime = toLocalTime;
  protected readonly count = computed(() =>
    this.loaded.problem() ? undefined : this.loaded.count(),
  );
  protected readonly summary = computed(() => {
    const { stream } = this.address();
    const words = this.loaded.page() ? `in ${stream}` : 'Loading…';
    return this.loaded.problem() ? 'Not up to date' : stream ? words : 'No stream chosen';
  });
  protected readonly rows = computed(() => {
    const page = this.loaded.page();
    const { id, show } = this.address();
    return page?.messages.map((message) => ({
      message,
      isOpen: message.sequence === id,
      isTarget: message.sequence === page.target,
      link: this.view.linkTo({ id: message.sequence, show: [...show, 'message'] }),
    }));
  });
  protected readonly newer = computed(() =>
    this.linkToPage({ after: `${this.loaded.page()?.messages[0]?.sequence}` }),
  );
  protected readonly older = computed(() =>
    this.linkToPage({ before: `${this.loaded.page()?.messages.at(-1)?.sequence}` }),
  );
  /** Says so if the list isn't at the place that was asked for. */
  protected readonly jumpNote = computed(() => {
    const page = this.loaded.page();
    const { at, time } = this.address();
    let note: string | undefined;
    if (page?.messages.length) {
      if (at && page.target === null) {
        note = `There is no message ${at} or later. These are the newest.`;
      } else if (at && page.target !== Number(at)) {
        note = `Message ${at} isn't here. The next one is ${page.target}.`;
      } else if (time && !at && page.target === null) {
        note = 'No message was stored then or later. These are the newest.';
      }
    }
    return note;
  });
  protected readonly emptyNote = computed(() => {
    const { before, after } = this.address();
    let note = 'This stream holds no messages.';
    if (this.loaded.count()) {
      const isAtEnd = before ? 'There are no older messages.' : 'There are no newer messages.';
      note = before || after ? isAtEnd : 'No messages match this subject.';
    }
    return note;
  });

  constructor() {
    afterRenderEffect(() => {
      this.loaded.page();
      this.opened.steps();
      this.isShown();
      untracked(() => this.showPlace());
    });
  }

  protected filterSubject(subject: string | undefined): void {
    this.view.goTo({ ...FIRST_PAGE, subject }, { replace: true });
  }

  protected jumpToSequence(event: Event, at: string): void {
    event.preventDefault();
    this.jumpTo({ at });
  }

  protected jumpToTime(event: Event, time: string): void {
    event.preventDefault();
    this.jumpTo({ time: toInstant(time) });
  }

  protected showNewest(): void {
    const { before, after, at, time } = this.address();
    if (before || after || at || time) {
      this.view.goTo(FIRST_PAGE);
    } else {
      this.loaded.reload();
    }
  }

  protected stepByKey(event: KeyboardEvent): void {
    const step = readStep(event, this.scroller().nativeElement);
    const next = step && this.opened[step]();
    if (next !== undefined) {
      event.preventDefault();
      this.opened.stepTo(next);
    }
  }

  private jumpTo(place: Partial<Address>): void {
    this.jump().close();
    this.view.goTo({ ...FIRST_PAGE, ...place });
  }

  private linkToPage(place: Partial<Address>) {
    return this.view.linkTo({ ...FIRST_PAGE, ...place });
  }

  /** Shows the open message, which takes the focus along if it was in the list, or else the one that was jumped to. */
  private showPlace(): void {
    const scroller = this.scroller().nativeElement;
    const open = scroller.querySelector<HTMLElement>('[aria-current]');
    if (open) {
      open.scrollIntoView({ block: 'nearest' });
      if (scroller.contains(document.activeElement)) {
        open.focus({ preventScroll: true });
      }
    } else {
      scroller.querySelector('.target')?.scrollIntoView({ block: 'center' });
    }
  }
}
