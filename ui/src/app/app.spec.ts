import { provideHttpClient } from '@angular/common/http';
import { HttpTestingController, provideHttpClientTesting } from '@angular/common/http/testing';
import { ComponentFixture, TestBed } from '@angular/core/testing';
import { provideRouter, Router } from '@angular/router';
import { App } from './app';
import { routes } from './app.routes';

describe('App', () => {
  let fixture: ComponentFixture<App>;
  let http: HttpTestingController;

  beforeEach(() => {
    vi.useFakeTimers();
    TestBed.configureTestingModule({
      imports: [App],
      providers: [provideHttpClient(), provideHttpClientTesting(), provideRouter(routes)],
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

  it("shows that it is connected, and the server's version", () => {
    answer('connected', '2.15.4');

    expect(pageText()).toContain('Connected to NATS');
    expect(pageText()).toContain('2.15.4');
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

  it("shows that it is connected to PostgreSQL, and the server's version", () => {
    answerDatabase('connected', '19.0');

    expect(pageText()).toContain('Connected to PostgreSQL');
    expect(pageText()).toContain('19.0');
  });

  it('shows that PostgreSQL stopped while NATS is still connected, then that it came back', () => {
    answerDatabase('notAvailable');
    expect(pageText()).toContain("Redeliver's database isn't available");
    expect(pageText()).toContain('Connected to NATS');

    vi.advanceTimersByTime(3000);
    answerDatabase('connected', '19.0');
    expect(pageText()).toContain('Connected to PostgreSQL');
  });

  it('still shows PostgreSQL when NATS is not connected', () => {
    answer('notConnected');

    expect(pageText()).toContain('Not connected to NATS');
    expect(pageText()).toContain('Connected to PostgreSQL');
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

  it('shows failures only while someone is signed in, and asks to sign in when the session ends', async () => {
    await TestBed.inject(Router).navigateByUrl('/');
    http.expectOne('/api/session').flush(null, { status: 401, statusText: 'Unauthorized' });
    http.expectOne('/api/setup').flush({ needed: false });
    expect(pageText()).not.toContain('Failures');

    fixture.debugElement
      .query((element) => element.name === 'form')
      .triggerEventHandler('submit', new Event('submit'));
    http
      .expectOne({ method: 'POST', url: '/api/session' })
      .flush({ username: 'david', role: 'viewer' });
    expect(pageText()).toContain('Failures');

    vi.advanceTimersByTime(0);
    http.expectOne('/api/failures').flush(null, { status: 401, statusText: 'Unauthorized' });
    http.expectOne('/api/session').flush(null, { status: 401, statusText: 'Unauthorized' });
    http.expectOne('/api/setup').flush({ needed: false });
    expect(pageText()).not.toContain('Failures');
    expect(pageText()).toContain('Sign in');
  });
});
