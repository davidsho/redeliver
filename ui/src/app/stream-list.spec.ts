import { FAILURE, SignedInPage } from '../testing/signed-in-page';

const COUNTS = [
  { stream: 'PAYMENTS', consumer: 'billing', count: 1000 },
  { stream: 'ORDERS', consumer: 'shipping', count: 2 },
  { stream: 'ORDERS', consumer: 'billing', count: 3 },
];
const REFUSED = { status: 503, statusText: 'Service Unavailable' };

describe('StreamList', () => {
  let page: SignedInPage;

  beforeEach(() => {
    vi.useFakeTimers();
  });

  afterEach(() => {
    page.close();
    vi.useRealTimers();
  });

  async function open(address = '/?show=streams', counts: object[] = COUNTS): Promise<void> {
    page = await SignedInPage.open(address, (time) => vi.advanceTimersByTimeAsync(time));
    await page.answerCounts(counts);
  }

  function links(): HTMLAnchorElement[] {
    return [...page.section('streams').querySelectorAll<HTMLAnchorElement>('li a')];
  }

  function rows(): string[] {
    return links().map((link) => link.textContent.replace(/\s+/g, ' ').trim());
  }

  function chosen(): string[] {
    return links()
      .filter((link) => link.getAttribute('aria-current') === 'true')
      .map((link) => link.textContent.replace(/\s+/g, ' ').trim());
  }

  function linkOf(row: number): string {
    return decodeURIComponent(links()[row].getAttribute('href')!);
  }

  it('lists each stream with its consumers and their counts, by name, after the total', async () => {
    await open();

    expect(rows()).toEqual([
      'All streams 1,005',
      'ORDERS 5',
      'billing 3',
      'shipping 2',
      'PAYMENTS 1,000',
      'billing 1,000',
    ]);
  });

  it('opens the failures of what is chosen, from the newest, and closes the message', async () => {
    await open(
      '/failures/7?stream=JOBS&subject=a.%3E&status=any&before=9&tab=headers&find=ing&show=streams,message',
    );
    const kept = 'subject=a.>&status=any&find=ing&show=streams,failures';

    expect(linkOf(1)).toBe(`/failures?stream=ORDERS&consumer=billing&${kept}`);
    expect(linkOf(0)).toBe(`/failures?stream=ORDERS&${kept}`);
    await page.click('ORDERS');
    expect(page.address).toBe(`/failures?stream=ORDERS&${kept}`);
    expect(page.isOpen('failures')).toBe(true);
    expect(page.isOpen('message')).toBe(false);
    expect(chosen()).toEqual(['ORDERS 5']);
  });

  it('tells apart consumers of the same name in two streams', async () => {
    await open('/failures?stream=PAYMENTS&consumer=billing&show=streams,failures');

    expect(chosen()).toEqual(['billing 1,000']);
    expect(linkOf(2)).toContain('stream=ORDERS&consumer=billing');
    expect(linkOf(5)).toContain('stream=PAYMENTS&consumer=billing');
  });

  it('updates the counts every 3 seconds, without counting as use of the session', async () => {
    await open();
    await page.wait(3000);

    const check = page.countsRequest();
    expect(check.request.headers.has('Redeliver-Automatic')).toBe(true);
    check.flush([{ stream: 'JOBS', consumer: 'worker', count: 1 }]);
    await page.wait();

    expect(rows()).toEqual(['All streams 1', 'JOBS 1', 'worker 1']);
  });

  it.each([
    ['PAY', ['PAYMENTS 1,000', 'billing 1,000']],
    ['hipp', ['ORDERS 5', 'shipping 2']],
    ['BILL', ['ORDERS 5', 'billing 3', 'PAYMENTS 1,000', 'billing 1,000']],
  ])('finds part of a name, whatever its case: %s', async (text, expected) => {
    await open();

    page.type('find', ` ${text} `);
    await page.wait(300);

    expect(page.address).toBe(`/?find=${text}&show=streams`);
    expect(rows()).toEqual(expected);
  });

  it('searches as the address says, and says when nothing matches', async () => {
    await open('/?show=streams&find=nothing');

    expect(page.field('find').value).toBe('nothing');
    expect(rows()).toEqual([]);
    expect(page.textOf('streams')).toContain('No streams or consumers match');
  });

  it('keeps what is chosen, with 0, when it has no open failures left', async () => {
    await open('/failures?stream=JOBS&consumer=worker&show=streams,failures');

    expect(rows().slice(0, 3)).toEqual(['All streams 1,005', 'JOBS 0', 'worker 0']);
    expect(chosen()).toEqual(['worker 0']);

    await page.click('ORDERS');
    expect(rows().join()).not.toContain('JOBS');
  });

  it('keeps a chosen consumer whose stream still has other failures', async () => {
    await open('/failures?stream=ORDERS&consumer=audit&show=streams,failures');

    expect(rows().slice(1, 5)).toEqual(['ORDERS 5', 'audit 0', 'billing 3', 'shipping 2']);
  });

  it('shows a consumer that is chosen without a stream, and lets it be cleared', async () => {
    await open('/failures?consumer=billing&show=streams,failures');

    expect(chosen()).toEqual(['Any stream / billing 1,003']);
    await page.click('All streams');

    expect(page.address).toBe('/failures?show=streams,failures');
    expect(chosen()).toEqual(['All streams 1,005']);
    expect(rows()).toHaveLength(6);
  });

  it('says when no stream has open failures', async () => {
    await open('/?show=streams', []);

    expect(rows()).toEqual(['All streams 0']);
    expect(page.textOf('streams')).toContain('No stream has open failures');
  });

  it('says what is chosen when minimised', async () => {
    await open('/failures?stream=ORDERS&consumer=billing');

    expect(page.textOf('streams')).toContain('ORDERS / billing');
  });

  it('never shows 0 when the counts cannot be loaded, and leaves the list alone', async () => {
    page = await SignedInPage.open('/failures?stream=JOBS&show=streams,failures', (time) =>
      vi.advanceTimersByTimeAsync(time),
    );
    page.countsRequest().flush({ detail: "Redeliver can't use its database." }, REFUSED);
    await page.answerList([FAILURE]);

    expect(page.textOf('streams')).toContain("These counts aren't up to date");
    expect(page.textOf('streams')).toContain("can't use its database");
    expect(rows()).toEqual(['All streams', 'JOBS']);
    expect(page.textOf('streams')).not.toContain('No stream has');
    expect(page.textOf('failures')).toContain('orders.eu.paid');
    await page.click('Minimise Streams');
    expect(page.textOf('streams')).toContain('JOBS');

    await page.wait(3000);
    await page.answerCounts(COUNTS);
    await page.click('Streams');
    expect(page.textOf('streams')).not.toContain('up to date');
    expect(rows()[0]).toBe('All streams 1,005');
  });

  it('does not claim a number of streams until it knows', async () => {
    page = await SignedInPage.open('/', (time) => vi.advanceTimersByTimeAsync(time));
    expect(page.textOf('streams')).toContain('Loading');

    page.countsRequest().flush(null, REFUSED);
    await page.wait();

    expect(page.textOf('streams')).toContain('Not up to date');
    expect(page.textOf('streams')).not.toMatch(/\d/);
  });

  describe('with "With failures" turned off', () => {
    const ALL = [
      { name: 'ORDERS', messages: 1204 },
      { name: 'AUDIT', messages: 0 },
    ];

    async function openAll(address = '/?streams=all&show=streams'): Promise<void> {
      await open(address);
      page.http.expectOne('/api/streams').flush(ALL);
      await page.wait();
    }

    it('is on by default, and lists every stream with its messages once it is off', async () => {
      await open();
      const box = page.field('failing');
      expect(box.checked).toBe(true);
      page.http.expectNone('/api/streams');

      box.click();
      await page.wait();
      page.http.expectOne('/api/streams').flush(ALL);
      await page.wait();

      expect(page.address).toBe('/?streams=all&show=streams');
      expect(rows()).toEqual([
        'All streams 1,005',
        'AUDIT 0 messages 0',
        'ORDERS 1,204 messages 5',
        'billing 3',
        'shipping 2',
        // Its failures are kept after it is deleted.
        'PAYMENTS 1,000',
        'billing 1,000',
      ]);
    });

    it('is as the address says, and leaves out the others once it is on again', async () => {
      await openAll('/failures?stream=ORDERS&streams=all&show=streams,failures');
      expect(page.field('failing').checked).toBe(false);
      expect(linkOf(1)).toBe('/failures?stream=AUDIT&streams=all&show=streams,failures');

      page.field('failing').click();
      await page.wait();

      expect(page.address).toBe('/failures?stream=ORDERS&show=streams,failures');
      expect(rows().join()).not.toContain('AUDIT');
      await page.wait(3000);
      page.http.expectNone('/api/streams');
    });

    it('says how many streams there are when minimised', async () => {
      await openAll('/?streams=all');

      expect(page.textOf('streams')).toContain('3 streams');
    });

    it('keeps the counts up to date, without counting as use of the session', async () => {
      await openAll();
      await page.wait(3000);

      const check = page.http.expectOne('/api/streams');
      expect(check.request.headers.has('Redeliver-Automatic')).toBe(true);
      check.flush([{ name: 'ORDERS', messages: 1 }]);
      await page.wait();

      expect(rows()[1]).toBe('ORDERS 1 message 5');
    });

    it('says when the streams cannot be listed, and still shows those with failures', async () => {
      await open('/?streams=all&show=streams');
      page.http.expectOne('/api/streams').flush({ detail: "Can't read from NATS." }, REFUSED);
      await page.wait();

      expect(page.textOf('streams')).toContain("Can't read from NATS.");
      expect(rows()[1]).toBe('ORDERS 5');
    });

    it('says when there are no streams at all', async () => {
      await open('/?streams=all&show=streams', []);
      page.http.expectOne('/api/streams').flush([]);
      await page.wait();

      expect(page.textOf('streams')).toContain('There are no streams');
    });
  });

  it('keeps showing messages when another stream is chosen, but not for a consumer', async () => {
    await open('/messages/42?stream=JOBS&at=40&show=streams,failures,message');

    expect(linkOf(2)).toBe('/messages?stream=ORDERS&show=streams,failures');
    expect(linkOf(3)).toBe('/failures?stream=ORDERS&consumer=billing&show=streams,failures');
    expect(linkOf(0)).toBe('/failures?show=streams,failures');
    expect(chosen()).toEqual(['JOBS 0']);
  });
});
