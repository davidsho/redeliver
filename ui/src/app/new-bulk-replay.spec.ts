import { TestRequest } from '@angular/common/http/testing';
import { SignedInPage } from '../testing/signed-in-page';
import { User } from './signed-in-user';

const PREVIEW = {
  count: 1200,
  willFail: 0,
  unavailable: 0,
  maybeStored: 0,
  lastId: 99,
  lastAuditId: 40,
  receivers: [{ stream: 'ORDERS', consumers: ['billing', 'shipping'] }],
};
const ADDRESS = '/bulk-replays/new?stream=ORDERS&subject=orders.*';

describe('NewBulkReplay', () => {
  let page: SignedInPage;

  beforeEach(() => {
    vi.useFakeTimers();
  });

  afterEach(() => {
    page.close();
    vi.useRealTimers();
  });

  async function open(address = ADDRESS, role: User['role'] = 'operator'): Promise<void> {
    page = await SignedInPage.open(address, (time) => vi.advanceTimersByTimeAsync(time), { role });
  }

  function previewRequest(): TestRequest {
    return page.http.expectOne((sent) => sent.url === '/api/bulk-replays/preview');
  }

  async function answerPreview(preview: object = PREVIEW): Promise<void> {
    previewRequest().flush(preview);
    await page.wait();
  }

  async function submit(): Promise<TestRequest> {
    page.element
      .querySelector('form')!
      .dispatchEvent(new Event('submit', { cancelable: true, bubbles: true }));
    await page.wait();
    return page.http.expectOne((sent) => sent.method === 'POST');
  }

  async function chooseRate(rate: string): Promise<void> {
    page.field('rate').value = rate;
    page.field('rate').dispatchEvent(new Event('change'));
    await page.wait();
  }

  async function refuse(request: TestRequest, status: number, detail: string): Promise<void> {
    request.flush({ detail }, { status, statusText: 'Refused' });
    await page.wait();
  }

  it('shows how many would be sent, how many cannot, and who would receive any', async () => {
    await open();
    const request = previewRequest();
    const { params } = request.request;
    expect(params.keys().map((key) => `${key}=${params.get(key)}`)).toEqual([
      'stream=ORDERS',
      'subject=orders.*',
    ]);
    request.flush({ ...PREVIEW, unavailable: 7, willFail: 5, maybeStored: 3 });
    await page.wait();

    expect(page.text).toContain('Open failures with stream ORDERS, subject orders.*');
    expect(page.text).toContain('1,200 will be sent, oldest first');
    expect(page.text).toContain("7 can't be sent, because the message is no longer available");
    expect(page.text).toContain('5 of those to be sent will fail');
    expect(page.text).toContain('3 of those to be sent may already have been stored');
    expect(page.text).toContain('billing');
    expect(page.text).toContain('shipping');
  });

  it('starts what was shown at 10 a second, and opens the job', async () => {
    await open();
    await answerPreview();
    expect(page.field('rate').value).toBe('10');
    const request = await submit();

    expect(request.request.url).toBe('/api/bulk-replays?stream=ORDERS&subject=orders.*');
    expect(request.request.body).toEqual({ rate: 10, lastId: 99, lastAuditId: 40 });
    expect((page.control('Starting') as HTMLButtonElement).disabled).toBe(true);
    request.flush({ id: 3 });
    await page.wait();
    expect(page.address).toBe('/bulk-replays/3');
  });

  it('starts at another rate', async () => {
    await open();
    await answerPreview();
    await chooseRate('50');

    expect((await submit()).request.body).toEqual({ rate: 50, lastId: 99, lastAuditId: 40 });
  });

  it('says who started the job that is running', async () => {
    await open();
    await answerPreview();
    await refuse(await submit(), 409, 'olivia has started bulk replay 2.');

    expect(page.text).toContain('olivia has started bulk replay 2.');
    expect(page.has('Replay 1,200 now')).toBe(true);
  });

  it('shows the preview again when something changed since', async () => {
    await open();
    await answerPreview();
    await refuse(await submit(), 412, 'Someone has reopened a failure.');
    await answerPreview({ ...PREVIEW, count: 1201 });

    expect(page.text).toContain('Someone has reopened a failure.');
    expect(page.has('Replay 1,201 now')).toBe(true);
  });

  it('keeps the chosen rate when it shows the preview again', async () => {
    await open();
    await answerPreview();
    await chooseRate('2');
    await refuse(await submit(), 412, 'A failure was changed.');
    await answerPreview();
    expect(page.field('rate').value).toBe('2');

    await page.click('Check again');
    await answerPreview();
    expect((await submit()).request.body).toMatchObject({ rate: 2 });
  });

  it('cannot start with nothing to send', async () => {
    await open();
    await answerPreview({ ...PREVIEW, count: 0, unavailable: 2, receivers: [] });

    expect(page.text).toContain('There is nothing to send.');
    expect(page.element.querySelector('form')).toBeNull();
  });

  it('cannot start when no stream would store any of it', async () => {
    await open();
    await answerPreview({ ...PREVIEW, willFail: 1200, receivers: [] });

    expect((page.control('Replay 1,200 now') as HTMLButtonElement).disabled).toBe(true);
  });

  it('says why there is no preview, and checks again', async () => {
    await open();
    await refuse(previewRequest(), 422, 'More than 10,000 failures match. Narrow the filter.');
    expect(page.text).toContain('Narrow the filter.');
    expect(page.element.querySelector('form')).toBeNull();

    await page.click('Check again');
    await answerPreview();
    expect(page.has('Replay 1,200 now')).toBe(true);
  });

  it('goes back to the same list', async () => {
    await open();

    expect(page.control('Back to the failures').getAttribute('href')).toBe(
      '/failures?stream=ORDERS&subject=orders.*',
    );
  });

  it('offers a Viewer nothing, and asks for nothing', async () => {
    await open(ADDRESS, 'viewer');

    expect(page.text).toContain('Only an Operator');
    page.http.expectNone((sent) => sent.url.startsWith('/api/bulk-replays'));
  });
});
