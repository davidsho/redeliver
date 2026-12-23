import { provideHttpClient } from '@angular/common/http';
import { HttpTestingController, provideHttpClientTesting } from '@angular/common/http/testing';
import { ComponentFixture, TestBed } from '@angular/core/testing';
import { App } from './app';

describe('App', () => {
  let fixture: ComponentFixture<App>;
  let http: HttpTestingController;

  beforeEach(() => {
    vi.useFakeTimers();
    TestBed.configureTestingModule({
      imports: [App],
      providers: [provideHttpClient(), provideHttpClientTesting()],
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
    http.expectOne('/api/connection').flush({ state, serverVersion });
  }

  it('says it is checking until the first answer', () => {
    expect(pageText()).toContain('Checking the connection to NATS');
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

  it('says when Redeliver itself cannot be reached, and keeps trying', () => {
    http.expectOne('/api/connection').error(new ProgressEvent('error'));
    expect(pageText()).toContain("Can't reach Redeliver");

    vi.advanceTimersByTime(3000);
    answer('connected', '2.15.4');
    expect(pageText()).toContain('Connected to NATS');
  });
});
