import { provideHttpClient } from '@angular/common/http';
import {
  HttpTestingController,
  provideHttpClientTesting,
  TestRequest,
} from '@angular/common/http/testing';
import { ComponentFixture, TestBed } from '@angular/core/testing';
import { FailureList } from './failures';

const FAILURE = {
  id: 7,
  kind: 'terminated',
  stream: 'ORDERS',
  consumer: 'billing',
  sequence: 42,
  deliveries: 3,
  reason: 'no such customer',
  announcedAt: '2026-12-24T08:00:00Z',
  subject: 'ORDERS.created',
  isMessageAvailable: true,
};

describe('FailureList', () => {
  let fixture: ComponentFixture<FailureList>;
  let http: HttpTestingController;

  beforeEach(() => {
    vi.useFakeTimers();
    TestBed.configureTestingModule({
      imports: [FailureList],
      providers: [provideHttpClient(), provideHttpClientTesting()],
    });
    http = TestBed.inject(HttpTestingController);
    fixture = TestBed.createComponent(FailureList);
    fixture.detectChanges();
    vi.advanceTimersByTime(0);
  });

  afterEach(() => {
    fixture.destroy();
    vi.useRealTimers();
  });

  function pageText(): string {
    fixture.detectChanges();
    return (fixture.nativeElement as HTMLElement).textContent ?? '';
  }

  function request(): TestRequest {
    return http.expectOne((sent) => sent.url === '/api/failures');
  }

  function answer(
    failures: object[],
    { state = 'running', stream = null as string | null, hasOlder = false } = {},
  ): void {
    request().flush({ capture: { state, stream }, failures, hasOlder });
  }

  function click(label: string): void {
    fixture.detectChanges();
    const buttons = (fixture.nativeElement as HTMLElement).querySelectorAll('button');
    [...buttons].find((button) => button.textContent?.trim() === label)!.click();
    vi.advanceTimersByTime(0);
  }

  it('shows what failed, where and why', () => {
    answer([FAILURE]);

    const text = pageText();
    for (const shown of ['ORDERS', 'billing', '42', '3', 'ORDERS.created', 'no such customer']) {
      expect(text).toContain(shown);
    }
    expect(text).toContain('2026');
  });

  it('says when a message reached the delivery limit', () => {
    answer([{ ...FAILURE, kind: 'deliveryLimit', reason: null }]);

    expect(pageText()).toContain('Reached the delivery limit');
  });

  it('says when a message is no longer available', () => {
    answer([{ ...FAILURE, subject: null, isMessageAvailable: false }]);

    expect(pageText()).toContain('Message no longer available');
  });

  it('says when there are no failures', () => {
    answer([]);

    expect(pageText()).toContain('No failures');
  });

  it('names the stream that keeps it from capturing, and still shows the failures it has', () => {
    answer([FAILURE], { state: 'blockedByStream', stream: 'AUDIT' });

    expect(pageText()).toContain('AUDIT');
    expect(pageText()).toContain("aren't being captured");
    expect(pageText()).toContain('billing');
  });

  it('says when capture is not running, and where to look', () => {
    answer([], { state: 'notRunning' });

    expect(pageText()).toContain("aren't being captured at the moment");
    expect(pageText()).toContain('log');
  });

  it('shows new failures without a reload, and marks those requests as automatic', () => {
    const first = request();
    expect(first.request.headers.has('Redeliver-Automatic')).toBe(false);
    first.flush({ capture: { state: 'running', stream: null }, failures: [], hasOlder: false });

    vi.advanceTimersByTime(3000);
    const second = request();
    expect(second.request.headers.has('Redeliver-Automatic')).toBe(true);
    second.flush({
      capture: { state: 'running', stream: null },
      failures: [FAILURE],
      hasOlder: false,
    });

    expect(pageText()).toContain('billing');
  });

  it('goes to older failures and back to the newest', () => {
    answer([FAILURE], { hasOlder: true });
    click('Older');
    const older = request();
    expect(older.request.params.get('before')).toBe('7');
    older.flush({
      capture: { state: 'running', stream: null },
      failures: [{ ...FAILURE, id: 6, consumer: 'shipping' }],
      hasOlder: false,
    });
    expect(pageText()).toContain('shipping');

    click('Newest');
    expect(request().request.params.has('before')).toBe(false);
  });

  it('keeps the list when a refresh fails, says it is out of date, and recovers', () => {
    answer([FAILURE]);
    vi.advanceTimersByTime(3000);
    request().flush(
      { detail: "Redeliver can't use its database at the moment." },
      { status: 503, statusText: 'Service Unavailable' },
    );
    expect(pageText()).toContain("isn't up to date");
    expect(pageText()).toContain("can't use its database");
    expect(pageText()).toContain('billing');

    vi.advanceTimersByTime(3000);
    answer([FAILURE]);
    expect(pageText()).not.toContain("isn't up to date");
  });

  it('tells the page when the session has ended', () => {
    let ended = false;
    fixture.componentInstance.sessionEnded.subscribe(() => (ended = true));

    request().flush(null, { status: 401, statusText: 'Unauthorized' });

    expect(ended).toBe(true);
  });
});
