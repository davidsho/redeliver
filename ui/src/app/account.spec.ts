import { provideHttpClient } from '@angular/common/http';
import { HttpTestingController, provideHttpClientTesting } from '@angular/common/http/testing';
import { ComponentFixture, TestBed } from '@angular/core/testing';
import { AccountPanel } from './account';
import { SessionEnded } from './session-ended';
import { SignedInUser } from './signed-in-user';
import { UnsentMessage } from './unsent-message';

const SIGNED_OUT = { status: 401, statusText: 'Unauthorized' };
const DAVID = { username: 'david', role: 'admin' };

describe('AccountPanel', () => {
  let fixture: ComponentFixture<AccountPanel>;
  let http: HttpTestingController;

  beforeEach(() => {
    history.replaceState(null, '', '/');
    vi.useFakeTimers();
    TestBed.configureTestingModule({
      imports: [AccountPanel],
      providers: [provideHttpClient(), provideHttpClientTesting()],
    });
    http = TestBed.inject(HttpTestingController);
    open('/');
  });

  afterEach(() => {
    fixture.destroy();
    vi.useRealTimers();
    vi.restoreAllMocks();
  });

  function open(address: string): void {
    history.replaceState(null, '', address);
    fixture = TestBed.createComponent(AccountPanel);
    fixture.detectChanges();
  }

  /** Opens the page again, as the browser does when it comes back from single sign-on. */
  function comeBackTo(address: string): void {
    http.expectOne('/api/session');
    fixture.destroy();
    open(address);
  }

  function singleSignOn(): HTMLAnchorElement | undefined {
    return [...page().querySelectorAll('a')].find(
      ({ textContent }) => textContent.trim() === 'Single sign-on',
    );
  }

  function page(): HTMLElement {
    fixture.detectChanges();
    return fixture.nativeElement as HTMLElement;
  }

  function startSignedOut(setupNeeded: boolean, offersSingleSignOn = false): void {
    http.expectOne('/api/session').flush(null, SIGNED_OUT);
    http.expectOne('/api/setup').flush({ needed: setupNeeded, offersSingleSignOn });
  }

  function submit(values: Record<string, string> = {}): void {
    for (const [id, value] of Object.entries(values)) {
      page().querySelector<HTMLInputElement>(`#${id}`)!.value = value;
    }
    page()
      .querySelector('form')!
      .dispatchEvent(new Event('submit', { cancelable: true }));
  }

  function refuse(url: string, status: number, detail: string): void {
    http.expectOne({ url, method: 'POST' }).flush({ detail }, { status, statusText: 'Refused' });
  }

  it('knows who is signed in, and then asks for nothing', () => {
    http.expectOne('/api/session').flush(DAVID);

    expect(page().querySelector('form')).toBeNull();
    expect(fixture.componentInstance.user()).toEqual(DAVID);
    expect(TestBed.inject(SignedInUser).user()).toEqual(DAVID);
  });

  it('creates the first Admin and signs them in', () => {
    startSignedOut(true);
    expect(page().textContent).toContain('Create the first Admin');

    submit({ code: 'ABC', username: 'david', password: 'correct horse battery' });
    const setup = http.expectOne({ url: '/api/setup', method: 'POST' });
    expect(setup.request.body).toEqual({
      code: 'ABC',
      username: 'david',
      password: 'correct horse battery',
    });
    setup.flush(null);
    http.expectOne({ url: '/api/session', method: 'POST' }).flush(DAVID);

    expect(fixture.componentInstance.user()).toEqual(DAVID);
  });

  it('says why the setup was refused, and keeps what was typed', () => {
    startSignedOut(true);

    submit({ code: 'ABC', username: 'david', password: 'correct horse battery' });
    refuse('/api/setup', 403, "That isn't the current setup code.");

    expect(page().textContent).toContain("That isn't the current setup code.");
    expect(page().querySelector<HTMLInputElement>('#username')!.value).toBe('david');
  });

  it('asks to sign in instead when someone else created the Admin first', () => {
    startSignedOut(true);

    submit({ code: 'ABC', username: 'david', password: 'correct horse battery' });
    refuse('/api/setup', 409, 'Redeliver already has an Admin.');
    startSignedOut(false);

    expect(page().querySelector('h2')!.textContent).toContain('Sign in');
    expect(page().textContent).toContain('already has an Admin');
  });

  it('signs in', () => {
    startSignedOut(false);

    submit({ username: 'david', password: 'correct horse battery' });
    http.expectOne({ url: '/api/session', method: 'POST' }).flush(DAVID);
    expect(fixture.componentInstance.user()).toEqual(DAVID);
  });

  it('asks before signing out loses a message that was not sent', () => {
    const confirm = vi.spyOn(globalThis, 'confirm').mockReturnValue(false);
    http.expectOne('/api/session').flush(DAVID);
    TestBed.inject(UnsentMessage).state.set('changed');

    fixture.componentInstance.signOut(new Event('submit'));
    http.expectNone('/api/session');
    expect(fixture.componentInstance.user()).toEqual(DAVID);

    confirm.mockReturnValue(true);
    fixture.componentInstance.signOut(new Event('submit'));
    http.expectOne({ url: '/api/session', method: 'DELETE' }).flush(null);
    http.expectOne('/api/setup').flush({ needed: false, offersSingleSignOn: false });
    expect(fixture.componentInstance.user()).toBeUndefined();
  });

  it('says on the sign-in form that a message is kept, and keeps it if signing out fails', () => {
    vi.spyOn(globalThis, 'confirm').mockReturnValue(true);
    const unsent = TestBed.inject(UnsentMessage);
    http.expectOne('/api/session').flush(DAVID);
    page();
    unsent.newMessage.set({ username: 'david', subject: 'a', headers: [], body: '' });

    fixture.componentInstance.signOut(new Event('submit'));
    http.expectOne({ url: '/api/session', method: 'DELETE' }).error(new ProgressEvent('error'));
    expect(unsent.newMessage()).toBeDefined();

    TestBed.inject(SessionEnded).next();
    startSignedOut(false);
    expect(page().textContent).toContain('The message that david was writing is kept');
  });

  it('forgets a message once its writer has signed out', () => {
    vi.spyOn(globalThis, 'confirm').mockReturnValue(true);
    const unsent = TestBed.inject(UnsentMessage);
    http.expectOne('/api/session').flush(DAVID);
    page();
    unsent.newMessage.set({ username: 'david', subject: 'a', headers: [], body: '' });

    fixture.componentInstance.signOut(new Event('submit'));
    http.expectOne({ url: '/api/session', method: 'DELETE' }).flush(null);
    http.expectOne('/api/setup').flush({ needed: false, offersSingleSignOn: false });

    expect(page().textContent).not.toContain('is kept');
    expect(unsent.newMessage()).toBeUndefined();
  });

  it('makes a user change a temporary password before showing anything else', () => {
    const temporary = { ...DAVID, mustChangePassword: true };
    startSignedOut(false);
    submit({ username: 'david', password: 'temporary horse battery' });
    http.expectOne({ url: '/api/session', method: 'POST' }).flush(temporary);

    expect(page().textContent).toContain('Choose your own password');
    expect(page().textContent).toContain('Sign out');
    expect(fixture.componentInstance.user()).toBeUndefined();

    submit({
      'current-password': 'temporary horse battery',
      'new-password': 'correct horse battery',
    });
    http.expectOne({ url: '/api/session/password', method: 'POST' }).flush(null);
    http.expectOne('/api/session').flush(DAVID);

    expect(page().querySelector('form')).toBeNull();
    expect(fixture.componentInstance.user()).toEqual(DAVID);
  });

  it('hides everything at once when someone signs out, whatever the server answers next', () => {
    http.expectOne('/api/session').flush(DAVID);

    fixture.componentInstance.signOut(new Event('submit', { cancelable: true }));
    http.expectOne({ url: '/api/session', method: 'DELETE' }).flush(null);

    expect(fixture.componentInstance.user()).toBeUndefined();
    http.expectOne('/api/setup');
  });

  it('offers single sign-on only if Redeliver does', () => {
    startSignedOut(false);
    expect(singleSignOn()).toBeUndefined();
  });

  it('brings people back from single sign-on to the address they opened', () => {
    history.replaceState(null, '', '/failures/7?subject=orders.%3E&show=message');
    startSignedOut(false, true);

    const address = new URL(singleSignOn()!.href);
    expect(address.pathname).toBe('/api/single-sign-on');
    expect(address.searchParams.get('returnTo')).toBe(
      '/failures/7?subject=orders.%3E&show=message',
    );
  });

  it('says why single sign-on failed, until the next try, and takes it out of the address', () => {
    comeBackTo('/failures?stream=ORDERS#sign-in-problem=NoRole');
    startSignedOut(false, true);

    expect(page().textContent).toContain('Ask your administrator');
    expect(location.pathname + location.search + location.hash).toBe('/failures?stream=ORDERS');

    submit({ username: 'david', password: 'wrong' });
    expect(page().textContent).not.toContain('Ask your administrator');
  });

  it.each(['constructor', 'Unknown', 'NoRole%20please'])(
    'says nothing for a problem it does not know: %s',
    (name) => {
      comeBackTo(`/#sign-in-problem=${name}`);
      startSignedOut(false, true);

      expect(page().querySelector('.problem')!.textContent).toBe('');
    },
  );

  it('does not bother someone who is signed in with an old problem', () => {
    comeBackTo('/#sign-in-problem=AnswerRefused');
    http.expectOne('/api/session').flush(DAVID);

    expect(page().textContent.trim()).toBe('');
  });

  it('warns that single sign-on loses a message that was not sent', () => {
    const unsent = TestBed.inject(UnsentMessage);
    http.expectOne('/api/session').flush(DAVID);
    page();
    unsent.newMessage.set({ username: 'david', subject: 'a', headers: [], body: '' });

    TestBed.inject(SessionEnded).next();
    startSignedOut(false, true);

    expect(page().textContent).toContain('loses the message');
  });

  it('says why a sign-in was refused, until the next try', () => {
    startSignedOut(false);

    submit({ username: 'david', password: 'wrong' });
    refuse('/api/session', 401, 'The username or password is wrong.');
    expect(page().textContent).toContain('The username or password is wrong.');

    submit({ password: 'correct horse battery' });
    expect(page().textContent).not.toContain('The username or password is wrong.');
  });

  it('says so when Redeliver does not answer a sign-in', () => {
    startSignedOut(false);

    submit({ username: 'david', password: 'correct horse battery' });
    http.expectOne({ url: '/api/session', method: 'POST' }).error(new ProgressEvent('error'));

    expect(page().textContent).toContain('Try again');
    expect(page().querySelector('button')!.disabled).toBe(false);
  });

  it('keeps trying while the database is not available', () => {
    http.expectOne('/api/session').flush(null, SIGNED_OUT);
    http
      .expectOne('/api/setup')
      .flush({ detail: 'No database' }, { status: 503, statusText: 'Service Unavailable' });
    expect(page().querySelector('form')).toBeNull();

    vi.advanceTimersByTime(3000);
    startSignedOut(false);

    expect(page().textContent).toContain('Sign in');
  });
});
