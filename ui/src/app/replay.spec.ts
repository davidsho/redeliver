import { TestRequest } from '@angular/common/http/testing';
import { FAILURE, SignedInPage } from '../testing/signed-in-page';
import { User } from './signed-in-user';

const MESSAGE = { headers: [], body: { size: 5, format: 'text', text: 'hello', isCut: false } };
const RECEIVERS = [{ stream: 'ORDERS', consumers: ['billing', 'shipping'] }];
const REPLAYED = { ...FAILURE, status: 'replayed', version: 2 };
const URL = '/api/failures/7/replay';

describe('Replay', () => {
  let page: SignedInPage;

  beforeEach(() => {
    vi.useFakeTimers();
  });

  afterEach(() => {
    page.close();
    vi.useRealTimers();
  });

  async function open(failure: object = FAILURE, role: User['role'] = 'operator'): Promise<void> {
    page = await SignedInPage.open('/failures/7', (time) => vi.advanceTimersByTimeAsync(time), {
      role,
    });
    await page.answerList([failure]);
    await page.answerFailure(failure, MESSAGE);
  }

  async function confirm(): Promise<TestRequest> {
    await page.click('Replay');
    await page.answerReceivers(7, RECEIVERS);
    await page.click('Replay now');
    return page.http.expectOne({ url: URL, method: 'POST' });
  }

  async function fail(request: TestRequest, status: number, detail: string): Promise<void> {
    request.flush({ detail }, { status, statusText: 'Refused' });
    await page.wait();
  }

  function text(): string {
    return page.textOf('message');
  }

  it('shows the receivers and that the original stays, and sends nothing until confirmed', async () => {
    await open();
    await page.click('Replay');

    expect(document.activeElement!.textContent).toBe('Replay this message?');
    expect(page.control('Replay now')).toHaveProperty('disabled', true);
    await page.answerReceivers(7, RECEIVERS);

    expect(text()).toContain('billing');
    expect(text()).toContain('shipping');
    expect(text()).toContain('The original message stays in its stream');
    expect(text()).not.toContain('already');
    expect(page.control('Replay now')).toHaveProperty('disabled', false);
    page.http.expectNone(URL);

    await page.click('Cancel');

    expect(text()).not.toContain('Replay this message?');
    expect(document.activeElement).toBe(page.control('Replay'));
    page.http.expectNone(URL);
  });

  it('shows where the message was stored, and the new status here and in the list', async () => {
    await open();
    const request = await confirm();
    expect(request.request.body).toEqual({ version: 0 });
    expect(page.control('Replaying')).toHaveProperty('disabled', true);

    request.flush({ stream: 'ORDERS', sequence: 43, isRecorded: true });
    await page.wait();
    await page.answerFailure(REPLAYED, MESSAGE);
    await page.answerList([]);

    expect(text()).toContain('Stored in ORDERS at sequence 43');
    expect(text()).toContain('Replayed');
    expect(text()).not.toContain("couldn't save");
    expect(page.has('Replay again')).toBe(true);
    expect(page.textOf('failures')).toContain('No open failures');
  });

  it('says when the message was stored but that could not be saved', async () => {
    await open();
    (await confirm()).flush({ stream: 'ORDERS', sequence: 43, isRecorded: false });
    await page.wait();

    expect(text()).toContain('Stored in ORDERS at sequence 43');
    expect(text()).toContain("Don't replay it again");
  });

  it('cannot be confirmed when no stream stores the subject', async () => {
    await open();
    await page.click('Replay');
    await page.answerReceivers(7, []);

    expect(text()).toContain('No stream stores this subject');
    expect(text()).not.toContain('every consumer listed');
    expect(page.control('Replay now')).toHaveProperty('disabled', true);
  });

  it('shows why it failed, and then sends the new version', async () => {
    await open();
    await fail(await confirm(), 422, 'No stream stores this subject any more.');
    await page.answerFailure({ ...FAILURE, version: 1 }, MESSAGE);

    expect(text()).toContain('No stream stores this subject any more.');
    expect(text()).toContain('Open');
    expect(text()).not.toContain('Stored in');

    const again = await confirm();
    expect(again.request.body).toEqual({ version: 1 });
    expect(text()).not.toContain('No stream stores this subject any more.');
  });

  it('says that the message may have been stored when Redeliver does not answer', async () => {
    await open();
    (await confirm()).error(new ProgressEvent('error'));
    await page.wait();

    expect(text()).toContain('may or may not have been stored');
  });

  for (const status of ['replayed', 'discarded']) {
    it(`warns before it replays a failure that was already ${status}`, async () => {
      await open({ ...FAILURE, status, version: 2 });
      await page.click(status === 'replayed' ? 'Replay again' : 'Replay');

      expect(text()).toContain(`already ${status}`);
    });
  }

  it('can go ahead when the receivers cannot be worked out, after saying so', async () => {
    await open();
    await page.click('Replay');
    await fail(page.http.expectOne('/api/failures/7/receivers'), 501, 'A stream renames it.');

    expect(text()).toContain('A stream renames it.');
    expect(page.control('Replay now')).toHaveProperty('disabled', false);
  });

  it('shows nothing about one failure when another was opened before the answer', async () => {
    const other = { ...FAILURE, id: 9, announcedAt: '2026-12-24T07:00:00Z' };
    page = await SignedInPage.open('/failures/7', (time) => vi.advanceTimersByTimeAsync(time));
    await page.answerList([FAILURE, other]);
    await page.answerFailure(FAILURE, MESSAGE);
    const request = await confirm();

    await page.press('j');
    await page.answerFailure(other, MESSAGE);
    request.flush({ stream: 'ORDERS', sequence: 43, isRecorded: true });
    await page.wait();
    await page.answerFailure(other, MESSAGE);

    expect(text()).not.toContain('Stored in');
    expect(page.has('Replay')).toBe(true);
  });

  it('is not offered to a Viewer', async () => {
    await open(FAILURE, 'viewer');

    expect(page.has('Replay')).toBe(false);
  });

  it('is not offered when the message is no longer available', async () => {
    page = await SignedInPage.open('/failures/7', (time) => vi.advanceTimersByTimeAsync(time));
    await page.answerFailure({ ...FAILURE, subject: null, isMessageAvailable: false }, null);

    expect(page.has('Replay')).toBe(false);
  });
});
