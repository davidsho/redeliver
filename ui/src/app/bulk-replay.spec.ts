import { TestRequest } from '@angular/common/http/testing';
import { TestBed } from '@angular/core/testing';
import { Title } from '@angular/platform-browser';
import { SignedInPage } from '../testing/signed-in-page';
import { User } from './signed-in-user';

const JOB = {
  id: 3,
  username: 'olivia',
  startedAt: '2026-12-24T08:00:00Z',
  resumedBy: null as string | null,
  resumedAt: null as string | null,
  endedAt: null as string | null,
  rate: 10,
  filter: { stream: 'ORDERS', consumer: null, subject: null, from: null, until: null },
  state: 'running',
  problem: null as string | null,
  total: 2000,
  sent: 1200,
  failed: 30,
  skipped: 4,
  remaining: 766,
  items: [] as object[],
  hasMore: false,
};
const FAILED = {
  position: 5,
  failureId: 7,
  isFailureKept: true,
  subject: 'orders.eu.paid',
  outcome: 'failed',
  detail: 'No stream stores this subject.',
};

describe('BulkReplay', () => {
  let page: SignedInPage;

  beforeEach(() => {
    vi.useFakeTimers();
  });

  afterEach(() => {
    page.close();
    vi.useRealTimers();
  });

  async function open(role: User['role'] = 'operator', address = '/bulk-replays/3') {
    page = await SignedInPage.open(address, (time) => vi.advanceTimersByTimeAsync(time), { role });
  }

  function request(): TestRequest {
    return page.http.expectOne((sent) => sent.url === '/api/bulk-replays/3');
  }

  async function answer(job: object): Promise<void> {
    request().flush({ ...JOB, ...job });
    await page.wait();
  }

  function counts(): string[] {
    return [...page.element.querySelectorAll('.counts div')].map((each) =>
      each.textContent.replace(/\s+/g, ' ').trim(),
    );
  }

  it('shows how far it is, and keeps that up to date within 5 seconds', async () => {
    await open('viewer');
    await answer({});
    expect(counts()).toEqual(['Sent1,200', 'Failed30', 'Skipped4', 'Remaining766']);
    expect(page.text).toContain('Running');
    expect(page.text).toContain('Open failures with stream ORDERS, 2,000 in all, at most 10');
    expect(page.text).toContain('Started by olivia');
    expect(TestBed.inject(Title).getTitle()).toBe('Bulk replay 3 | Redeliver');

    await page.wait(3000);
    expect(request().request.headers.has('Redeliver-Automatic')).toBe(true);
  });

  it('lists what needs a look, with the reason and a link while the failure exists', async () => {
    await open('viewer');
    await answer({
      items: [
        FAILED,
        {
          ...FAILED,
          position: 6,
          failureId: 8,
          isFailureKept: false,
          subject: null,
          outcome: 'skipped',
          detail: 'It expired.',
        },
      ],
      hasMore: true,
    });

    const rows = [...page.element.querySelectorAll('tbody tr')].map((row) => row.textContent);
    expect(rows[0]).toContain('No stream stores this subject.');
    expect(page.control('Failure 7').getAttribute('href')).toBe('/failures/7');
    expect(rows[1]).toContain('Failure 8 (deleted)');
    expect(rows[1]).toContain('Skipped');
    expect(page.has('Failure 8')).toBe(false);

    await page.click('Next');
    expect(page.address).toBe('/bulk-replays/3?after=6');
    const next = request();
    expect(next.request.params.get('after')).toBe('6');
    next.flush({ ...JOB, items: [] });
    await page.wait();
    await page.click('First');
    expect(page.address).toBe('/bulk-replays/3');
  });

  it('says why it was interrupted, and that it does not carry on', async () => {
    await open();
    await answer({ state: 'interrupted', problem: "NATS didn't answer." });

    expect(page.text).toContain("Interrupted: NATS didn't answer.");
    expect(page.text).toContain("It doesn't carry on by itself.");
    expect(page.has('Cancel this bulk replay')).toBe(true);
  });

  it('is resumed by any Operator, and shows that at once', async () => {
    await open();
    await answer({ state: 'interrupted', problem: "NATS didn't answer." });
    await page.click('Resume this bulk replay');
    page.http.expectOne('/api/bulk-replays/3/resume').flush(null);
    await page.wait();
    await answer({ resumedBy: 'oscar', resumedAt: '2026-12-24T08:05:00Z' });

    expect(page.text).toContain('Running');
    expect(page.text).toContain('Started by olivia');
    expect(page.text).toContain('Last resumed by oscar on');
    expect(page.has('Resume this bulk replay')).toBe(false);
  });

  it('says why it could not be resumed', async () => {
    await open();
    await answer({ state: 'interrupted' });
    await page.click('Resume this bulk replay');
    page.http
      .expectOne('/api/bulk-replays/3/resume')
      .flush(
        { detail: 'oscar has started bulk replay 4, which is still running.' },
        { status: 409, statusText: 'Conflict' },
      );
    await page.wait();
    await answer({ state: 'interrupted' });

    expect(page.text).toContain('oscar has started bulk replay 4');
    expect(page.has('Resume this bulk replay')).toBe(true);
  });

  it.each([
    ['running', 'operator', {}],
    ['cancelled', 'operator', { state: 'cancelled' }],
    ['finished', 'operator', { state: 'finished', remaining: 0 }],
    ['interrupted with nothing left', 'operator', { state: 'interrupted', remaining: 0 }],
    ['interrupted', 'viewer', { state: 'interrupted' }],
  ] as const)('offers no button to resume one that is %s, to the role %s', async (_, role, job) => {
    await open(role);
    await answer(job);

    expect(page.text).toContain('Started by olivia');
    expect(page.has('Resume this bulk replay')).toBe(false);
  });

  it('is cancelled by any Operator, and shows that at once', async () => {
    await open();
    await answer({});
    await page.click('Cancel this bulk replay');
    page.http.expectOne('/api/bulk-replays/3/cancel').flush(null);
    await page.wait();
    await answer({ state: 'cancelled', endedAt: '2026-12-24T08:02:00Z' });

    expect(page.text).toContain('Cancelled');
    expect(page.text).toContain('Ended on');
    expect(page.has('Cancel this bulk replay')).toBe(false);
  });

  it('shows at once that it was cancelled, even if an earlier check has no answer yet', async () => {
    await open();
    await answer({});
    await page.wait(3000);
    const earlier = request();
    await page.click('Cancel this bulk replay');
    page.http.expectOne('/api/bulk-replays/3/cancel').flush(null);
    await page.wait();

    expect(earlier.cancelled).toBe(true);
    await answer({ state: 'cancelled' });
    expect(page.text).toContain('Cancelled');
  });

  it('says that one was interrupted before it was cancelled', async () => {
    await open();
    await answer({ state: 'cancelled', problem: "NATS didn't answer." });

    expect(page.text).toContain("Cancelled. It was interrupted before that: NATS didn't answer.");
  });

  it('says why it could not be cancelled', async () => {
    await open();
    await answer({});
    await page.click('Cancel this bulk replay');
    page.http
      .expectOne('/api/bulk-replays/3/cancel')
      .flush(
        { detail: 'This bulk replay has already ended.' },
        { status: 409, statusText: 'Conflict' },
      );
    await page.wait();
    await answer({ state: 'finished', remaining: 0 });

    expect(page.text).toContain('This bulk replay has already ended.');
    expect(page.has('Cancel this bulk replay')).toBe(false);
  });

  it('offers a Viewer no button to cancel', async () => {
    await open('viewer');
    await answer({});

    expect(page.has('Cancel')).toBe(false);
  });

  it('keeps what it showed while Redeliver cannot answer', async () => {
    await open();
    await answer({});
    await page.wait(3000);
    request().flush(
      { detail: "Redeliver can't use its database." },
      { status: 503, statusText: 'Service Unavailable' },
    );
    await page.wait();

    expect(page.text).toContain("This page isn't up to date");
    expect(counts()[0]).toBe('Sent1,200');
  });

  it('lists them for anyone, a page at a time', async () => {
    await open('viewer', '/bulk-replays');
    const list = page.http.expectOne('/api/bulk-replays');
    list.flush({ bulkReplays: [JOB, { ...JOB, id: 2, state: 'interrupted' }], hasOlder: true });
    await page.wait();

    expect(page.control('Bulk replay 3').getAttribute('href')).toBe('/bulk-replays/3');
    const rows = [...page.element.querySelectorAll('tbody tr')].map((row) => row.textContent);
    expect(rows[0]).toContain('olivia');
    expect(rows[0]).toContain('2,000');
    expect(rows[1]).toContain('Interrupted');

    await page.click('Older');
    expect(page.address).toBe('/bulk-replays?before=2');
    const older = page.http.expectOne((sent) => sent.url === '/api/bulk-replays');
    expect(older.request.params.get('before')).toBe('2');
    older.flush({ bulkReplays: [{ ...JOB, id: 1 }], hasOlder: false });
    await page.wait();
    expect(page.has('Bulk replay 1')).toBe(true);
    expect(page.has('Older')).toBe(false);
    await page.click('Newest');
    expect(page.address).toBe('/bulk-replays');
  });
});
