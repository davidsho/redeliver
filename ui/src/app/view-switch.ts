import { Component, computed, inject } from '@angular/core';
import { RouterLink } from '@angular/router';
import { CurrentView } from './current-view';

/** Switches the middle section between a stream's failures and its messages. */
@Component({
  selector: 'app-view-switch',
  imports: [RouterLink],
  template: `
    @if (address().stream) {
      <nav class="tabs" aria-label="What to list from the stream">
        @for (tab of tabs(); track tab.view) {
          <a
            [routerLink]="tab.link"
            [attr.aria-current]="address().view === tab.view ? 'true' : null"
            >{{ tab.name }}</a
          >
        }
      </nav>
    }
  `,
  styles: `
    nav {
      margin-bottom: 12px;
      padding: 0 16px;
    }
  `,
})
export class ViewSwitch {
  private readonly view = inject(CurrentView);

  protected readonly address = this.view.address;
  protected readonly tabs = computed(() => [
    { view: 'failures', name: 'Failures', link: this.view.linkToList({ view: 'failures' }) },
    { view: 'messages', name: 'Messages', link: this.view.linkToList({ view: 'messages' }) },
  ]);
}
