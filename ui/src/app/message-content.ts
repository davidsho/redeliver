import { DecimalPipe } from '@angular/common';
import { Component, computed, inject, input } from '@angular/core';
import { RouterLink } from '@angular/router';
import { CurrentView } from './current-view';

export interface Content {
  headers: { name: string; value: string }[];
  body: { size: number; format: 'json' | 'text' | 'binary'; text: string; isCut: boolean };
}

/** The body and headers of a message, each in a tab. */
@Component({
  selector: 'app-message-content',
  imports: [DecimalPipe, RouterLink],
  styleUrl: './message-content.css',
  templateUrl: './message-content.html',
})
export class MessageContent {
  private readonly view = inject(CurrentView);

  readonly content = input.required<Content>();
  /** Where to download the whole body. */
  readonly bodyUrl = input.required<string>();

  protected readonly address = this.view.address;
  protected readonly bodyTab = computed(() => this.view.linkTo({ tab: 'body' }));
  protected readonly headersTab = computed(() => this.view.linkTo({ tab: 'headers' }));
}
