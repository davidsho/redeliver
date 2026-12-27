import { DatePipe, formatDate, TitleCasePipe } from '@angular/common';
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
import { describePlace, Filter, isFiltered, toInstant, toLocalTime } from './address';
import { CurrentView } from './current-view';
import { describeCause } from './failure';
import { LoadedFailures } from './loaded-failures';
import { OpenedFailure } from './opened-failure';
import { Popup } from './popup';
import { SectionPanel } from './section-panel';
import { SignedInUser } from './signed-in-user';
import { readStep } from './step-keys';
import { TypedText } from './typed-text';
import { ViewSwitch } from './view-switch';

const MILLISECONDS_IN_AN_HOUR = 3_600_000;
const TIME_FORMAT = 'd MMM, HH:mm';
const NO_FILTER = {
  subject: undefined,
  from: undefined,
  until: undefined,
  status: undefined,
};

/** The section that lists the messages that consumers gave up on, newest first. */
@Component({
  selector: 'app-failure-list',
  imports: [DatePipe, Popup, RouterLink, SectionPanel, TitleCasePipe, TypedText, ViewSwitch],
  host: {
    '(document:keydown)': 'stepByKey($event)',
  },
  styleUrl: './list.css',
  templateUrl: './failure-list.html',
})
export class FailureList {
  private readonly view = inject(CurrentView);
  private readonly opened = inject(OpenedFailure);
  private readonly mayReplay = inject(SignedInUser).canReplayAndDiscard;
  protected readonly loaded = inject(LoadedFailures);

  private readonly times = viewChild.required(Popup);
  private readonly scroller = viewChild.required<ElementRef<HTMLElement>>('scroller');
  /** The page that new failures were asked for from, until they are listed. */
  private pageToAddTo: unknown;

  /** Not affected by the other sections, so that opening one doesn't move the list. */
  private readonly isShown = computed(() => this.view.shown().includes('failures'));

  protected readonly address = this.view.address;
  protected readonly place = computed(() => describePlace(this.address()));
  protected readonly isFiltered = computed(() => isFiltered(this.address()));
  /** False if "Clear filters" would change nothing. */
  protected readonly canClear = computed(
    () => this.isFiltered() || (this.address().status ?? 'open') !== 'open',
  );
  /** What to replay all of. Undefined if that isn't possible. */
  protected readonly toReplay = computed(() => {
    const { stream, consumer, subject, from, until, status = 'open' } = this.address();
    return this.mayReplay() && status === 'open' && this.loaded.count()
      ? { stream, consumer, subject, from, until }
      : undefined;
  });
  protected readonly summary = computed(() => {
    const words = this.canClear() || this.place() ? 'match' : 'open';
    return this.loaded.problem() ? 'Not up to date' : this.loaded.page() ? words : 'Loading…';
  });
  protected readonly count = computed(() =>
    this.loaded.problem() ? undefined : this.loaded.count(),
  );
  protected readonly rows = computed(() =>
    this.loaded.page()?.failures.map((failure) => ({
      failure,
      cause: describeCause(failure),
      isOpen: failure.id === this.address().id,
      link: this.view.linkTo({ id: failure.id, show: [...this.address().show, 'message'] }),
    })),
  );
  protected readonly newest = computed(() => this.view.linkTo({ before: undefined }));
  protected readonly older = computed(() => {
    const page = this.loaded.page();
    return page?.hasOlder ? this.view.linkTo({ before: `${page.failures.at(-1)!.id}` }) : undefined;
  });
  protected readonly unfiltered = computed(() =>
    this.view.linkTo({ ...NO_FILTER, before: undefined }),
  );
  protected readonly timeSummary = computed(() => {
    const { from, until } = this.address();
    const format = (time: string) => formatDate(time, TIME_FORMAT, 'en-US');
    const start = from ? `Since ${format(from)}` : 'Any time';
    const end = until ? `Until ${format(until)}` : start;
    return from && until ? `${format(from)} to ${format(until)}` : end;
  });
  protected readonly timeFormat = TIME_FORMAT;
  protected readonly toLocalTime = toLocalTime;

  constructor() {
    afterRenderEffect(() => {
      this.loaded.page();
      this.opened.steps();
      this.isShown();
      untracked(() => this.showPlace());
    });
  }

  protected filter(change: Filter): void {
    this.view.goTo({ ...change, before: undefined });
  }

  protected filterSubject(subject: string | undefined): void {
    this.view.goTo({ subject, before: undefined }, { replace: true });
  }

  protected filterLastHours(hours: number): void {
    const from = new Date(Date.now() - hours * MILLISECONDS_IN_AN_HOUR).toISOString();
    this.filterTimes({ from, until: undefined });
  }

  protected applyTimes(event: Event, from: string, until: string): void {
    event.preventDefault();
    const address = this.address();
    // The fields hold only seconds, so an unchanged one mustn't replace a more exact time. Compares times, because the
    // browser may shorten the text.
    const read = (field: string, current: string | undefined) =>
      toInstant(field) === toInstant(toLocalTime(current)) ? current : toInstant(field);
    this.filterTimes({ from: read(from, address.from), until: read(until, address.until) });
  }

  protected addNew(): void {
    this.pageToAddTo = this.loaded.page();
    this.loaded.reload();
  }

  protected stepByKey(event: KeyboardEvent): void {
    const step = readStep(event, this.scroller().nativeElement);
    const next = step && this.opened[step]();
    if (next !== undefined) {
      event.preventDefault();
      this.opened.stepTo(next);
    }
  }

  private filterTimes(change: Filter): void {
    this.times().close();
    this.filter(change);
  }

  /** Shows the first of the new failures, or else the open one, which takes the focus along if it was in the list. */
  private showPlace(): void {
    const scroller = this.scroller().nativeElement;
    const row = scroller.querySelector<HTMLElement>('[aria-current]');
    if (this.pageToAddTo && this.pageToAddTo !== this.loaded.page()) {
      this.pageToAddTo = undefined;
      scroller.scrollTop = 0;
      // The button that had the focus is gone.
      scroller.querySelector('a')?.focus({ preventScroll: true });
    } else if (row) {
      row.scrollIntoView({ block: 'nearest' });
      if (scroller.contains(document.activeElement)) {
        row.focus({ preventScroll: true });
      }
    }
  }
}
