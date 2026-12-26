import { FAILURE, SignedInPage, STORED } from '../testing/signed-in-page';

const BODY = { size: 5, format: 'text', text: 'hello', isCut: false };
const HEADERS = [
  { name: 'Tag', value: 'one' },
  { name: 'Tag', value: 'two' },
];
const NEWER = { ...FAILURE, id: 8, announcedAt: '2026-12-24T09:00:00Z' };
const OLDER = { ...FAILURE, id: 9, announcedAt: '2026-12-24T07:00:00Z', subject: 'orders.late' };

describe('Message', () => {
  let page: SignedInPage;

  beforeEach(() => {
    vi.useFakeTimers();
  });

  afterEach(() => {
    page.close();
    vi.useRealTimers();
  });

  async function open(address = '/failures/7'): Promise<void> {
    page = await SignedInPage.open(address, (time) => vi.advanceTimersByTimeAsync(time));
  }

  async function answer(body: object, headers: object[] = []): Promise<void> {
    await page.answerFailure(FAILURE, { headers, body });
  }

  function text(): string {
    return page.textOf('message');
  }

  function find(selector: string): Element | null {
    return page.section('message').querySelector(selector);
  }

  function detail(name: string): string {
    const names = [...page.section('message').querySelectorAll('dt')];
    return names.find((each) => each.textContent === name)!.nextElementSibling!.textContent;
  }

  it('shows the details and the body', async () => {
    await open();
    await answer(BODY, HEADERS);

    for (const shown of ['ORDERS', 'billing', 'orders.eu.paid', '42', '3', 'no such customer']) {
      expect(text()).toContain(shown);
    }
    expect(text()).toContain('Open');
    expect(find('pre')!.textContent).toBe('hello');
    expect(find('table')).toBeNull();
  });

  it.each([
    [1, 'Not acknowledged after 1 delivery'],
    [5, 'Not acknowledged after 5 deliveries'],
  ])(
    'explains a message that was never acknowledged, delivered %i times',
    async (deliveries, cause) => {
      await open();
      await page.answerFailure(
        { ...FAILURE, kind: 'deliveryLimit', reason: null, deliveries },
        { headers: [], body: BODY },
      );

      expect(find('.cause')!.textContent).toBe(cause);
      expect(text()).toContain('usually means that the service crashed, took too long or rejected');
    },
  );

  it.each([
    ['no such customer', 'Terminated: no such customer'],
    [null, 'Terminated, no reason given'],
  ])('says why a message was terminated, with the reason %s', async (reason, cause) => {
    await open();
    await page.answerFailure({ ...FAILURE, reason }, { headers: [], body: BODY });

    expect(find('.cause')!.textContent).toBe(cause);
    expect(text()).not.toContain('usually means');
  });

  it.each([
    [10, '24 Dec 2026, 10:34:43'],
    [22, '24 Dec 2026, 22:34:43'],
  ])('shows times as the audit log does, at %i:34', async (hour, shown) => {
    const time = new Date(2026, 11, 24, hour, 34, 43).toISOString();
    await open();
    await page.answerFailure({ ...FAILURE, announcedAt: time }, { headers: [], body: BODY });

    expect(detail('Time')).toBe(shown);
  });

  it('shows the headers in a tab of their own, which is a link', async () => {
    await open('/failures/7?stream=ORDERS');
    await answer(BODY, HEADERS);
    const link = page.control('Headers');
    expect(link.getAttribute('href')).toBe('/failures/7?stream=ORDERS&tab=headers');

    await page.click('Headers');

    const rows = [...page.section('message').querySelectorAll('tbody tr')];
    expect(rows.map((row) => row.textContent.trim())).toEqual(['Tagone', 'Tagtwo']);
    expect(find('pre')).toBeNull();
    expect(page.control('Headers').getAttribute('aria-current')).toBe('true');
    expect(page.control('Body').getAttribute('href')).toBe('/failures/7?stream=ORDERS');
    page.http.expectNone('/api/failures/7');
  });

  it('opens the tab that the address names, and says when there are no headers', async () => {
    await open('/failures/7?tab=headers');
    await answer(BODY);

    expect(text()).toContain('The message has no headers');
  });

  describe('Receivers', () => {
    const NOTE = "receivers outside this NATS account can't be shown";

    async function openReceivers(): Promise<void> {
      await open('/failures/7?tab=receivers');
      await answer(BODY);
    }

    it('lists the streams and consumers in a tab of their own, and asks only when it is opened', async () => {
      await open();
      await answer(BODY);
      page.http.expectNone('/api/failures/7/receivers');

      await page.click('Receivers');
      expect(page.address).toBe('/failures/7?tab=receivers');
      expect(text()).toContain('Loading');
      await page.answerReceivers(7, [
        { stream: 'ORDERS', consumers: ['billing', 'shipping'] },
        { stream: 'ORDERS_COPY', consumers: [] },
      ]);

      const rows = [...page.section('message').querySelectorAll('tbody tr')];
      expect(rows.map((row) => [...row.children].map((cell) => cell.textContent.trim()))).toEqual([
        ['ORDERS', 'billing'],
        ['ORDERS', 'shipping'],
        ['ORDERS_COPY', 'No matching consumer'],
      ]);
      expect(text()).not.toContain('Loading');
      expect(text()).toContain(NOTE);
      expect(find('pre')).toBeNull();
      expect(page.control('Receivers').getAttribute('aria-current')).toBe('true');
    });

    it('says when no stream stores the subject', async () => {
      await openReceivers();
      await page.answerReceivers(7, []);

      expect(text()).toContain('No stream stores this subject');
      expect(text()).toContain(NOTE);
      expect(find('table')).toBeNull();
    });

    it('shows an error and never an empty list when the receivers are not known', async () => {
      await openReceivers();
      page.http
        .expectOne('/api/failures/7/receivers')
        .flush({ detail: "NATS didn't say." }, { status: 503, statusText: 'Unavailable' });
      await page.wait();

      expect(text()).toContain("The receivers can't be shown");
      expect(text()).toContain("NATS didn't say.");
      expect(text()).toContain(NOTE);
      expect(text()).not.toContain('No stream stores');
      expect(text()).not.toContain('Loading');
      expect(find('table')).toBeNull();
    });

    it("shows those of the next failure after a step, and never the last one's", async () => {
      await openReceivers();
      await page.answerList([FAILURE, OLDER]);
      await page.answerReceivers(7, [{ stream: 'ORDERS', consumers: ['billing'] }]);

      await page.press('j');
      await page.answerFailure(OLDER, { headers: [], body: BODY });
      expect(find('table')).toBeNull();
      await page.answerReceivers(9, [{ stream: 'LATE', consumers: ['late'] }]);

      expect(find('tbody')!.textContent).toContain('LATE');
      expect(find('tbody')!.textContent).not.toContain('billing');
    });
  });

  it('shows HTML and script in a body, a header and a reason as text', async () => {
    const attack = '<img src=x onerror=alert(1)><script>alert(1)</script>';
    await open();
    await page.answerFailure(
      { ...FAILURE, reason: attack, subject: attack },
      { headers: [{ name: attack, value: attack }], body: { ...BODY, text: attack } },
    );
    expect(find('pre')!.textContent).toBe(attack);
    expect(find('img, script')).toBeNull();

    await page.click('Headers');

    expect(find('td')!.textContent).toBe(attack);
    expect(find('img, script')).toBeNull();
  });

  it('says how large binary content is, and that it is shown as hex', async () => {
    await open();
    await answer({ size: 1234, format: 'binary', text: 'ff 00', isCut: false });

    expect(text()).toContain('1,234 bytes');
    expect(text()).toContain('hex');
    expect(find('pre')!.textContent).toBe('ff 00');
  });

  it('says when a body was cut, and links to all of it', async () => {
    await open();
    await answer({ ...BODY, size: 2_000_000, isCut: true });

    expect(text()).toContain('only the first 1 MB');
    expect(find('a[download]')!.getAttribute('href')).toBe('/api/failures/7/body');
  });

  it('says nothing about cutting when it shows the whole body', async () => {
    await open();
    await answer(BODY);

    expect(text()).not.toContain('only the first');
  });

  it('says when the body is empty', async () => {
    await open();
    await answer({ ...BODY, size: 0, text: '' });

    expect(text()).toContain('The body is empty');
    expect(find('pre')).toBeNull();
  });

  it('says when the message is no longer available, and shows no body', async () => {
    await open();
    await page.answerFailure({ ...FAILURE, subject: null, isMessageAvailable: false }, null);

    expect(text()).toContain('Message no longer available');
    expect(text()).toContain('billing');
    expect(text()).not.toContain('The body is empty');
    expect(find('pre, a[download]')).toBeNull();
  });

  it('says when the failure does not exist, and the list still works', async () => {
    await open();
    await page.answerList([NEWER]);
    page.http
      .expectOne('/api/failures/7')
      .flush({ detail: 'There is no such failure.' }, { status: 404, statusText: 'Not Found' });
    await page.wait();
    expect(text()).toContain('There is no such failure.');

    await page.click('orders.eu.paid');
    await page.answerFailure(NEWER, { headers: [], body: BODY });

    expect(text()).toContain('hello');
    expect(text()).not.toContain('There is no such failure.');
  });

  it('says when nothing is chosen', async () => {
    await open('/?show=message');

    expect(text()).toContain('No message selected');
  });

  it('steps through the loaded page with the buttons, and stops at its ends', async () => {
    await open('/failures/8?tab=headers');
    await page.answerList([NEWER, FAILURE, OLDER], { hasOlder: true });
    expect(page.control('Newer failure').getAttribute('aria-disabled')).toBe('true');
    await page.click('Newer failure');
    expect(page.address).toBe('/failures/8?tab=headers');

    await page.click('Older failure');
    expect(page.address).toBe('/failures/7?tab=headers');
    await page.click('Older failure');
    expect(page.address).toBe('/failures/9?tab=headers');
    expect(page.control('Older failure').getAttribute('aria-disabled')).toBe('true');

    await page.click('Newer failure');
    expect(page.address).toBe('/failures/7?tab=headers');
  });

  it('steps with J and K, but not while typing or with a modifier', async () => {
    await open('/failures/7');
    await page.answerList([NEWER, FAILURE, OLDER]);

    await page.press('j', page.field('subject'));
    await page.press('j', page.element.querySelector('select')!);
    await page.press('j', document.body, { metaKey: true });
    await page.press('ArrowDown');
    expect(page.address).toBe('/failures/7');

    await page.press('j');
    expect(page.address).toBe('/failures/9');
    await page.press('K');
    await page.press('k');
    expect(page.address).toBe('/failures/8');
  });

  it('steps with the arrow keys in the list, and takes the focus along', async () => {
    await open('/failures/7');
    await page.answerList([NEWER, FAILURE, OLDER]);
    const row = page.section('failures').querySelector<HTMLElement>('li [aria-current]')!;
    row.focus();

    await page.press('ArrowDown', row);
    expect(page.address).toBe('/failures/9');
    expect(document.activeElement!.textContent).toContain('orders.late');

    await page.press('ArrowUp', document.activeElement!);
    expect(page.address).toBe('/failures/7');
  });

  it('steps by time from a failure that is not on the loaded page', async () => {
    await open('/failures/7?status=replayed');
    await page.answerList([NEWER, OLDER]);
    await answer(BODY);

    await page.press('k');
    expect(page.address).toBe('/failures/8?status=replayed');
  });

  describe('of a stream', () => {
    it('has no receivers, and shows the body if the address asks for them', async () => {
      await open('/messages/42?stream=ORDERS&tab=receivers');
      await page.answerMessage(STORED, { headers: HEADERS, body: BODY });

      expect(text()).not.toContain('Receivers');
      expect(page.control('Body').getAttribute('aria-current')).toBe('true');
      expect(find('pre')).not.toBeNull();
    });

    it('shows its details, headers and body as for a failure', async () => {
      await open('/messages/42?stream=ORDERS');
      await page.answerMessage(STORED, { headers: HEADERS, body: { ...BODY, isCut: true } });

      for (const shown of ['orders.eu.paid', 'ORDERS', '42', 'only the first 1 MB']) {
        expect(text()).toContain(shown);
      }
      expect(text()).not.toContain('Consumer');
      expect(find('pre')!.textContent).toBe('hello');
      expect(find('a[download]')!.getAttribute('href')).toBe(
        '/api/streams/ORDERS/messages/42/body',
      );

      await page.click('Headers');
      expect(page.address).toBe('/messages/42?stream=ORDERS&tab=headers');
      expect(find('td')!.textContent).toBe('Tag');
    });

    it('shows its time as the audit log does', async () => {
      const storedAt = new Date(2026, 11, 24, 22, 34, 43).toISOString();
      await open('/messages/42?stream=ORDERS');
      await page.answerMessage({ ...STORED, storedAt }, { headers: [], body: BODY });

      expect(detail('Time')).toBe('24 Dec 2026, 22:34:43');
    });

    it('steps through the loaded page, also from a message that is not on it', async () => {
      await open('/messages/42?stream=ORDERS');
      await page.answerMessages([
        { ...STORED, sequence: 50 },
        { ...STORED, sequence: 45 },
        { ...STORED, sequence: 40 },
      ]);

      await page.press('k');
      expect(page.address).toBe('/messages/45?stream=ORDERS');
      await page.click('Newer message');
      expect(page.address).toBe('/messages/50?stream=ORDERS');
      expect(page.control('Newer message').getAttribute('aria-disabled')).toBe('true');
      await page.press('j');
      await page.press('j');
      expect(page.address).toBe('/messages/40?stream=ORDERS');
    });

    it('says when it has gone', async () => {
      await open('/messages/42?stream=ORDERS');
      page.http
        .expectOne('/api/streams/ORDERS/messages/42')
        .flush(
          { detail: 'Message 42 is no longer in the stream.' },
          { status: 404, statusText: 'Not Found' },
        );
      await page.wait();

      expect(text()).toContain('Message 42 is no longer in the stream.');
    });

    it('says where to choose one', async () => {
      await open('/messages?stream=ORDERS&show=failures,message');

      expect(text()).toContain('Choose one from Messages');
    });
  });

  it('copies the address, and says so', async () => {
    const writeText = vi.fn().mockResolvedValue(undefined);
    vi.stubGlobal('navigator', { clipboard: { writeText } });
    await open();

    await page.click('Copy link');
    expect(writeText).toHaveBeenCalledWith(location.href);
    expect(text()).toContain('Copied');

    await page.wait(1500);
    expect(text()).toContain('Copy link');
    vi.unstubAllGlobals();
  });

  it('says when the browser does not let it copy', async () => {
    vi.stubGlobal('navigator', {});
    await open();

    await page.click('Copy link');

    expect(text()).toContain("Couldn't copy");
    vi.unstubAllGlobals();
  });
});
