import { TestBed } from '@angular/core/testing';
import { FAILURE, SignedInPage } from '../testing/signed-in-page';

const OTHER = { ...FAILURE, id: 6, consumer: 'shipping', subject: 'orders.us.paid' };
const REFUSED = { status: 503, statusText: 'Service Unavailable' };

describe('FailureList', () => {
  let page: SignedInPage;

  beforeEach(() => {
    vi.useFakeTimers();
  });

  afterEach(() => {
    page.close();
    vi.useRealTimers();
  });

  async function open(address = '/failures'): Promise<void> {
    page = await SignedInPage.open(address, (time) => vi.advanceTimersByTimeAsync(time));
  }

  function sentParams(): Record<string, string | null> {
    const { params } = page.listRequest().request;
    return Object.fromEntries(params.keys().map((key) => [key, params.get(key)]));
  }

  function rows(): string[] {
    return [...page.section('failures').querySelectorAll('li .subject')].map(
      (row) => row.textContent,
    );
  }

  it('shows what failed, where, when and why', async () => {
    await open();
    await page.answerList([FAILURE]);

    const text = page.textOf('failures');
    for (const shown of ['ORDERS / billing', 'orders.eu.paid', 'no such customer', '24 Dec']) {
      expect(text).toContain(shown);
    }
  });

  it('says when a message was never acknowledged, is gone or was dealt with', async () => {
    await open('/failures?status=any');
    await page.answerList([
      { ...FAILURE, kind: 'deliveryLimit', reason: null, deliveries: 5 },
      { ...FAILURE, id: 6, subject: null, isMessageAvailable: false, status: 'replayed' },
    ]);

    const text = page.textOf('failures');
    expect(text).toContain('Not acknowledged after 5 deliveries');
    expect(text).toContain('Message no longer available');
    expect(page.section('failures').querySelector('li strong')!.textContent).toBe('Replayed');
  });

  it('offers an Operator to replay all open failures that match, with the same filter', async () => {
    await open('/failures?stream=ORDERS&subject=orders.*&before=9&status=open');
    expect(page.has('Replay all')).toBe(false);
    await page.answerList([FAILURE]);

    expect(page.control('Replay all').getAttribute('href')).toBe(
      '/bulk-replays/new?stream=ORDERS&subject=orders.*',
    );
  });

  it('offers no replay of all to a Viewer, without failures, or of those dealt with', async () => {
    page = await SignedInPage.open('/failures', (time) => vi.advanceTimersByTimeAsync(time), {
      role: 'viewer',
    });
    await page.answerList([FAILURE]);
    expect(page.has('Replay all')).toBe(false);
    page.close();
    TestBed.resetTestingModule();

    await open();
    await page.answerList([]);
    expect(page.has('Replay all')).toBe(false);
    await page.choose('any');
    await page.answerList([FAILURE]);
    expect(page.has('Replay all')).toBe(false);
  });

  it('lists open failures unless the address has another status', async () => {
    await open();
    expect(sentParams()).toEqual({ status: 'open' });
    expect(page.element.querySelector('select')!.value).toBe('open');

    await page.choose('any');
    expect(page.address).toBe('/failures?status=any');
    expect(sentParams()).toEqual({ status: 'any' });

    await page.choose('open');
    expect(page.address).toBe('/failures');
  });

  it('filters by subject once the typing pauses, from the newest', async () => {
    await open('/failures?stream=ORDERS&before=7');
    page.listRequest();

    page.type('subject', 'orders.');
    await page.wait(290);
    expect(page.address).toBe('/failures?stream=ORDERS&before=7');
    page.type('subject', ' orders.*.paid ');
    await page.wait(300);

    expect(sentParams()).toEqual({ stream: 'ORDERS', subject: 'orders.*.paid', status: 'open' });
    expect(page.address).toBe('/failures?stream=ORDERS&subject=orders.*.paid');
  });

  it('does not wait after Enter', async () => {
    await open();
    page.type('subject', 'orders.>');

    await page.press('Enter', page.field('subject'));

    expect(page.address).toBe('/failures?subject=orders.>');
  });

  it('never changes a field while someone types in it', async () => {
    await open();
    page.type('subject', 'orders ');
    await page.wait(300);
    expect(page.field('subject').value).toBe('orders ');

    page.type('subject', 'orders.eu');
    await page.choose('any');
    expect(page.field('subject').value).toBe('orders.eu');
    await page.wait(300);
    expect(page.address).toBe('/failures?subject=orders.eu&status=any');
  });

  it('shows the same list and filters to someone who opens the address', async () => {
    const from = '2026-12-24T08:00:00.500Z';
    await open(
      `/failures?stream=ORDERS&consumer=billing&subject=orders.%3E&status=replayed&from=${from}&before=9`,
    );

    expect(sentParams()).toEqual({
      stream: 'ORDERS',
      consumer: 'billing',
      subject: 'orders.>',
      status: 'replayed',
      from,
      before: '9',
    });
    expect(page.field('subject').value).toBe('orders.>');
    expect(page.element.querySelector('select')!.value).toBe('replayed');
    expect(new Date(page.field('from').value)).toEqual(new Date('2026-12-24T08:00:00Z'));
    expect(page.textOf('failures')).toContain('Since 24 Dec');
  });

  it.each([
    ['Last hour', '2026-12-24T09:00:00.123Z'],
    ['Last 24 hours', '2026-12-23T10:00:00.123Z'],
  ])('puts an exact start in the address for "%s"', async (label, from) => {
    await open('/failures?before=7&until=2026-12-20T00:00:00.000Z');

    vi.setSystemTime(new Date('2026-12-24T10:00:00.123Z'));
    await page.click(label);

    expect(page.address).toBe(`/failures?from=${from}`);
    await page.wait(10_000);
    expect(page.address).toBe(`/failures?from=${from}`);
  });

  it('applies both times at once, and keeps the exact time of one that was not changed', async () => {
    await open('/failures?from=2026-12-24T08:00:00.500Z');
    page.field('until').value = '2026-12-24T09:30:15';

    await page.click('Apply');

    const until = new Date(2026, 11, 24, 9, 30, 15).toISOString();
    expect(page.address).toBe(`/failures?from=2026-12-24T08:00:00.500Z&until=${until}`);
    await page.click('Any time');
    expect(page.address).toBe('/failures');
  });

  it('closes the times with Escape, and goes back to their button', async () => {
    await open();
    const times = page.element.querySelector('details')!;
    times.open = true;

    await page.press('Escape', page.field('from'));

    expect(times.open).toBe(false);
    expect(document.activeElement).toBe(times.querySelector('summary'));
  });

  it('counts new failures without moving the rows, and adds them when asked', async () => {
    await open();
    const first = page.listRequest();
    expect(first.request.headers.has('Redeliver-Automatic')).toBe(false);
    first.flush({
      capture: { state: 'running', stream: null },
      failures: [OTHER],
      hasOlder: false,
      count: 1,
      lastId: 60,
    });

    await page.wait(3000);
    const check = page.changesRequest();
    expect(check.request.headers.has('Redeliver-Automatic')).toBe(true);
    expect(check.request.params.get('after')).toBe('60');
    expect(check.request.params.get('status')).toBe('open');
    check.flush({ capture: { state: 'running', stream: null }, count: 4, new: 3 });
    await page.wait();
    expect(rows()).toEqual(['orders.us.paid']);

    await page.click('Show 3 new');
    expect(rows()).toEqual(['orders.us.paid']);
    const added = page.listRequest();
    expect(added.request.headers.has('Redeliver-Automatic')).toBe(false);
    added.flush({
      capture: { state: 'running', stream: null },
      failures: [FAILURE, OTHER],
      hasOlder: false,
      count: 4,
      lastId: 70,
    });
    await page.wait();
    expect(rows()).toEqual(['orders.eu.paid', 'orders.us.paid']);
    expect(page.has('Show')).toBe(false);
    expect(document.activeElement).toBe(page.section('failures').querySelector('li a'));

    await page.wait(3000);
    expect(page.changesRequest().request.params.get('after')).toBe('70');
  });

  it('does not lose the place when the new failures cannot be loaded', async () => {
    await open('/failures/7');
    await page.answerList([FAILURE, OTHER]);
    await page.wait(3000);
    await page.answerChanges(5, 3);
    await page.click('Show 3 new');
    page.listRequest().flush(null, REFUSED);
    await page.wait();
    const scroll = vi.spyOn(Element.prototype, 'scrollIntoView');

    await page.press('j');

    expect(scroll).toHaveBeenCalledOnce();
    expect(page.has('Show 3 new')).toBe(true);
  });

  it('does not offer new failures on an older page, where they do not belong', async () => {
    await open('/failures?before=9');
    await page.answerList([FAILURE]);
    await page.wait(3000);
    await page.answerChanges(4, 3);

    expect(page.has('Show')).toBe(false);
  });

  it('links to older failures and back to the newest, with the same filter', async () => {
    await open('/failures?stream=ORDERS');
    await page.answerList([FAILURE], { hasOlder: true });
    expect(page.control('Older').getAttribute('href')).toBe('/failures?stream=ORDERS&before=7');

    await page.click('Older');
    expect(rows()).toEqual([]);
    await page.answerList([OTHER]);
    expect(rows()).toEqual(['orders.us.paid']);
    expect(page.has('Older')).toBe(false);

    expect(page.control('Newest').getAttribute('href')).toBe('/failures?stream=ORDERS');
  });

  it('stays where it is when a failure is chosen, and follows the failure when stepping', async () => {
    await open();
    await page.answerList([FAILURE, OTHER]);
    const scroll = vi.spyOn(Element.prototype, 'scrollIntoView');

    await page.click('orders.eu.paid');
    expect(page.isOpen('message')).toBe(true);
    expect(scroll).not.toHaveBeenCalled();

    await page.press('j');
    expect(scroll).toHaveBeenCalledOnce();
    expect((scroll.mock.contexts[0] as Element).textContent).toContain('orders.us.paid');
  });

  it('links to each failure, with everything else that is shown', async () => {
    await open('/failures?stream=ORDERS&status=any');
    await page.answerList([FAILURE]);

    expect(page.control('orders.eu.paid').getAttribute('href')).toBe(
      '/failures/7?stream=ORDERS&status=any',
    );
  });

  it('keeps the list when a check fails, says it is out of date, and recovers', async () => {
    await open();
    await page.answerList([FAILURE]);
    await page.wait(3000);
    page
      .changesRequest()
      .flush({ detail: "Redeliver can't use its database at the moment." }, REFUSED);
    await page.wait();
    expect(page.textOf('failures')).toContain("isn't up to date");
    expect(page.textOf('failures')).toContain("can't use its database");
    expect(rows()).toEqual(['orders.eu.paid']);

    await page.wait(3000);
    await page.answerChanges(1, 0);
    expect(page.textOf('failures')).not.toContain("isn't up to date");
  });

  it('keeps trying to load the list, and does not claim a count until then', async () => {
    await open('/');
    page.listRequest().flush(null, REFUSED);
    await page.wait();
    expect(page.textOf('failures')).toContain('Not up to date');

    await page.wait(3000);
    const retry = page.listRequest();
    expect(retry.request.headers.has('Redeliver-Automatic')).toBe(true);
  });

  it('names the stream and consumer that it lists, and has no fields for them', async () => {
    await open('/failures?stream=ORDERS&consumer=billing');
    const heading = () => page.section('failures').querySelector('h2')!.textContent;

    expect(heading()).toContain('ORDERS / billing');
    expect(page.field('stream')).toBeNull();
    expect(page.field('consumer')).toBeNull();
    // They are chosen in Streams, so clearing the list's own filters leaves them.
    expect(page.has('Clear filters')).toBe(false);
    await page.choose('any');
    await page.click('Clear filters');
    expect(page.address).toBe('/failures?stream=ORDERS&consumer=billing');

    await page.click('Streams');
    await page.click('All streams');
    expect(heading()).toContain('All streams');
  });

  it('says when no failures match, which is not the same as having none', async () => {
    await open('/failures?subject=orders.eu');
    await page.answerList([]);
    expect(page.textOf('failures')).toContain('No failures match these filters');

    await page.click('Clear filters');
    expect(page.address).toBe('/failures');
    expect(page.field('subject').value).toBe('');
    await page.answerList([]);
    expect(page.textOf('failures')).toContain('No open failures. A message appears here');
    expect(page.has('Clear filters')).toBe(false);
  });

  it('forgets what was being typed when the filters are cleared', async () => {
    await open('/failures?status=any');
    page.type('subject', 'orders.eu');

    await page.click('Clear filters');
    await page.wait(300);

    expect(page.address).toBe('/failures');
    expect(page.field('subject').value).toBe('');
  });
});
