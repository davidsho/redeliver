import {
  afterRenderEffect,
  DestroyRef,
  Directive,
  ElementRef,
  inject,
  input,
  output,
} from '@angular/core';

const MILLISECONDS_AFTER_TYPING = 300;

/** A text field whose value is in the address. It reports what was typed after a pause, or at once after Enter. */
@Directive({
  selector: 'input[appTypedText]',
  exportAs: 'typedText',
  host: { '(input)': 'wait()', '(keydown.enter)': 'apply()' },
})
export class TypedText {
  private readonly field: HTMLInputElement = inject(ElementRef).nativeElement;
  private typing: ReturnType<typeof setTimeout> | undefined;

  /** What the address holds. */
  readonly text = input.required<string | undefined>({ alias: 'appTypedText' });
  readonly typed = output<string | undefined>();

  constructor() {
    inject(DestroyRef).onDestroy(() => this.stop());
    afterRenderEffect(() => this.fill(this.text()));
  }

  /** Goes back to what the address holds. */
  forget(): void {
    this.stop();
    this.fill(this.text());
  }

  protected wait(): void {
    this.stop();
    this.typing = setTimeout(() => this.apply(), MILLISECONDS_AFTER_TYPING);
  }

  protected apply(): void {
    this.stop();
    const text = this.field.value.trim() || undefined;
    if (text !== this.text()) {
      this.typed.emit(text);
    }
  }

  private stop(): void {
    clearTimeout(this.typing);
    this.typing = undefined;
  }

  /** Leaves the field alone while someone types, or it would undo their last letters. */
  private fill(text = ''): void {
    if (this.typing === undefined && this.field.value.trim() !== text) {
      this.field.value = text;
    }
  }
}
