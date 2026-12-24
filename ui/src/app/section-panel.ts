import { Component, computed, inject, input } from '@angular/core';
import { SectionName } from './address';
import { CurrentView } from './current-view';

/** A section of the page. Minimised, it is a button that opens it and says in short what is in it. */
@Component({
  selector: 'app-section-panel',
  styleUrl: './section-panel.css',
  templateUrl: './section-panel.html',
})
export class SectionPanel {
  protected readonly view = inject(CurrentView);

  readonly name = input.required<SectionName>();
  readonly heading = input.required<string>();
  /** What an open section shows, instead of its heading. */
  readonly showing = input<string>();
  /** Comes before the summary, in large type if there is room. */
  readonly count = input<number>();
  readonly summary = input.required<string>();
  readonly hint = input.required<string>();

  protected readonly isOpen = computed(() => this.view.shown().includes(this.name()));
}
