import { Directive, ElementRef, inject } from '@angular/core';

/** Lets a click elsewhere or Escape close what a button in a toolbar opened. */
@Directive({
  selector: 'details[appPopup]',
  host: { '(document:click)': 'closeFor($event)', '(keydown.escape)': 'close()' },
})
export class Popup {
  private readonly details: HTMLDetailsElement = inject(ElementRef).nativeElement;

  /** Goes back to its button, because what had the focus is hidden now. */
  close(): void {
    if (this.details.open) {
      this.details.open = false;
      this.details.querySelector('summary')!.focus();
    }
  }

  protected closeFor({ target }: Event): void {
    if (!this.details.contains(target as Node)) {
      this.details.open = false;
    }
  }
}
