import { NgTemplateOutlet } from '@angular/common';
import { Component, computed, inject } from '@angular/core';
import { RouterLink } from '@angular/router';
import { describePlace } from './address';
import { AllStreams } from './all-streams';
import { Copies } from './copies';
import { CurrentView } from './current-view';
import { OpenCounts } from './open-counts';
import { SectionPanel } from './section-panel';
import { TypedText } from './typed-text';

/**
 * The section that shows where the open failures are, or every stream. Choosing a stream or consumer lists its failures,
 * or the stream's messages if messages are listed already.
 */
@Component({
  selector: 'app-stream-list',
  imports: [Copies, NgTemplateOutlet, RouterLink, SectionPanel, TypedText],
  providers: [AllStreams, OpenCounts],
  styleUrl: './stream-list.css',
  templateUrl: './stream-list.html',
})
export class StreamList {
  private readonly view = inject(CurrentView);
  protected readonly open = inject(OpenCounts);
  protected readonly every = inject(AllStreams);

  protected readonly address = this.view.address;
  private readonly place = computed(() => describePlace(this.address()));

  private readonly problem = computed(() => this.open.problem() ?? this.every.problem());
  protected readonly summary = computed(() => {
    const isAll = this.every.isWanted();
    const words = isAll ? 'streams' : 'with open failures';
    const progress = this.names() ? words : 'Loading…';
    return this.place() ?? (this.problem() ? 'Not up to date' : progress);
  });
  protected readonly streamCount = computed(() => {
    const isKnown = this.place() === undefined && !this.problem();
    return isKnown ? this.names()?.size : undefined;
  });
  /** The streams to list, apart from the chosen one. Undefined until all of them are known. */
  private readonly names = computed(() => {
    const failing = this.open.counts()?.map(({ stream }) => stream);
    const all = this.every.isWanted() ? this.every.streams()?.map(({ name }) => name) : [];
    return failing && all && new Set([...failing, ...all]);
  });
  protected readonly hasNoStreams = computed(() => this.names()?.size === 0);

  /** The rows that aren't one stream. */
  protected readonly general = computed(() => {
    const { stream, consumer, find } = this.address();
    const all = find ? [] : [this.toRow('All streams')];
    // An address can hold a consumer without its stream.
    const isAnyStream = consumer !== undefined && stream === undefined && this.isFound(consumer);
    return isAnyStream ? [...all, this.toRow(this.place()!, undefined, consumer)] : all;
  });

  /** Those with open failures or every one, and the chosen one, as far as the search finds them. */
  protected readonly streams = computed(() => {
    const chosen = this.address();
    const all = new Map<string, Set<string>>();
    const add = (stream: string, consumer?: string) => {
      const consumers = all.get(stream) ?? new Set();
      all.set(stream, consumer ? consumers.add(consumer) : consumers);
    };
    this.open.counts()?.forEach(({ stream, consumer }) => add(stream, consumer));
    this.every.streams()?.forEach(({ name }) => add(name));
    if (chosen.stream) {
      add(chosen.stream, chosen.consumer);
    }
    return sort(all.keys())
      .map((stream) => ({
        ...this.toRow(stream, stream),
        messages: this.every.streams()?.find(({ name }) => name === stream)?.messages,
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

  protected listEvery(isWanted: boolean): void {
    this.view.goTo({ streams: isWanted ? 'all' : undefined });
  }

  private isFound(name: string): boolean {
    return name.toLowerCase().includes((this.address().find ?? '').toLowerCase());
  }

  private toRow(name: string, stream?: string, consumer?: string) {
    const address = this.address();
    return {
      name,
      // Undefined until it is known, which isn't the same as 0.
      count: this.open
        .counts()
        ?.filter((each) => !stream || each.stream === stream)
        .filter((each) => !consumer || each.consumer === consumer)
        .reduce((sum, { count }) => sum + count, 0),
      isChosen: address.stream === stream && address.consumer === consumer,
      // Only a stream has messages to list.
      link: this.view.linkToList({
        stream,
        consumer,
        view: stream && !consumer ? address.view : 'failures',
      }),
    };
  }
}

function sort(names: Iterable<string>): string[] {
  return [...names].sort((one, other) => one.localeCompare(other));
}
