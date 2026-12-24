import { provideHttpClient } from '@angular/common/http';
import { HttpTestingController, provideHttpClientTesting } from '@angular/common/http/testing';
import { TestBed } from '@angular/core/testing';
import { provideRouter, withComponentInputBinding } from '@angular/router';
import { RouterTestingHarness } from '@angular/router/testing';
import { FailureDetails } from './failure-details';
import { SessionEnded } from './session-ended';

const FAILURE = {
  id: 7,
  kind: 'terminated',
  stream: 'ORDERS',
  consumer: 'billing',
  sequence: 42,
  deliveries: 3,
  reason: 'no such customer',
  announcedAt: '2026-12-24T08:00:00Z',
  subject: 'orders.created',
  isMessageAvailable: true,
  status: 'open',
};

const BODY = { size: 5, format: 'text', text: 'hello', isCut: false };

describe('FailureDetails', () => {
  let harness: RouterTestingHarness;
  let http: HttpTestingController;

  beforeEach(async () => {
    TestBed.configureTestingModule({
      providers: [
        provideHttpClient(),
        provideHttpClientTesting(),
        provideRouter(
          [{ path: 'failures/:id', component: FailureDetails }],
          withComponentInputBinding(),
        ),
      ],
    });
    http = TestBed.inject(HttpTestingController);
    harness = await RouterTestingHarness.create('/failures/7?stream=ORDERS');
  });

  function page(): HTMLElement {
    harness.detectChanges();
    return harness.routeNativeElement!;
  }

  function answer(body: object, headers: object[] = []): void {
    http.expectOne('/api/failures/7').flush({ failure: FAILURE, message: { headers, body } });
  }

  it('shows the details, headers and body', () => {
    answer(BODY, [
      { name: 'Tag', value: 'one' },
      { name: 'Tag', value: 'two' },
    ]);

    const text = page().textContent;
    for (const shown of ['ORDERS', 'billing', 'orders.created', '42', '3', 'no such customer']) {
      expect(text).toContain(shown);
    }
    expect(text).toContain('Open');
    expect([...page().querySelectorAll('tbody tr')].map((row) => row.textContent?.trim())).toEqual([
      'Tagone',
      'Tagtwo',
    ]);
    expect(page().querySelector('pre')!.textContent).toBe('hello');
  });

  it('shows HTML and script in a body, a header and a reason as text', () => {
    const attack = '<img src=x onerror=alert(1)><script>alert(1)</script>';
    http.expectOne('/api/failures/7').flush({
      failure: { ...FAILURE, reason: attack, subject: attack },
      message: {
        headers: [{ name: attack, value: attack }],
        body: { ...BODY, text: attack },
      },
    });

    expect(page().querySelector('pre')!.textContent).toBe(attack);
    expect(page().querySelector('img, script')).toBeNull();
  });

  it('says how large binary content is, and that it is shown as hex', () => {
    answer({ size: 1234, format: 'binary', text: 'ff 00', isCut: false });

    expect(page().textContent).toContain('1,234 bytes');
    expect(page().textContent).toContain('hex');
    expect(page().querySelector('pre')!.textContent).toBe('ff 00');
  });

  it('says when a body was cut, and links to all of it', () => {
    answer({ ...BODY, size: 2_000_000, isCut: true });

    expect(page().textContent).toContain('only the first 1 MB');
    const download = page().querySelector('a[download]')!;
    expect(download.getAttribute('href')).toBe('/api/failures/7/body');
  });

  it('says nothing about cutting when it shows the whole body', () => {
    answer(BODY);

    expect(page().textContent).not.toContain('only the first');
  });

  it('says when the body is empty', () => {
    answer({ ...BODY, size: 0, text: '' });

    expect(page().textContent).toContain('The body is empty');
    expect(page().querySelector('pre')).toBeNull();
  });

  it('says when the message is no longer available, and shows no body', () => {
    http.expectOne('/api/failures/7').flush({
      failure: { ...FAILURE, subject: null, isMessageAvailable: false },
      message: null,
    });

    expect(page().textContent).toContain('Message no longer available');
    expect(page().textContent).toContain('billing');
    expect(page().textContent).not.toContain('The body is empty');
    expect(page().querySelector('pre, a[download]')).toBeNull();
  });

  it('says why it cannot show the failure', () => {
    http
      .expectOne('/api/failures/7')
      .flush({ detail: 'There is no such failure.' }, { status: 404, statusText: 'Not Found' });

    expect(page().textContent).toContain('There is no such failure.');
  });

  it('goes back to the list with the same filter', () => {
    expect(page().querySelector('a')!.getAttribute('href')).toBe('/?stream=ORDERS');
  });

  it('tells the page when the session has ended', () => {
    let ended = false;
    TestBed.inject(SessionEnded).subscribe(() => (ended = true));

    http.expectOne('/api/failures/7').flush(null, { status: 401, statusText: 'Unauthorized' });

    expect(ended).toBe(true);
  });
});
