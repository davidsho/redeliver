import {
  afterRenderEffect,
  Component,
  computed,
  effect,
  ElementRef,
  inject,
  OnDestroy,
  untracked,
} from '@angular/core';
import { Title } from '@angular/platform-browser';
import { Address, describePlace, SectionName } from './address';
import { CurrentView } from './current-view';
import { FailureList } from './failure-list';
import { LoadedFailures } from './loaded-failures';
import { LoadedMessages } from './loaded-messages';
import { Message } from './message';
import { MessageList } from './message-list';
import { OpenedFailure } from './opened-failure';
import { OpenedMessage } from './opened-message';
import { StreamList } from './stream-list';

/** What someone who is signed in sees: the sections, side by side if there is room. */
@Component({
  selector: 'app-sections',
  imports: [FailureList, Message, MessageList, StreamList],
  providers: [LoadedFailures, LoadedMessages, OpenedFailure, OpenedMessage],
  styleUrl: './sections.css',
  templateUrl: './sections.html',
})
export class Sections implements OnDestroy {
  private readonly view = inject(CurrentView);
  private readonly failure = inject(OpenedFailure);
  private readonly message = inject(OpenedMessage);
  private readonly title = inject(Title);
  private readonly element: HTMLElement = inject(ElementRef).nativeElement;
  private lastShown: SectionName[] = [];
  private lastView = this.view.address().view;
  /** What had the focus when it was hidden. */
  private hiddenFocus: Element | undefined;

  protected readonly address = this.view.address;
  protected readonly capture = inject(LoadedFailures).capture;

  private readonly shownInTitle = computed(() => {
    const { exists, view, id } = this.address();
    const place = describePlace(this.address());
    const isMessages = view === 'messages';
    const subject = isMessages ? this.message.subject() : this.failure.subject();
    const shown = this.view.shown();
    let name: string | undefined;
    if (!exists) {
      name = 'Page not found';
    } else if (id !== undefined) {
      name = `${subject ?? (isMessages ? 'Message' : 'Failure')} #${id}`;
    } else if (shown.includes('failures')) {
      const list = isMessages ? 'Messages' : 'Failures';
      name = place ? `${list} in ${place}` : list;
    } else if (shown.includes('message')) {
      name = 'Message';
    } else if (shown.includes('streams')) {
      name = 'Streams';
    }
    return name;
  });

  constructor() {
    effect(() => {
      const shown = this.shownInTitle();
      this.title.setTitle(shown ? `${shown} | Redeliver` : 'Redeliver');
    });
    // Chrome takes the focus from an element as soon as it is hidden, so afterwards is too late to look.
    this.element.addEventListener('focusout', ({ target }) => {
      this.hiddenFocus = (target as Element).closest('[hidden]') ? (target as Element) : undefined;
    });
    afterRenderEffect(() => {
      const shown = this.view.shown();
      const { view } = this.address();
      untracked(() => {
        this.keepFocus(shown);
        this.keepFocusOnSwitch(view);
      });
    });
  }

  /** Whoever signs in next may not be allowed to know what was open. */
  ngOnDestroy(): void {
    this.title.setTitle('Redeliver');
  }

  /** If what had the focus is hidden now, moves it to the section that opened instead, or to the minimised one. */
  private keepFocus(shown: SectionName[]): void {
    const opened = shown.find((name) => !this.lastShown.includes(name));
    this.lastShown = shown;
    // Other browsers leave the focus where it was for a moment.
    const hidden = this.hiddenFocus ?? document.activeElement?.closest('[hidden]');
    this.hiddenFocus = undefined;
    if (hidden && this.element.contains(hidden)) {
      const next = opened
        ? this.element.querySelector<HTMLElement>(`#${opened} h2`)
        : hidden.closest('section')?.querySelector<HTMLElement>('.strip');
      next?.focus();
    }
  }

  /** Each list has a switch of its own, so the one that had the focus is gone. */
  private keepFocusOnSwitch(view: Address['view']): void {
    if (view !== this.lastView && document.activeElement === document.body) {
      this.element.querySelector<HTMLElement>('app-view-switch [aria-current]')?.focus();
    }
    this.lastView = view;
  }
}
