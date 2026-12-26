import { Title } from '@angular/platform-browser';
import { TestBed } from '@angular/core/testing';
import { FAILURE, RUNNING, SignedInPage, STORED } from '../testing/signed-in-page';
import { SessionEnded } from './session-ended';

const MESSAGE = { headers: [], body: { size: 5, format: 'text', text: 'hello', isCut: false } };

describe('Sections', () => {
  let page: SignedInPage;

  beforeEach(() => {
    vi.useFakeTimers();
  });

  afterEach(() => {
    page.close();
    vi.useRealTimers();
  });

  async function open(address: string, options = {}): Promise<void> {
    page = await SignedInPage.open(address, (time) => vi.advanceTimersByTimeAsync(time), options);
  }

  function shown(): string[] {
    return (['streams', 'failures', 'message'] as const).filter((name) => page.isOpen(name));
  }

  function title(): string {
    return TestBed.inject(Title).getTitle();
  }

  it('are all minimised at /, with a summary', async () => {
    await open('/');
    await page.answerList([FAILURE], { count: 1144 });
    await page.answerCounts([
      { stream: 'ORDERS', consumer: 'billing', count: 1100 },
      { stream: 'ORDERS', consumer: 'shipping', count: 40 },
      { stream: 'JOBS', consumer: 'worker', count: 4 },
    ]);

    expect(shown()).toEqual([]);
    expect(page.textOf('streams')).toContain('2 with open failures');
    expect(page.textOf('failures')).toContain('1,144 open');
    expect(page.textOf('message')).toContain('None selected');
    expect(title()).toBe('Redeliver');
  });

  it('say in short what matches, and which message is open', async () => {
    await open('/failures/7?stream=ORDERS&show=none');
    await page.answerList([FAILURE], { count: 12 });
    await page.answerFailure(FAILURE, MESSAGE);

    expect(shown()).toEqual([]);
    expect(page.textOf('failures')).toContain('12 match');
    expect(page.textOf('message')).toContain('orders.eu.paid');
  });

  it('open and minimise, down to none, and move the focus along', async () => {
    await open('/');
    await page.answerList([FAILURE]);

    page.section('failures').querySelector<HTMLElement>('.strip')!.focus();
    await page.click('Failures');
    expect(shown()).toEqual(['failures']);
    expect(page.address).toBe('/failures');
    expect(document.activeElement).toBe(page.section('failures').querySelector('h2'));

    await page.click('Message');
    expect(shown()).toEqual(['failures', 'message']);

    page.control('Minimise Message').focus();
    await page.click('Minimise Message');
    expect(document.activeElement).toBe(page.section('message').querySelector('.strip'));
    await page.click('Minimise Failures');
    expect(shown()).toEqual([]);
    expect(page.address).toBe('/');
  });

  it('tell screen readers whether they are open', async () => {
    await open('/failures');

    expect(page.control('Minimise Failures').getAttribute('aria-expanded')).toBe('true');
    expect(page.control('Message').getAttribute('aria-expanded')).toBe('false');
  });

  it('show a failure beside the list, without loading the list again', async () => {
    await open('/failures?stream=ORDERS');
    await page.answerList([FAILURE]);
    await page.answerCounts([]);
    await page.answerCopies([]);
    const list = page.section('failures').querySelector('ul');

    await page.click('orders.eu.paid');
    await page.answerFailure(FAILURE, MESSAGE);

    expect(page.address).toBe('/failures/7?stream=ORDERS');
    expect(shown()).toEqual(['failures', 'message']);
    expect(page.section('failures').querySelector('ul')).toBe(list);
    expect(page.control('orders.eu.paid').getAttribute('aria-current')).toBe('true');
    expect(page.textOf('message')).toContain('hello');
    page.http.verify();
  });

  it('are open one at a time in a narrow window', async () => {
    await open('/failures/7', { isNarrow: true });
    await page.answerList([FAILURE]);
    await page.answerFailure(FAILURE, MESSAGE);
    expect(shown()).toEqual(['message']);

    await page.click('Failures');
    expect(shown()).toEqual(['failures']);

    page.control('orders.eu.paid').focus();
    await page.click('orders.eu.paid');
    expect(shown()).toEqual(['message']);
    expect(document.activeElement).toBe(page.section('message').querySelector('h2'));

    await page.click('Minimise Message');
    expect(shown()).toEqual([]);

    await page.click('Streams');
    expect(shown()).toEqual(['streams']);
    page.control('All streams').focus();
    await page.click('All streams');
    expect(shown()).toEqual(['failures']);
    expect(document.activeElement).toBe(page.section('failures').querySelector('h2'));
  });

  it('let Back undo opening, choosing and filtering', async () => {
    await open('/');
    await page.answerList([FAILURE]);
    await page.click('Failures');
    await page.click('orders.eu.paid');
    await page.answerFailure(FAILURE, MESSAGE);
    await page.choose('any');
    await page.answerList([FAILURE]);
    await page.click('Last hour');
    expect(page.address).toContain('from=');

    await page.goBack();
    expect(page.address).toBe('/failures/7?status=any');
    await page.goBack();
    expect(page.address).toBe('/failures/7');
    await page.goBack();
    expect(page.address).toBe('/failures');
    await page.goBack();
    expect(page.address).toBe('/');
  });

  it('leave minimising, typing and stepping out of Back', async () => {
    await open('/');
    await page.answerList([FAILURE]);
    await page.click('Failures');
    await page.click('orders.eu.paid');
    await page.answerFailure(FAILURE, MESSAGE);

    page.type('subject', 'orders.>');
    await page.wait(300);
    await page.answerList([FAILURE, { ...FAILURE, id: 6 }]);
    await page.press('j');
    expect(page.address).toBe('/failures/6?subject=orders.>');
    await page.click('Minimise Message');
    expect(page.address).toBe('/failures/6?subject=orders.>&show=failures');

    await page.goBack();
    expect(page.address).toBe('/failures');
  });

  it.each([
    ['/failures', 'Failures | Redeliver'],
    ['/failures?stream=ORDERS', 'Failures in ORDERS | Redeliver'],
    ['/failures?stream=ORDERS&consumer=billing', 'Failures in ORDERS / billing | Redeliver'],
    ['/?show=streams', 'Streams | Redeliver'],
    ['/?show=message', 'Message | Redeliver'],
    ['/nothing', 'Page not found | Redeliver'],
    ['/failures/7', 'Failure #7 | Redeliver'],
    ['/messages?stream=ORDERS', 'Messages in ORDERS | Redeliver'],
    ['/messages/42?stream=ORDERS', 'Message #42 | Redeliver'],
  ])('name what is shown in the title of the tab: %s', async (address, expected) => {
    await open(address);

    expect(title()).toBe(expected);
  });

  it('name the open message in the title, and nothing after signing out', async () => {
    await open('/failures/7');
    await page.answerFailure(FAILURE, MESSAGE);
    expect(title()).toBe('orders.eu.paid #7 | Redeliver');

    page.close();
    expect(title()).toBe('Redeliver');
  });

  it('switch between the failures and messages of the chosen stream, and keep the focus', async () => {
    await open('/failures/7?stream=ORDERS&subject=orders.%3E&status=any&before=9');
    await page.answerList([FAILURE]);
    page.control('Messages').focus();

    await page.click('Messages');
    expect(page.address).toBe('/messages?stream=ORDERS&subject=orders.>');
    await page.answerMessages([STORED]);
    expect(shown()).toEqual(['failures']);
    expect(page.control('Messages').getAttribute('aria-current')).toBe('true');
    expect(document.activeElement).toBe(page.control('Messages'));

    await page.click('Failures');
    expect(page.address).toBe('/failures?stream=ORDERS&subject=orders.>');
    expect(page.control('Failures').getAttribute('aria-current')).toBe('true');
    await page.goBack();
    expect(page.address).toBe('/messages?stream=ORDERS&subject=orders.>');
  });

  it('offer messages only once a stream is chosen', async () => {
    await open('/failures');
    await page.answerList([FAILURE]);

    expect(page.has('Messages')).toBe(false);
  });

  it('say when there is no page at the address, and still list the failures', async () => {
    await open('/nothing/here');
    await page.answerList([FAILURE]);
    expect(page.textOf('message')).toContain('There is no page at this address');

    await page.click('Failures');

    expect(page.textOf('failures')).toContain('orders.eu.paid');
  });

  it('name the stream that keeps failures from being captured, even when minimised', async () => {
    await open('/');
    await page.answerList([], { capture: { state: 'blockedByStream', stream: 'AUDIT' } });

    expect(page.text).toContain("New failures aren't being captured");
    expect(page.text).toContain('The stream AUDIT is in the way');
  });

  it('say when capture stops and where to look, until it runs again', async () => {
    await open('/');
    await page.answerList([]);
    expect(page.text).not.toContain('captured');

    await page.wait(3000);
    await page.answerChanges(0, 0, { state: 'notRunning', stream: null });
    expect(page.text).toContain("aren't being captured at the moment");
    expect(page.text).toContain('log');

    await page.wait(3000);
    await page.answerChanges(0, 0, RUNNING);
    expect(page.text).not.toContain('captured');
  });

  it('tell the page when the session has ended', async () => {
    await open('/failures/7');
    let ended = 0;
    TestBed.inject(SessionEnded).subscribe(() => ended++);

    const signedOut = { status: 401, statusText: 'Unauthorized' };
    page.listRequest().flush(null, signedOut);
    page.http.expectOne('/api/failures/7').flush(null, signedOut);
    page.countsRequest().flush(null, signedOut);

    expect(ended).toBe(3);
  });
});
