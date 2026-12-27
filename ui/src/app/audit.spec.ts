import { TestRequest } from '@angular/common/http/testing';
import { TestBed } from '@angular/core/testing';
import { Title } from '@angular/platform-browser';
import { SignedInPage } from '../testing/signed-in-page';
import { User } from './signed-in-user';

const SIGN_IN = {
  id: 1,
  at: '2026-12-24T08:00:00Z',
  action: 'signIn',
  username: 'olivia',
  usesSingleSignOn: false,
  affectedUsername: null,
  failureId: null,
  isFailureKept: false,
  bulkReplayId: null,
  isBulkReplayKept: false,
  subject: null,
  result: 'succeeded',
  detail: null,
};
const REPLAY = {
  ...SIGN_IN,
  id: 2,
  action: 'replay',
  failureId: 7,
  isFailureKept: true,
  subject: 'orders.eu.paid',
  detail: 'Stored in ORDERS at sequence 43',
};

describe('Audit', () => {
  let page: SignedInPage;

  beforeEach(() => {
    vi.useFakeTimers();
  });

  afterEach(() => {
    page.close();
    vi.useRealTimers();
  });

  async function open(address = '/audit', role: User['role'] = 'admin'): Promise<void> {
    page = await SignedInPage.open(address, (time) => vi.advanceTimersByTimeAsync(time), { role });
  }

  function request(): TestRequest {
    return page.http.expectOne((sent) => sent.url === '/api/audit');
  }

  function askedFor(sent: TestRequest): Record<string, string | null> {
    const { params } = sent.request;
    return Object.fromEntries(params.keys().map((key) => [key, params.get(key)]));
  }

  async function answer(entries: object[], hasOlder = false): Promise<void> {
    request().flush({ entries, hasOlder });
    await page.wait();
  }

  function rows(): string[] {
    return [...page.element.querySelectorAll('tbody tr')].map((row) =>
      row.textContent.replace(/\s+/g, ' ').trim(),
    );
  }

  async function submit(): Promise<void> {
    page.element
      .querySelector('form')!
      .dispatchEvent(new Event('submit', { cancelable: true, bubbles: true }));
    await page.wait();
  }

  function select(action: string): void {
    page.element.querySelector<HTMLSelectElement>('#audit-action')!.value = action;
  }

  it('lists who did what, when, to what and with which result', async () => {
    await open();
    await answer([
      REPLAY,
      SIGN_IN,
      {
        ...SIGN_IN,
        id: 3,
        action: 'changeRole',
        username: 'david',
        affectedUsername: 'olivia',
        detail: 'Viewer to Operator',
      },
    ]);

    expect(rows()[0]).toContain('olivia');
    expect(rows()[0]).toContain('Replay');
    expect(rows()[0]).toContain('orders.eu.paid');
    expect(rows()[0]).toContain('Succeeded');
    expect(rows()[0]).toContain('Stored in ORDERS at sequence 43');
    expect(rows()[1]).toContain('Sign in');
    expect(rows()[2]).toContain('Change role');
    expect(rows()[2]).toContain('Viewer to Operator');
    expect(page.element.querySelector('time')!.getAttribute('datetime')).toBe(REPLAY.at);
    expect(TestBed.inject(Title).getTitle()).toBe('Audit log | Redeliver');
  });

  it('links to a failure only while it exists, and stays readable afterwards', async () => {
    await open();
    await answer([REPLAY, { ...REPLAY, id: 3, failureId: 5, isFailureKept: false }]);

    expect(page.control('Failure 7').getAttribute('href')).toBe('/failures/7');
    expect(page.has('Failure 5')).toBe(false);
    expect(rows()[1]).toContain('Failure 5 (deleted)');
    expect(rows()[1]).toContain('orders.eu.paid');
  });

  it('links what a bulk replay did to its page, only while it exists', async () => {
    await open();
    await answer([
      { ...REPLAY, bulkReplayId: 3, isBulkReplayKept: true },
      { ...SIGN_IN, id: 3, action: 'startBulkReplay', bulkReplayId: 2 },
      { ...SIGN_IN, id: 4, action: 'cancelBulkReplay', bulkReplayId: 2 },
      { ...SIGN_IN, id: 5, action: 'resumeBulkReplay', bulkReplayId: 2 },
    ]);

    expect(page.control('Bulk replay 3').getAttribute('href')).toBe('/bulk-replays/3');
    expect(page.control('Failure 7').getAttribute('href')).toBe('/failures/7');
    expect(page.has('Bulk replay 2')).toBe(false);
    expect(rows()[1]).toContain('Start bulk replay Bulk replay 2 (deleted)');
    expect(rows()[2]).toContain('Cancel bulk replay');
    expect(rows()[3]).toContain('Resume bulk replay');
  });

  it('links an edited copy to the message it came from', async () => {
    await open();
    await answer([
      { ...SIGN_IN, action: 'sendEditedCopy', originalStream: 'ORDERS', originalSequence: 42 },
    ]);

    expect(rows()[0]).toContain('Send edited copy');
    expect(page.control('Message 42 in ORDERS').getAttribute('href')).toBe(
      '/messages/42?stream=ORDERS',
    );
  });

  it.each([
    ['unknown', 'Result unknown'],
    ['failed', 'Failed'],
    ['refused', 'Refused'],
    ['unconfirmed', 'Not confirmed'],
    ['sent', 'Sent without confirmation'],
    ['nobodyListening', 'Nobody was listening'],
  ])('shows the result %s as "%s"', async (result, shown) => {
    await open();
    await answer([{ ...SIGN_IN, result }]);

    expect(rows()[0]).toContain(shown);
  });

  it('shows who uses single sign-on', async () => {
    await open();
    await answer([SIGN_IN, { ...SIGN_IN, id: 2, usesSingleSignOn: true }]);

    expect(rows()[0]).not.toContain('Uses single sign-on');
    expect(rows()[1]).toContain('Uses single sign-on');
  });

  it("says so when a username isn't shown", async () => {
    await open();
    await answer([{ ...SIGN_IN, username: null, result: 'failed' }]);

    expect(rows()[0]).toContain('Unknown username');
  });

  it('filters by user, action and time, and keeps the filters in the address', async () => {
    await open('/audit?before=9');
    expect(askedFor(request())).toEqual({ before: '9' });
    page.field('audit-username').value = ' olivia ';
    select('replay');
    page.field('audit-from').value = '2026-12-24T08:00:00';
    page.field('audit-until').value = '2026-12-24T09:00:00';
    await submit();

    const expected = {
      username: 'olivia',
      action: 'replay',
      from: new Date('2026-12-24T08:00:00').toISOString(),
      until: new Date('2026-12-24T09:00:00').toISOString(),
    };
    expect(askedFor(request())).toEqual(expected);
    expect(page.address).toBe(
      `/audit?username=olivia&action=replay&from=${expected.from}&until=${expected.until}`,
    );
  });

  it('fills the filters from the address, and clears them', async () => {
    const from = new Date('2026-12-24T08:00:00').toISOString();
    await open(`/audit?username=olivia&action=replay&from=${from}`);
    await answer([]);

    expect(page.field('audit-username').value).toBe('olivia');
    expect(page.field('audit-action').value).toBe('replay');
    expect(new Date(page.field('audit-from').value).toISOString()).toBe(from);
    expect(page.text).toContain('No entries match these filters.');

    page.field('audit-until').value = '2026-12-24T09:00:00';
    await page.click('Clear filters');
    expect(askedFor(request())).toEqual({});
    for (const field of ['audit-username', 'audit-action', 'audit-from', 'audit-until']) {
      expect(page.field(field).value).toBe('');
    }
    expect(page.has('Clear filters')).toBe(false);
  });

  it('goes to older entries with the same filters, and back to the newest', async () => {
    await open('/audit?username=olivia');
    await answer([REPLAY, SIGN_IN], true);
    expect(page.has('Newest')).toBe(false);

    await page.click('Older');
    expect(askedFor(request())).toEqual({ username: 'olivia', before: '1' });
    expect(page.has('Older')).toBe(false);

    await page.click('Newest');
    expect(askedFor(request())).toEqual({ username: 'olivia' });
  });

  it('says why it has no entries to show', async () => {
    await open('/audit?action=nothing');
    request().flush(
      { detail: 'There is no such action.' },
      { status: 400, statusText: 'Bad Request' },
    );
    await page.wait();

    expect(page.text).toContain('There is no such action.');
    expect(page.text).not.toContain('No entries match');
  });

  it('loads again when the same filters are applied', async () => {
    await open('/audit?username=olivia');
    request().flush(
      { detail: "Redeliver can't use its database at the moment." },
      { status: 503, statusText: 'Service Unavailable' },
    );
    await page.wait();

    await submit();
    expect(askedFor(request())).toEqual({ username: 'olivia' });
    expect(page.text).not.toContain("Redeliver can't use its database");
  });

  it.each(['viewer', 'operator', 'publisher'] as const)(
    'offers a %s nothing, and asks for nothing',
    async (role) => {
      await open('/audit', role);

      expect(page.text).toContain('Only an Admin can read the audit log');
      expect(page.element.querySelector('form')).toBeNull();
      page.http.expectNone((sent) => sent.url === '/api/audit');
    },
  );
});
