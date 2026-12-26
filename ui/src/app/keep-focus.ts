import { afterNextRender, ElementRef, Injector } from '@angular/core';

/** Once the button that had the focus is gone, moves it to what took its place, unless the user went elsewhere. */
export function keepFocus(
  findTarget: () => ElementRef<HTMLElement> | undefined,
  injector: Injector,
): void {
  afterNextRender(
    () => {
      if (document.activeElement === document.body) {
        findTarget()?.nativeElement.focus();
      }
    },
    { injector },
  );
}
