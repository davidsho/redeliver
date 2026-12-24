import { provideHttpClient } from '@angular/common/http';
import {
  HttpTestingController,
  provideHttpClientTesting,
  TestRequest,
} from '@angular/common/http/testing';
import { TestBed } from '@angular/core/testing';
import { provideRouter, Router } from '@angular/router';
import { RouterTestingHarness } from '@angular/router/testing';
import { FailureList } from './failures';
import { SessionEnded } from './session-ended';

const FAILURE = {
  id: 7,
  kind: 'terminated',
  stream: 'ORDERS',
  consumer: 'billing',
  sequence: 42,
  deliveries: 3,
  reason: 'no such customer',
  announcedAt: '2026-12-24T08:00:00Z',
  subject: 'ORDERS.created',
  isMessageAvailable: true,
  status: 'open',
};

describe('FailureList', () => {
  let harness: RouterTestingHarness;
  let http: HttpTestingController;

  beforeEach(() => {
    vi.useFakeTimers();
    TestBed.configureTestingModule({
      providers: [
        provideHttpClient(),
        provideHttpClientTesting(),
        provideRouter([{ path: '', component: FailureList }]),
      ],
    });
    http = TestBed.inject(HttpTestingController);
  });

  afterEach(() => {
    harness.fixture.destroy();
    vi.useRealTimers();
  });

  async function open(address = '/'): Promise<void> {
    harness = await RouterTestingHarness.create(address);
    await vi.advanceTimersByTimeAsync(0);
  }

  function page(): HTMLElement {
    harness.detectChanges();
    return harness.routeNativeElement!;
  }

  function pageText(): string {
    return page().textContent ?? '';
  }

  function field(label: string): HTMLInputElement {
    const found = [...page().querySelectorAll('label')].find((each) =>
      each.textContent?.trim().startsWith(label),
    )!;
    return page().querySelector(`#${found.htmlFor}`)!;
  }

  function request(): TestRequest {
    return http.expectOne((sent) => sent.url === '/api/failures');
  }

  function answer(
    failures: object[],
    { state = 'running', stream = null as string | null, hasOlder = false } = {},
  ): void {
    request().flush({ capture: { state, stream }, failures, hasOlder });
  }

  async function click(label: string): Promise<void> {
    const buttons = [...page().querySelectorAll('button')];
    buttons.find((button) => button.textContent?.trim() === label)!.click();
    await vi.advanceTimersByTimeAsync(0);
  }

  it('shows what failed, where and why', async () => {
    await open();
    answer([FAILURE]);

    const text = pageText();
    for (const shown of ['ORDERS', 'billing', '42', '3', 'ORDERS.created', 'no such customer']) {
      expect(text).toContain(shown);
    }
    expect(text).toContain('2026');
  });

  it('says when a message reached the delivery limit', async () => {
    await open();
    answer([{ ...FAILURE, kind: 'deliveryLimit', reason: null }]);

    expect(pageText()).toContain('Reached the delivery limit');
  });

  it('says when a message is no longer available', async () => {
    await open();
    answer([{ ...FAILURE, subject: null, isMessageAvailable: false }]);

    expect(pageText()).toContain('Message no longer available');
  });

  it('says when there are no failures', async () => {
    await open();
    answer([]);

    expect(pageText()).toContain('No failures');
  });

  it('names the stream that keeps it from capturing, and still shows the failures it has', async () => {
    await open();
    answer([FAILURE], { state: 'blockedByStream', stream: 'AUDIT' });

    expect(pageText()).toContain('AUDIT');
    expect(pageText()).toContain("aren't being captured");
    expect(pageText()).toContain('billing');
  });

  it('says when capture is not running, and where to look', async () => {
    await open();
    answer([], { state: 'notRunning' });

    expect(pageText()).toContain("aren't being captured at the moment");
    expect(pageText()).toContain('log');
  });

  it('shows new failures without a reload, and marks those requests as automatic', async () => {
    await open();
    const first = request();
    expect(first.request.headers.has('Redeliver-Automatic')).toBe(false);
    first.flush({ capture: { state: 'running', stream: null }, failures: [], hasOlder: false });

    vi.advanceTimersByTime(3000);
    const second = request();
    expect(second.request.headers.has('Redeliver-Automatic')).toBe(true);
    second.flush({
      capture: { state: 'running', stream: null },
      failures: [FAILURE],
      hasOlder: false,
    });

    expect(pageText()).toContain('billing');
  });

  it('goes to older failures and back to the newest', async () => {
    await open();
    answer([FAILURE], { hasOlder: true });
    await click('Older');
    const older = request();
    expect(older.request.params.get('before')).toBe('7');
    older.flush({
      capture: { state: 'running', stream: null },
      failures: [{ ...FAILURE, id: 6, consumer: 'shipping' }],
      hasOlder: false,
    });
    expect(pageText()).toContain('shipping');

    await click('Newest');
    expect(request().request.params.has('before')).toBe(false);
  });

  it('keeps the list when a refresh fails, says it is out of date, and recovers', async () => {
    await open();
    answer([FAILURE]);
    vi.advanceTimersByTime(3000);
    request().flush(
      { detail: "Redeliver can't use its database at the moment." },
      { status: 503, statusText: 'Service Unavailable' },
    );
    expect(pageText()).toContain("isn't up to date");
    expect(pageText()).toContain("can't use its database");
    expect(pageText()).toContain('billing');

    vi.advanceTimersByTime(3000);
    answer([FAILURE]);
    expect(pageText()).not.toContain("isn't up to date");
  });

  it('tells the page when the session has ended', async () => {
    await open();
    let ended = false;
    TestBed.inject(SessionEnded).subscribe(() => (ended = true));

    request().flush(null, { status: 401, statusText: 'Unauthorized' });

    expect(ended).toBe(true);
  });

  it('filters by everything in the form, and keeps it in the address', async () => {
    await open('/?before=7');
    request().flush(null, { status: 503, statusText: 'Service Unavailable' });
    field('Stream').value = ' ORDERS ';
    field('Consumer').value = 'billing';
    field('Subject').value = 'orders.*.created';
    field('From').value = '2026-12-24T08:00';
    field('Until').value = '2026-12-24T09:30:15';
    field('Status').value = 'open';

    await click('Filter');

    const from = new Date(2026, 11, 24, 8, 0).toISOString();
    const until = new Date(2026, 11, 24, 9, 30, 15).toISOString();
    const sent = request().request.params;
    expect(Object.fromEntries(sent.keys().map((key) => [key, sent.get(key)]))).toEqual({
      stream: 'ORDERS',
      consumer: 'billing',
      subject: 'orders.*.created',
      from,
      until,
      status: 'open',
    });
    expect(TestBed.inject(Router).parseUrl(TestBed.inject(Router).url).queryParams).toEqual({
      stream: 'ORDERS',
      consumer: 'billing',
      subject: 'orders.*.created',
      from,
      until,
      status: 'open',
    });
  });

  it('shows the same list and form to someone who opens the address', async () => {
    const from = new Date(2026, 11, 24, 8, 0).toISOString();
    await open(`/?stream=ORDERS&subject=orders.%3E&status=open&from=${from}`);

    const sent = request().request.params;
    expect(sent.get('stream')).toBe('ORDERS');
    expect(sent.get('subject')).toBe('orders.>');
    expect(sent.get('from')).toBe(from);
    expect(field('Stream').value).toBe('ORDERS');
    expect(field('Subject').value).toBe('orders.>');
    expect(field('Status').value).toBe('open');
    expect(new Date(field('From').value).toISOString()).toBe(from);
  });

  it('ignores a time in the address that is not one', async () => {
    await open('/?from=yesterday');

    expect(request().request.params.has('from')).toBe(false);
    expect(field('From').value).toBe('');
  });

  it('says when no failures match, which is not the same as having none', async () => {
    await open('/?stream=ORDERS');
    answer([]);
    expect(pageText()).toContain('No failures match this filter');

    await click('Clear');
    expect(field('Stream').value).toBe('');
    answer([]);
    expect(pageText()).not.toContain('match this filter');
    expect(pageText()).toContain('No failures. A message appears here');
  });

  it('keeps the filter when going to older failures', async () => {
    await open('/?stream=ORDERS');
    answer([FAILURE], { hasOlder: true });

    await click('Older');

    const sent = request().request.params;
    expect(sent.get('stream')).toBe('ORDERS');
    expect(sent.get('before')).toBe('7');
  });

  it('does not show the last list under a new filter', async () => {
    await open();
    answer([FAILURE]);
    expect(pageText()).toContain('no such customer');
    field('Stream').value = 'PAYMENTS';

    await click('Filter');

    expect(pageText()).not.toContain('no such customer');
  });

  it('links each failure to its own page, and keeps the filter for the way back', async () => {
    await open('/?stream=ORDERS');
    answer([FAILURE]);

    expect(page().querySelector('tbody a')!.getAttribute('href')).toBe('/failures/7?stream=ORDERS');
  });
});
