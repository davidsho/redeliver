import { SignedInPage, STORED } from '../testing/signed-in-page';

const OLDER = { ...STORED, sequence: 40, subject: 'orders.us.paid', size: 1 };
const GONE = { status: 404, statusText: 'Not Found' };

describe('MessageList', () => {
  let page: SignedInPage;

  beforeEach(() => {
    vi.useFakeTimers();
  });

  afterEach(() => {
    page.close();
    vi.useRealTimers();
  });

  async function open(address = '/messages?stream=ORDERS'): Promise<void> {
    page = await SignedInPage.open(address, (time) => vi.advanceTimersByTimeAsync(time));
  }

  function sentParams(): Record<string, string | null> {
    const { params } = page.messagesRequest().request;
    return Object.fromEntries(params.keys().map((key) => [key, params.get(key)]));
  }

  function rows(): string[] {
    return [...page.section('failures').querySelectorAll('li .subject')].map(
      (row) => row.textContent,
    );
  }

  function text(): string {
    return page.textOf('failures');
  }

  it('shows each message with its sequence, time and size, and links to it', async () => {
    await open('/messages?stream=ORDERS&subject=orders.%3E');
    await page.answerMessages([STORED, OLDER], { count: 1204 });

    expect(rows()).toEqual(['orders.eu.paid', 'orders.us.paid']);
    for (const shown of ['ORDERS', '#42', '24 Dec', '5 bytes', '1 byte']) {
      expect(text()).toContain(shown);
    }
    expect(page.control('orders.eu.paid').getAttribute('href')).toBe(
      '/messages/42?stream=ORDERS&subject=orders.%3E',
    );
    await page.click('Minimise Messages');
    expect(text()).toContain('1,204 in ORDERS');
  });

  it('pages in both directions, with the same filter', async () => {
    await open('/messages?stream=ORDERS&subject=orders.%3E&at=41');
    await page.answerMessages([STORED, OLDER], { target: 42, hasNewer: true, hasOlder: true });

    await page.click('Older');
    expect(page.address).toBe('/messages?stream=ORDERS&subject=orders.>&before=40');
    expect(sentParams()).toEqual({ subject: 'orders.>', before: '40' });

    await page.goBack();
    await page.answerMessages([STORED, OLDER], { target: 42, hasNewer: true, hasOlder: true });
    await page.click('Newer');
    expect(page.address).toBe('/messages?stream=ORDERS&subject=orders.>&after=42');
    expect(sentParams()).toEqual({ subject: 'orders.>', after: '42' });
  });

  it('offers no page where there is none, and reads the newest again when asked', async () => {
    await open();
    await page.answerMessages([OLDER]);
    expect(page.has('Older')).toBe(false);
    expect(page.has('Newer')).toBe(false);

    await page.click('Newest');
    await page.answerMessages([STORED, OLDER]);
    expect(rows()).toHaveLength(2);
  });

  it('goes back to the newest from another page', async () => {
    await open('/messages?stream=ORDERS&before=40');
    await page.answerMessages([OLDER], { hasNewer: true });

    await page.click('Newest');

    expect(page.address).toBe('/messages?stream=ORDERS');
  });

  it('jumps to a sequence', async () => {
    await open('/messages?stream=ORDERS&before=9');
    page.messagesRequest();
    page.field('sequence').value = '40';
    await page.click('Go to sequence');

    expect(page.address).toBe('/messages?stream=ORDERS&at=40');
    expect(sentParams()).toEqual({ at: '40' });
  });

  it('shows the next message instead of a deleted one, and says so', async () => {
    await open('/messages?stream=ORDERS&at=41');
    const scroll = vi.spyOn(Element.prototype, 'scrollIntoView');
    await page.answerMessages([STORED, OLDER], { target: 42 });

    expect(text()).toContain("Message 41 isn't here. The next one is 42.");
    expect(page.section('failures').querySelector('.target')!.textContent).toContain('#42');
    expect((scroll.mock.contexts[0] as Element).textContent).toContain('#42');
  });

  it('says nothing when the message that was asked for is there', async () => {
    await open('/messages?stream=ORDERS&at=42');
    await page.answerMessages([STORED, OLDER], { target: 42 });

    expect(text()).not.toContain("isn't here");
  });

  it('says when there is nothing that late, and shows the newest', async () => {
    await open('/messages?stream=ORDERS&at=99');
    await page.answerMessages([STORED]);

    expect(text()).toContain('There is no message 99 or later. These are the newest.');
  });

  it('jumps to a time, which the address holds exactly', async () => {
    await open();
    page.messagesRequest();
    page.field('time').value = '2026-12-24T09:30:15';
    await page.click('Go to time');

    const time = new Date(2026, 11, 24, 9, 30, 15).toISOString();
    expect(page.address).toBe(`/messages?stream=ORDERS&time=${time}`);
    expect(sentParams()).toEqual({ time });
  });

  it('says when nothing was stored since a time', async () => {
    await open('/messages?stream=ORDERS&time=2026-12-24T09:00:00Z');
    await page.answerMessages([STORED]);

    expect(text()).toContain('No message was stored then or later. These are the newest.');
  });

  it('filters by subject from the newest, once the typing pauses', async () => {
    await open('/messages?stream=ORDERS&before=40');
    page.messagesRequest();
    page.type('subject', 'orders.*.paid');
    await page.wait(300);

    expect(page.address).toBe('/messages?stream=ORDERS&subject=orders.*.paid');
    expect(sentParams()).toEqual({ subject: 'orders.*.paid' });
  });

  it('tells an empty stream apart from one where nothing matches', async () => {
    await open();
    await page.answerMessages([]);
    expect(text()).toContain('This stream holds no messages');

    page.type('subject', 'nothing');
    await page.wait(300);
    await page.answerMessages([], { count: 3 });
    expect(text()).toContain('No messages match this subject');
  });

  it('shows the first messages of an empty stream when they arrive', async () => {
    await open();
    await page.answerMessages([]);
    await page.wait(3000);

    await page.answerMessages([STORED]);

    expect(rows()).toEqual(['orders.eu.paid']);
  });

  it('notices when the stream is deleted, without counting as use of the session', async () => {
    await open();
    await page.answerMessages([STORED]);
    await page.wait(3000);

    const check = page.http.expectOne('/api/streams/ORDERS');
    expect(check.request.headers.has('Redeliver-Automatic')).toBe(true);
    check.flush({ detail: 'There is no stream ORDERS. It may have been deleted.' }, GONE);
    await page.wait();

    expect(text()).toContain('There is no stream ORDERS. It may have been deleted.');
    expect(text()).toContain("isn't up to date");
  });

  it('keeps the count up to date without moving the rows', async () => {
    await open();
    await page.answerMessages([STORED]);
    await page.wait(3000);
    page.http.expectOne('/api/streams/ORDERS').flush({ name: 'ORDERS', messages: 7 });
    await page.wait();

    expect(rows()).toEqual(['orders.eu.paid']);
    await page.click('Minimise Messages');
    expect(text()).toContain('7 in ORDERS');
  });

  it('forgets a problem when another stream is chosen', async () => {
    await open('/messages?stream=JOBS&show=streams,failures');
    await page.answerCounts([{ stream: 'ORDERS', consumer: 'billing', count: 3 }]);
    page.messagesRequest('JOBS').flush({ detail: 'There is no stream JOBS.' }, GONE);
    await page.wait();
    expect(text()).toContain('There is no stream JOBS.');

    await page.click('ORDERS');

    expect(text()).not.toContain('There is no stream JOBS.');
  });

  it('asks for a stream if the address has none', async () => {
    await open('/messages');

    expect(text()).toContain('Choose a stream');
  });
});
