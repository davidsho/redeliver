import { TestRequest } from '@angular/common/http/testing';
import { FAILURE, SignedInPage } from '../testing/signed-in-page';
import { User } from './signed-in-user';

const MESSAGE = { headers: [], body: { size: 5, format: 'text', text: 'hello', isCut: false } };
const DISCARDED = { ...FAILURE, status: 'discarded', version: 1 };
const URL = '/api/failures/7/discard';

describe('Discard', () => {
  let page: SignedInPage;

  beforeEach(() => {
    vi.useFakeTimers();
  });

  afterEach(() => {
    page.close();
    vi.useRealTimers();
  });

  async function open(
    failure: object = FAILURE,
    { role = 'operator' as User['role'], message = MESSAGE as object | null } = {},
  ): Promise<void> {
    page = await SignedInPage.open('/failures/7', (time) => vi.advanceTimersByTimeAsync(time), {
      role,
    });
    await page.answerList([failure]);
    await page.answerFailure(failure, message);
  }

  async function confirm(reason = ''): Promise<TestRequest> {
    await page.click('Discard');
    page.type('reason', reason);
    await page.click('Discard now');
    return page.http.expectOne({ url: URL, method: 'POST' });
  }

  async function succeed(request: TestRequest): Promise<void> {
    request.flush(null, { status: 204, statusText: 'No Content' });
    await page.wait();
  }

  function text(): string {
    return page.textOf('message');
  }

  it('asks for a reason, and sends nothing until confirmed', async () => {
    await open();
    await page.click('Discard');

    expect(document.activeElement).toBe(page.field('reason'));
    expect(page.field('reason').maxLength).toBe(500);
    expect(text()).toContain("The original message isn't touched");

    await page.click('Cancel');

    expect(text()).not.toContain('Discard this failure?');
    expect(document.activeElement).toBe(page.control('Discard'));
    page.http.expectNone(URL);
  });

  it('sends the reason, then shows the new status here and in the list', async () => {
    await open();
    const request = await confirm('A test order');
    expect(request.request.body).toEqual({ version: 0, reason: 'A test order' });
    expect(page.control('Discarding')).toHaveProperty('disabled', true);

    await succeed(request);
    await page.answerFailure(DISCARDED, MESSAGE);
    await page.answerList([]);

    expect(text()).toContain('Discarded');
    expect(page.has('Discard now')).toBe(false);
    expect(document.activeElement).toBe(page.control('Reopen'));
    expect(page.textOf('failures')).toContain('No open failures');
  });

  it('reopens a discarded failure', async () => {
    await open(DISCARDED);
    expect(page.has('Discard')).toBe(false);
    await page.click('Reopen');

    const request = page.http.expectOne({ url: '/api/failures/7/reopen', method: 'POST' });
    expect(request.request.body).toEqual({ version: 1 });
    await succeed(request);
    await page.answerFailure({ ...FAILURE, version: 2 }, MESSAGE);

    expect(text()).toContain('Open');
    expect(page.has('Discard')).toBe(true);
    expect(page.has('Discard now')).toBe(false);
  });

  it('says that someone else changed the failure first, and shows what became of it', async () => {
    await open();
    (await confirm()).flush(
      { detail: 'Someone has replayed or changed this failure.' },
      { status: 409, statusText: 'Conflict' },
    );
    await page.wait();
    await page.answerFailure({ ...FAILURE, status: 'replayed', version: 2 }, MESSAGE);

    expect(text()).toContain('Someone has replayed or changed this failure.');
    expect(text()).toContain('Replayed');
    expect(page.has('Discard')).toBe(false);
    expect(page.has('Reopen')).toBe(false);
  });

  it('keeps the reason when Redeliver does not answer, to try again', async () => {
    await open();
    (await confirm('A test order')).error(new ProgressEvent('error'));
    await page.wait();
    await page.answerFailure(FAILURE, MESSAGE);

    expect(text()).toContain("didn't say whether it saved this");
    expect(page.field('reason').value).toBe('A test order');
  });

  it('is offered when the message is no longer available', async () => {
    await open({ ...FAILURE, subject: null, isMessageAvailable: false }, { message: null });

    expect((await confirm()).request.body).toEqual({ version: 0, reason: '' });
  });

  for (const failure of [FAILURE, DISCARDED]) {
    it(`is not offered to a Viewer when the failure is ${failure.status}`, async () => {
      await open(failure, { role: 'viewer' });

      expect(page.has('Discard')).toBe(false);
      expect(page.has('Reopen')).toBe(false);
    });
  }
});
