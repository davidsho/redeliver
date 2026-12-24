import { DatePipe, formatDate, TitleCasePipe } from '@angular/common';
import {
  afterRenderEffect,
  Component,
  computed,
  DestroyRef,
  ElementRef,
  inject,
  untracked,
  viewChild,
} from '@angular/core';
import { RouterLink } from '@angular/router';
import { Filter, isFiltered, toInstant } from './address';
import { CurrentView } from './current-view';
import { describeCause } from './failure';
import { LoadedFailures } from './loaded-failures';
import { OpenedFailure } from './opened-failure';
import { SectionPanel } from './section-panel';

const MILLISECONDS_AFTER_TYPING = 300;
const MILLISECONDS_IN_AN_HOUR = 3_600_000;
const TIME_FORMAT = 'd MMM, HH:mm';
const NO_FILTER = {
  stream: undefined,
  consumer: undefined,
  subject: undefined,
  from: undefined,
  until: undefined,
  status: undefined,
};

/** The section that lists the messages that consumers gave up on, newest first. */
@Component({
  selector: 'app-failure-list',
  imports: [DatePipe, RouterLink, SectionPanel, TitleCasePipe],
  host: {
    '(document:click)': 'closeTimes($event)',
    '(document:keydown)': 'stepByKey($event)',
    '(keydown.escape)': 'closeTimesByKey()',
  },
  styleUrl: './failure-list.css',
  templateUrl: './failure-list.html',
})
export class FailureList {
  private readonly view = inject(CurrentView);
  private readonly opened = inject(OpenedFailure);
  protected readonly loaded = inject(LoadedFailures);

  private readonly filters = viewChild.required<ElementRef<HTMLFormElement>>('filters');
  private readonly times = viewChild.required<ElementRef<HTMLDetailsElement>>('times');
  private readonly scroller = viewChild.required<ElementRef<HTMLElement>>('scroller');
  private typing: ReturnType<typeof setTimeout> | undefined;
  /** The page that new failures were asked for from, until they are listed. */
  private pageToAddTo: unknown;

  /** Not affected by the other sections, so that opening one doesn't move the list. */
  private readonly isShown = computed(() => this.view.shown().includes('failures'));

  protected readonly address = this.view.address;
  protected readonly isFiltered = computed(() => isFiltered(this.address()));
  /** False if "Clear filters" would change nothing. */
  protected readonly canClear = computed(
    () => this.isFiltered() || (this.address().status ?? 'open') !== 'open',
  );
  protected readonly summary = computed(() => {
    const words = this.canClear() ? 'match' : 'open';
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
    inject(DestroyRef).onDestroy(() => this.stopTyping());
    afterRenderEffect(() => this.fillTextFields(this.address()));
    afterRenderEffect(() => {
      this.loaded.page();
      this.opened.steps();
      this.isShown();
      untracked(() => this.showPlace());
    });
  }

  /** Waits until the typing pauses. */
  protected type(): void {
    this.stopTyping();
    this.typing = setTimeout(() => this.applyText(), MILLISECONDS_AFTER_TYPING);
  }

  protected submit(event: Event): void {
    event.preventDefault();
    this.applyText();
  }

  protected stopTyping(): void {
    clearTimeout(this.typing);
    this.typing = undefined;
  }

  protected filter(change: Filter): void {
    this.view.goTo({ ...change, before: undefined });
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

  protected closeTimes({ target }: Event): void {
    const times = this.times().nativeElement;
    if (!times.contains(target as Node)) {
      times.open = false;
    }
  }

  protected closeTimesByKey(): void {
    const times = this.times().nativeElement;
    if (times.open) {
      times.open = false;
      times.querySelector('summary')!.focus();
    }
  }

  protected addNew(): void {
    this.pageToAddTo = this.loaded.page();
    this.loaded.reload();
  }

  /** J and K everywhere, and the arrow keys in the list, but not while they mean something else. */
  protected stepByKey(event: KeyboardEvent): void {
    const target = event.target as Element;
    const isTyping = target.closest?.('input, select, textarea') != null;
    const hasModifier = event.ctrlKey || event.metaKey || event.altKey;
    const isInList = this.scroller().nativeElement.contains(target);
    const key = event.key.toLowerCase();
    const isOlder = key === 'j' || (isInList && key === 'arrowdown');
    const isNewer = key === 'k' || (isInList && key === 'arrowup');
    const next = isOlder ? this.opened.older() : isNewer ? this.opened.newer() : undefined;
    if (next !== undefined && !isTyping && !hasModifier) {
      event.preventDefault();
      this.opened.stepTo(next);
    }
  }

  private filterTimes(change: Filter): void {
    this.closeTimesByKey();
    this.filter(change);
  }

  private applyText(): void {
    this.stopTyping();
    const form = new FormData(this.filters().nativeElement);
    const read = (name: string) => (form.get(name) as string).trim() || undefined;
    const text = {
      stream: read('stream'),
      consumer: read('consumer'),
      subject: read('subject'),
    };
    const { stream, consumer, subject } = this.address();
    if (JSON.stringify(text) !== JSON.stringify({ stream, consumer, subject })) {
      this.view.goTo({ ...text, before: undefined }, { replace: true });
    }
  }

  /** Leaves the fields alone while someone types, or it would undo their last letters. */
  private fillTextFields({ stream = '', consumer = '', subject = '' }: Filter): void {
    const fields = this.filters().nativeElement;
    for (const [name, value] of Object.entries({ stream, consumer, subject })) {
      const field = fields.elements.namedItem(name) as HTMLInputElement;
      if (this.typing === undefined && field.value.trim() !== value) {
        field.value = value;
      }
    }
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

/** What a date and time field needs. */
function toLocalTime(instant: string | undefined): string {
  return instant ? formatDate(instant, "yyyy-MM-dd'T'HH:mm:ss", 'en-US') : '';
}
