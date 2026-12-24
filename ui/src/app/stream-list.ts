import { NgTemplateOutlet } from '@angular/common';
import { Component, computed, inject } from '@angular/core';
import { RouterLink } from '@angular/router';
import { describePlace } from './address';
import { CurrentView } from './current-view';
import { OpenCounts } from './open-counts';
import { SectionPanel } from './section-panel';
import { TypedText } from './typed-text';

/** The section that shows where the open failures are. Choosing a stream or consumer lists its failures. */
@Component({
  selector: 'app-stream-list',
  imports: [NgTemplateOutlet, RouterLink, SectionPanel, TypedText],
  providers: [OpenCounts],
  styleUrl: './stream-list.css',
  templateUrl: './stream-list.html',
})
export class StreamList {
  protected readonly view = inject(CurrentView);
  protected readonly open = inject(OpenCounts);

  protected readonly address = this.view.address;
  private readonly place = computed(() => describePlace(this.address()));

  protected readonly summary = computed(() => {
    const words = this.open.counts() ? 'with open failures' : 'Loading…';
    return this.place() ?? (this.open.problem() ? 'Not up to date' : words);
  });
  protected readonly streamCount = computed(() => {
    const isKnown = this.place() === undefined && !this.open.problem();
    return isKnown ? this.streamsWithFailures()?.size : undefined;
  });
  private readonly streamsWithFailures = computed(() => {
    const counts = this.open.counts();
    return counts && new Set(counts.map(({ stream }) => stream));
  });
  protected readonly hasNoFailures = computed(() => this.streamsWithFailures()?.size === 0);

  /** The rows that aren't one stream. */
  protected readonly general = computed(() => {
    const { stream, consumer, find } = this.address();
    const all = find ? [] : [this.toRow('All streams')];
    // An address can hold a consumer without its stream.
    const isAnyStream = consumer !== undefined && stream === undefined && this.isFound(consumer);
    return isAnyStream ? [...all, this.toRow(this.place()!, undefined, consumer)] : all;
  });

  /** Those with open failures and the chosen one, as far as the search finds them. */
  protected readonly streams = computed(() => {
    const chosen = this.address();
    const all = new Map<string, Set<string>>();
    const add = (stream: string, consumer?: string) => {
      const consumers = all.get(stream) ?? new Set();
      all.set(stream, consumer ? consumers.add(consumer) : consumers);
    };
    this.open.counts()?.forEach(({ stream, consumer }) => add(stream, consumer));
    if (chosen.stream) {
      add(chosen.stream, chosen.consumer);
    }
    return sort(all.keys())
      .map((stream) => ({
        ...this.toRow(stream, stream),
        // A stream that is found brings all its consumers.
        consumers: sort(all.get(stream)!)
          .filter((consumer) => this.isFound(stream) || this.isFound(consumer))
          .map((consumer) => this.toRow(consumer, stream, consumer)),
      }))
      .filter(({ name, consumers }) => this.isFound(name) || consumers.length > 0);
  });

  protected search(find: string | undefined): void {
    this.view.goTo({ find }, { replace: true });
  }

  private isFound(name: string): boolean {
    return name.toLowerCase().includes((this.address().find ?? '').toLowerCase());
  }

  private toRow(name: string, stream?: string, consumer?: string) {
    const address = this.address();
    const others = address.show.filter((section) => section !== 'message');
    return {
      name,
      // Undefined until it is known, which isn't the same as 0.
      count: this.open
        .counts()
        ?.filter((each) => !stream || each.stream === stream)
        .filter((each) => !consumer || each.consumer === consumer)
        .reduce((sum, { count }) => sum + count, 0),
      isChosen: address.stream === stream && address.consumer === consumer,
      link: this.view.linkTo({
        stream,
        consumer,
        before: undefined,
        id: undefined,
        show: [...others, 'failures'],
      }),
    };
  }
}

function sort(names: Iterable<string>): string[] {
  return [...names].sort((one, other) => one.localeCompare(other));
}
