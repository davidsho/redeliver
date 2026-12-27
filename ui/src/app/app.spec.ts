import { provideHttpClient } from '@angular/common/http';
import { HttpTestingController, provideHttpClientTesting } from '@angular/common/http/testing';
import { ComponentFixture, TestBed } from '@angular/core/testing';
import { Router } from '@angular/router';
import { App } from './app';
import { simulateLayout } from '../testing/signed-in-page';
import { provideAppRouter } from './app.routes';

const SIGNED_OUT = { status: 401, statusText: 'Unauthorized' };

describe('App', () => {
  let fixture: ComponentFixture<App>;
  let http: HttpTestingController;

  beforeEach(() => {
    vi.useFakeTimers();
    simulateLayout();
    TestBed.configureTestingModule({
      imports: [App],
      providers: [provideHttpClient(), provideHttpClientTesting(), provideAppRouter()],
    });
    http = TestBed.inject(HttpTestingController);
    fixture = TestBed.createComponent(App);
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

  function answer(state: string, serverVersion: string | null = null): void {
    http.expectOne('/api/connection').flush({
      nats: { state, serverVersion },
      database: { state: 'connected', serverVersion: '19.0' },
    });
  }

  function answerDatabase(state: string, serverVersion: string | null = null): void {
    http.expectOne('/api/connection').flush({
      nats: { state: 'connected', serverVersion: '2.15.4' },
      database: { state, serverVersion },
    });
  }

  it('says it is checking until the first answer', () => {
    expect(pageText()).toContain('Checking the connections');
  });

  it("shows both servers' versions while there is nothing wrong", () => {
    answer('connected', '2.15.4');

    expect(pageText()).toContain('Connected to NATS 2.15.4 and PostgreSQL 19.0');
    expect(pageText()).not.toContain('Connection problem');
  });

  it('says when JetStream is not available', () => {
    answer('jetStreamNotAvailable', '2.15.4');

    expect(pageText()).toContain("JetStream isn't available");
    expect(pageText()).toContain('permission');
    expect(pageText()).toContain('log');
  });

  it('shows that NATS stopped, then that it came back, without a reload', () => {
    answer('connected', '2.15.4');

    vi.advanceTimersByTime(3000);
    answer('notConnected');
    expect(pageText()).toContain('Not connected to NATS');

    vi.advanceTimersByTime(3000);
    answer('connected', '2.15.4');
    expect(pageText()).toContain('Connected to NATS');
  });

  it('shows that PostgreSQL stopped while NATS is still connected, then that it came back', () => {
    answerDatabase('notAvailable');
    expect(pageText()).toContain('Connection problem');
    expect(pageText()).toContain("Redeliver's database isn't available");
    expect(pageText()).not.toContain('Not connected to NATS');

    vi.advanceTimersByTime(3000);
    answerDatabase('connected', '19.0');
    expect(pageText()).toContain('and PostgreSQL 19.0');
    expect(pageText()).not.toContain("isn't available");
  });

  it('explains both problems when neither server is connected', () => {
    http.expectOne('/api/connection').flush({
      nats: { state: 'notConnected', serverVersion: null },
      database: { state: 'notAvailable', serverVersion: null },
    });

    expect(pageText()).toContain('Not connected to NATS');
    expect(pageText()).toContain("Redeliver's database isn't available");
  });

  it('says which version is needed when PostgreSQL is too old', () => {
    answerDatabase('tooOld', '15.20');

    expect(pageText()).toContain('PostgreSQL 15.20 is too old');
    expect(pageText()).toContain('16 or later');
  });

  it('says why it cannot use a database prepared by a newer version', () => {
    answerDatabase('preparedByNewerRedeliver', '19.0');

    expect(pageText()).toContain('newer version of Redeliver');
    expect(pageText()).toContain("hasn't changed it");
  });

  it('says when it is preparing the database, and where to look if that does not end', () => {
    answerDatabase('preparing', '19.0');

    expect(pageText()).toContain('Preparing the database');
    expect(pageText()).toContain('log');
  });

  it('says when Redeliver itself cannot be reached, and keeps trying', () => {
    http.expectOne('/api/connection').error(new ProgressEvent('error'));
    expect(pageText()).toContain("Can't reach Redeliver");

    vi.advanceTimersByTime(3000);
    answer('connected', '2.15.4');
    expect(pageText()).toContain('Connected to NATS');
  });

  it('shows a link to someone who was signed out as soon as they sign in, until the session ends', async () => {
    const link = '/failures/7?stream=ORDERS&status=any';
    await TestBed.inject(Router).navigateByUrl(link);
    askToSignIn();
    expect(pageText()).not.toContain('Failures');

    submit();
    http
      .expectOne({ method: 'POST', url: '/api/session' })
      .flush({ username: 'david', role: 'viewer' });
    expect(pageText()).toContain('Failures');
    expect(pageText()).toContain('david (viewer)');

    await load();
    const list = http.expectOne((sent) => sent.url === '/api/failures');
    expect(list.request.params.get('stream')).toBe('ORDERS');
    expect(list.request.params.get('status')).toBe('any');
    http.expectOne('/api/failures/7');
    list.flush(null, SIGNED_OUT);
    askToSignIn();
    expect(pageText()).not.toContain('Failures');
    expect(pageText()).toContain('Sign in');
    expect(TestBed.inject(Router).url).toBe(link);
  });

  it.each([
    ['viewer', false, false],
    ['operator', false, false],
    ['publisher', true, false],
    ['admin', true, true],
  ])('links to what a %s may do', async (role, canSend, isAdmin) => {
    await TestBed.inject(Router).navigateByUrl('/');
    http.expectOne('/api/session').flush({ username: 'david', role });

    pageText();
    const links = [...(fixture.nativeElement as HTMLElement).querySelectorAll('header a')].map(
      (link) => link.getAttribute('href'),
    );
    expect(links).toContain('/password');
    expect(links.includes('/new-message')).toBe(canSend);
    expect(links.includes('/users')).toBe(isAdmin);
    expect(links.includes('/audit')).toBe(isAdmin);
  });

  it('signs out from the header', async () => {
    await TestBed.inject(Router).navigateByUrl('/');
    http.expectOne('/api/session').flush({ username: 'david', role: 'viewer' });
    expect(pageText()).toContain('Sign out');

    submit();
    http.expectOne({ method: 'DELETE', url: '/api/session' }).flush(null);
    http.expectOne('/api/setup').flush({ needed: false, offersSingleSignOn: false });

    expect(pageText()).toContain('Sign in');
    expect(pageText()).not.toContain('david');
  });

  it('offers to change the password only to those who have one', async () => {
    await TestBed.inject(Router).navigateByUrl('/');
    const user = { username: 'david', role: 'viewer', usesSingleSignOn: true };
    http.expectOne('/api/session').flush(user);

    expect(pageText()).toContain('Sign out');
    expect(pageText()).not.toContain('Change password');
  });

  it('treats a session that had ended already as signed out', async () => {
    await TestBed.inject(Router).navigateByUrl('/');
    http.expectOne('/api/session').flush({ username: 'david', role: 'viewer' });
    pageText();

    submit();
    http.expectOne({ method: 'DELETE', url: '/api/session' }).flush(null, SIGNED_OUT);
    http.expectOne('/api/setup').flush({ needed: false, offersSingleSignOn: false });

    expect(pageText()).toContain('Sign in');
  });

  function askToSignIn(): void {
    http.expectOne('/api/session').flush(null, SIGNED_OUT);
    http.expectOne('/api/setup').flush({ needed: false, offersSingleSignOn: false });
  }

  function submit(): void {
    pageText();
    (fixture.nativeElement as HTMLElement)
      .querySelector('form')!
      .dispatchEvent(new Event('submit', { cancelable: true }));
  }

  async function load(): Promise<void> {
    fixture.detectChanges();
    await vi.advanceTimersByTimeAsync(1);
  }
});
