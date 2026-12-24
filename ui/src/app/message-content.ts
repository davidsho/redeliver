import { DecimalPipe } from '@angular/common';
import { Component, computed, inject, input } from '@angular/core';
import { RouterLink } from '@angular/router';
import { CurrentView } from './current-view';
import { Receivers } from './receivers';

export interface Content {
  headers: { name: string; value: string }[];
  body: { size: number; format: 'json' | 'text' | 'binary'; text: string; isCut: boolean };
}

/** The body and headers of a message, and who would receive it if it is a failure's, each in a tab. */
@Component({
  selector: 'app-message-content',
  imports: [DecimalPipe, Receivers, RouterLink],
  styleUrl: './message-content.css',
  templateUrl: './message-content.html',
})
export class MessageContent {
  private readonly view = inject(CurrentView);

  readonly content = input.required<Content>();
  /** Where to download the whole body. */
  readonly bodyUrl = input.required<string>();

  /** Only for a failure, because only those can be sent again. */
  readonly failureId = input<number>();

  /** The address can name a tab that this message doesn't have. */
  protected readonly tab = computed(() => {
    const { tab } = this.view.address();
    return tab === 'receivers' && this.failureId() === undefined ? 'body' : tab;
  });
  protected readonly bodyTab = computed(() => this.view.linkTo({ tab: 'body' }));
  protected readonly headersTab = computed(() => this.view.linkTo({ tab: 'headers' }));
  protected readonly receiversTab = computed(() => this.view.linkTo({ tab: 'receivers' }));
}
