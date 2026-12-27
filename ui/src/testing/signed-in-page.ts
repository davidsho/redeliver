import { Location } from '@angular/common';
import { provideHttpClient } from '@angular/common/http';
import {
  HttpTestingController,
  provideHttpClientTesting,
  TestRequest,
} from '@angular/common/http/testing';
import { TestBed } from '@angular/core/testing';
import { Router } from '@angular/router';
import { RouterTestingHarness } from '@angular/router/testing';
import { SectionName } from '../app/address';
import { provideAppRouter } from '../app/app.routes';
import { SignedInUser, User } from '../app/signed-in-user';

export const FAILURE = {
  id: 7,
  kind: 'terminated',
  stream: 'ORDERS',
  consumer: 'billing',
  sequence: 42,
  deliveries: 3,
  reason: 'no such customer',
  announcedAt: '2026-12-24T08:00:00Z',
  subject: 'orders.eu.paid',
  isMessageAvailable: true,
  status: 'open',
  version: 0,
};

export const STORED = {
  sequence: 42,
  subject: 'orders.eu.paid',
  storedAt: '2026-12-24T08:00:00Z',
  size: 5,
};

export const RUNNING = { state: 'running', stream: null as string | null };

/** What the page needs from a browser and jsdom doesn't have. */
export function simulateLayout({ isNarrow = false } = {}): void {
  globalThis.matchMedia = () =>
    ({
      matches: isNarrow,
      addEventListener: () => undefined,
      removeEventListener: () => undefined,
    }) as unknown as MediaQueryList;
  Element.prototype.scrollIntoView = () => undefined;
  // Chrome takes the focus from an element as soon as it is hidden.
  Object.defineProperty(HTMLElement.prototype, 'hidden', {
    configurable: true,
    get(this: HTMLElement) {
      return this.hasAttribute('hidden');
    },
    set(this: HTMLElement, isHidden: boolean) {
      this.toggleAttribute('hidden', isHidden);
      if (isHidden && this.contains(document.activeElement)) {
        (document.activeElement as HTMLElement).blur();
      }
    },
  });
}

/**
 * The page as someone who is signed in sees it, with a server that the test plays. The test must use fake timers.
 */
export class SignedInPage {
  private constructor(
    private readonly harness: RouterTestingHarness,
    readonly http: HttpTestingController,
    private readonly letTimePass: (milliseconds: number) => Promise<unknown>,
  ) {}

  static async open(
    address: string,
    letTimePass: (milliseconds: number) => Promise<unknown>,
    { isNarrow = false, role = 'operator' as User['role'] } = {},
  ): Promise<SignedInPage> {
    simulateLayout({ isNarrow });
    TestBed.configureTestingModule({
      providers: [provideHttpClient(), provideHttpClientTesting(), provideAppRouter()],
    });
    const http = TestBed.inject(HttpTestingController);
    TestBed.inject(SignedInUser).user.set({
      username: 'david',
      role,
      mustChangePassword: false,
      usesSingleSignOn: false,
    });
    // The app does this when it starts, for Back to work.
    TestBed.inject(Router).setUpLocationChangeListener();
    const page = new SignedInPage(await RouterTestingHarness.create(address), http, letTimePass);
    document.body.append(page.harness.fixture.nativeElement);
    await page.wait();
    return page;
  }

  get address(): string {
    return decodeURIComponent(TestBed.inject(Router).url);
  }

  get element(): HTMLElement {
    this.harness.detectChanges();
    return this.harness.routeNativeElement!;
  }

  get text(): string {
    return readShown(this.element);
  }

  async goBack(): Promise<void> {
    TestBed.inject(Location).back();
    await this.wait();
  }

  close(): void {
    this.harness.fixture.destroy();
  }

  /**
   * Also gives a new address time to load, which takes a few rounds of timers and rendering. Fake
   * intervals take at least a millisecond.
   */
  async wait(milliseconds = 0): Promise<void> {
    for (const time of [milliseconds, 1, 1]) {
      this.harness.detectChanges();
      await this.letTimePass(time);
    }
    this.harness.detectChanges();
  }

  section(name: SectionName): HTMLElement {
    return this.element.querySelector(`#${name}`)!;
  }

  textOf(name: SectionName): string {
    return readShown(this.section(name));
  }

  isOpen(name: SectionName): boolean {
    return this.section(name).querySelector('[aria-expanded="false"]')!.hasAttribute('hidden');
  }

  /** Finds a button or link by its label or text, or else by the start of either. */
  control(label: string): HTMLElement {
    const shown = [...this.element.querySelectorAll<HTMLElement>('button, a')]
      .filter((each) => !each.closest('[hidden]'))
      .map((each) => ({ each, text: each.getAttribute('aria-label') ?? readShown(each) }));
    const found = (
      shown.find(({ text }) => text === label) ?? shown.find(({ text }) => text.startsWith(label))
    )?.each;
    if (!found) {
      throw new Error(`There is no button or link "${label}".`);
    }
    return found;
  }

  has(label: string): boolean {
    return [...this.element.querySelectorAll('button, a')].some(
      (each) => !each.closest('[hidden]') && readShown(each).startsWith(label),
    );
  }

  async click(label: string): Promise<void> {
    this.control(label).click();
    await this.wait();
  }

  async press(key: string, target: Element = document.body, init: KeyboardEventInit = {}) {
    target.dispatchEvent(new KeyboardEvent('keydown', { key, bubbles: true, ...init }));
    await this.wait();
  }

  field(name: string): HTMLInputElement {
    return this.element.querySelector(`[name="${name}"], #${name}`)!;
  }

  type(name: string, text: string): void {
    this.field(name).value = text;
    this.field(name).dispatchEvent(new Event('input', { bubbles: true }));
  }

  async choose(status: string): Promise<void> {
    const select = this.element.querySelector('select')!;
    select.value = status;
    select.dispatchEvent(new Event('change'));
    await this.wait();
  }

  listRequest(): TestRequest {
    return this.http.expectOne((sent) => sent.url === '/api/failures');
  }

  changesRequest(): TestRequest {
    return this.http.expectOne((sent) => sent.url === '/api/failures/changes');
  }

  async answerList(
    failures: object[],
    { capture = RUNNING, hasOlder = false, count = failures.length, lastId = 100 } = {},
  ): Promise<void> {
    this.listRequest().flush({ capture, failures, hasOlder, count, lastId });
    await this.wait();
  }

  async answerChanges(count: number, added: number, capture = RUNNING): Promise<void> {
    this.changesRequest().flush({ capture, count, new: added });
    await this.wait();
  }

  countsRequest(): TestRequest {
    return this.http.expectOne('/api/failures/counts');
  }

  async answerCounts(counts: object[]): Promise<void> {
    this.countsRequest().flush(counts);
    await this.wait();
  }

  async answerCopies(copies: object[]): Promise<void> {
    this.http.expectOne('/api/copies').flush(copies);
    await this.wait();
  }

  messagesRequest(stream = 'ORDERS'): TestRequest {
    return this.http.expectOne((sent) => sent.url === `/api/streams/${stream}/messages`);
  }

  async answerMessages(
    messages: object[],
    {
      count = messages.length,
      target = null as number | null,
      hasNewer = false,
      hasOlder = false,
    } = {},
  ): Promise<void> {
    const stream = { name: 'ORDERS', messages: count };
    this.messagesRequest().flush({ stream, messages, target, hasNewer, hasOlder });
    await this.wait();
  }

  async answerMessage(message: object, content: object): Promise<void> {
    const { sequence } = message as { sequence: number };
    this.http.expectOne(`/api/streams/ORDERS/messages/${sequence}`).flush({ message, content });
    await this.wait();
  }

  async answerFailure(failure: object, message: object | null): Promise<void> {
    const { id } = failure as { id: number };
    this.http.expectOne(`/api/failures/${id}`).flush({ failure, message });
    await this.wait();
  }

  async answerReceivers(id: number, receivers: object[]): Promise<void> {
    this.http.expectOne(`/api/failures/${id}/receivers`).flush(receivers);
    await this.wait();
  }
}

/** Leaves out what is hidden. */
function readShown(element: Element): string {
  const copy = element.cloneNode(true) as Element;
  copy.querySelectorAll('[hidden]').forEach((hidden) => hidden.remove());
  return copy.textContent.replace(/\s+/g, ' ').trim();
}
