import { SignedInPage } from '../testing/signed-in-page';

const MEGABYTE = 1024 * 1024;

describe('Copies', () => {
  let page: SignedInPage;

  beforeEach(async () => {
    vi.useFakeTimers();
    page = await SignedInPage.open('/?show=streams', (time) => vi.advanceTimersByTimeAsync(time));
    await page.answerCounts([]);
  });

  afterEach(() => {
    page.close();
    vi.useRealTimers();
  });

  function rows(): string[] {
    return [...page.section('streams').querySelectorAll('app-copies li')].map((row) =>
      row.textContent.replace(/\s+/g, ' ').trim(),
    );
  }

  it('shows nothing if no stream is copied', async () => {
    await page.answerCopies([]);

    expect(page.textOf('streams')).not.toContain('Copies');
  });

  it('shows how far behind each copy is, what its stream holds and the space it uses', async () => {
    await page.answerCopies([
      { stream: 'ORDERS', problem: null, progress: { behind: 0, held: 0, bytes: 3.44 * MEGABYTE } },
      { stream: 'JOBS', problem: null, progress: { behind: 1, held: 1, bytes: 0 } },
      { stream: 'MAIL', problem: null, progress: { behind: 1200, held: 1500, bytes: 10 } },
      { stream: 'NEW', problem: null, progress: null },
    ]);

    expect(page.textOf('streams')).toContain('Copies');
    expect(rows()).toEqual([
      'ORDERS Up to date, 3.4 MB',
      'JOBS 1 message behind, 0 MB JOBS is keeping up to 1 handled message for it',
      'MAIL 1,200 messages behind, under 0.1 MB MAIL is keeping up to 1,500 handled messages for it',
      'NEW Not copying yet',
    ]);
  });

  it('says what is wrong with a copy, and how far it got', async () => {
    await page.answerCopies([
      { stream: 'GONE', problem: 'There is no stream GONE.', progress: null },
      { stream: 'FULL', problem: 'NATS can’t.', progress: { behind: 2, held: 0, bytes: 0 } },
    ]);

    expect(rows()).toEqual([
      'GONE There is no stream GONE.',
      'FULL NATS can’t. 2 messages behind, 0 MB',
    ]);
  });

  it('says what is wrong if the first answer never came', async () => {
    page.http
      .expectOne('/api/copies')
      .flush({}, { status: 503, statusText: 'Service Unavailable' });
    await page.wait();

    expect(page.textOf('streams')).toContain('Copies');
    expect(page.textOf('streams')).toContain("This isn't up to date");
  });

  it('checks every 3 seconds, without counting as use of the session, and says if it fails', async () => {
    await page.answerCopies([{ stream: 'NEW', problem: null, progress: null }]);
    await page.wait(3000);

    const check = page.http.expectOne('/api/copies');
    expect(check.request.headers.has('Redeliver-Automatic')).toBe(true);
    check.flush({}, { status: 503, statusText: 'Service Unavailable' });
    await page.wait();

    expect(page.textOf('streams')).toContain("This isn't up to date");
    expect(rows()).toEqual(['NEW Not copying yet']);
  });
});
