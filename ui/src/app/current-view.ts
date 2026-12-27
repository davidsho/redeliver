import { computed, DestroyRef, inject, Injectable, signal } from '@angular/core';
import { toSignal } from '@angular/core/rxjs-interop';
import { NavigationEnd, Router, UrlTree } from '@angular/router';
import { filter, map } from 'rxjs';
import { Address, addressOf, FIRST_PAGE, readAddress, SectionName } from './address';

/** What the page shows, which is whatever its address says. */
@Injectable({ providedIn: 'root' })
export class CurrentView {
  private readonly router = inject(Router);
  private readonly url = toSignal(
    this.router.events.pipe(
      filter((event) => event instanceof NavigationEnd),
      map(() => this.router.url),
    ),
    { initialValue: this.router.url },
  );

  readonly address = computed(() => this.read(this.url()));

  /** Too narrow for two sections side by side. */
  readonly isNarrow = signal(false);

  /** The sections that are open. If only one fits, that is the last, because each is chosen from the one before. */
  readonly shown = computed(() => {
    const { show } = this.address();
    return this.isNarrow() ? show.slice(-1) : show;
  });

  constructor() {
    const narrow = matchMedia('(width < 900px)');
    const update = () => this.isNarrow.set(narrow.matches);
    update();
    narrow.addEventListener('change', update);
    inject(DestroyRef).onDestroy(() => narrow.removeEventListener('change', update));
  }

  read(url: string): Address {
    const { root, queryParams } = this.router.parseUrl(url);
    const segments = root.children['primary']?.segments ?? [];
    return readAddress(`/${segments.map(({ path }) => path).join('/')}`, queryParams);
  }

  /** The address of this view with a change, for a link. */
  linkTo(change: Partial<Address>): UrlTree {
    const { path, queryParams } = addressOf({ ...this.address(), ...change });
    return this.router.createUrlTree([path], { queryParams });
  }

  /** The address of a list from its start, with nothing chosen from it yet. */
  linkToList(change: Partial<Address>): UrlTree {
    const others = this.address().show.filter((section) => section !== 'message');
    return this.linkTo({ ...FIRST_PAGE, id: undefined, show: [...others, 'failures'], ...change });
  }

  /** Back undoes this, unless it replaces the current step. */
  async goTo(change: Partial<Address>, { replace = false } = {}): Promise<void> {
    await this.router.navigateByUrl(this.linkTo(change), { replaceUrl: replace });
  }

  open(name: SectionName): Promise<void> {
    return this.goTo({ show: this.isNarrow() ? [name] : [...this.address().show, name] });
  }

  minimise(name: SectionName): Promise<void> {
    const others = this.shown().filter((shown) => shown !== name);
    return this.goTo({ show: others }, { replace: true });
  }
}
