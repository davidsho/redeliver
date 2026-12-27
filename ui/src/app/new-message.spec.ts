import { TestRequest } from '@angular/common/http/testing';
import { TestBed } from '@angular/core/testing';
import { Router } from '@angular/router';
import { SignedInPage } from '../testing/signed-in-page';
import { SignedInUser, User } from './signed-in-user';

const URL = '/api/new-message';
const DRAFT = {
  subject: '',
  headers: [],
  body: { size: 0, text: '' },
  allowedSubjects: ['orders.*', 'payments.>'],
};

const PUBLISHER: User = {
  username: 'david',
  role: 'publisher',
  mustChangePassword: false,
  usesSingleSignOn: false,
};

describe('NewMessage', () => {
  let page: SignedInPage;

  beforeEach(() => {
    vi.useFakeTimers();
  });

  afterEach(() => {
    page.close();
    vi.useRealTimers();
    vi.restoreAllMocks();
  });

  async function open(role: User['role'] = 'publisher'): Promise<void> {
    const letTimePass = (time: number) => vi.advanceTimersByTimeAsync(time);
    page = await SignedInPage.open('/new-message', letTimePass, { role });
  }

  async function write(draft: object = DRAFT): Promise<void> {
    await open();
    page.http.expectOne(`${URL}/draft`).flush(draft);
    await page.wait();
  }

  async function type(name: string, text: string): Promise<void> {
    page.type(name, text);
    await page.wait();
  }

  async function typeHeader(label: string, text: string): Promise<void> {
    const field = page.element.querySelector<HTMLInputElement>(`[aria-label="${label}"]`)!;
    field.value = text;
    field.dispatchEvent(new Event('input', { bubbles: true }));
    await page.wait();
  }

  async function review(subject: string): Promise<void> {
    await page.click('Review');
    page.http
      .expectOne(`/api/receivers?subject=${subject}`)
      .flush([{ stream: 'ORDERS', consumers: ['billing'] }]);
    await page.wait();
  }

  async function send(): Promise<TestRequest> {
    await page.click('Send now');
    return page.http.expectOne({ url: URL, method: 'POST' });
  }

  /** The page removes the form when the session ends, and creates it again after signing in. */
  async function signInAgainAs(username: string): Promise<void> {
    const { user } = TestBed.inject(SignedInUser);
    user.set(undefined);
    await page.wait();
    expect(page.field('edit-body')).toBeNull();
    user.set({ ...PUBLISHER, username });
    await page.wait();
    page.http.expectOne(`${URL}/draft`).flush(DRAFT);
    await page.wait();
  }

  async function writeUntilTheSessionEnds(): Promise<SignedInUser> {
    await write();
    await type('edit-body', 'a');
    const signedIn = TestBed.inject(SignedInUser);
    signedIn.user.set(undefined);
    await page.wait();
    return signedIn;
  }

  function leavePage(): 'asks' | 'leaves' {
    const event = new Event('beforeunload', { cancelable: true });
    window.dispatchEvent(event);
    return event.defaultPrevented ? 'asks' : 'leaves';
  }

  it('starts with an empty form that shows where the message can be sent', async () => {
    await write();

    expect(page.field('edit-subject').value).toBe('');
    expect(page.field('edit-body').value).toBe('');
    expect(page.element.querySelector('[aria-label="Name of header 1"]')).toBeNull();
    expect(page.text).toContain('Allowed subjects: orders.*, payments.>');
  });

  it('shows who would receive the message, and sends it as typed once confirmed', async () => {
    await write();
    await type('edit-subject', 'orders.missed');
    await page.click('Add header');
    await typeHeader('Name of header 1', 'Tag');
    await typeHeader('Value of header 1', ' é ');
    await type('edit-body', ' {"a": 1.0}\n');
    await review('orders.missed');

    expect(page.text).toContain('Send this message to orders.missed?');
    expect(page.text).toContain('billing');
    expect(page.text).not.toContain('original');
    page.http.expectNone(URL);

    const request = await send();
    expect(request.request.body).toEqual({
      subject: 'orders.missed',
      headers: [{ name: 'Tag', value: ' é ' }],
      body: ' {"a": 1.0}\n',
      withoutStream: false,
    });
    request.flush({ stream: 'ORDERS', sequence: 43, isRecorded: true });
    await page.wait();

    expect(page.text).toContain('Stored in ORDERS at sequence 43');
    expect(leavePage()).toBe('leaves');
  });

  it('starts with an empty form again for another message', async () => {
    await write();
    await type('edit-subject', 'orders.missed');
    await review('orders.missed');
    (await send()).flush({ stream: 'ORDERS', sequence: 43, isRecorded: true });
    await page.wait();
    await page.click('Write another');
    page.http.expectOne(`${URL}/draft`).flush(DRAFT);
    await page.wait();

    expect(page.field('edit-subject').value).toBe('');
    expect(page.text).not.toContain('Stored in');
  });

  it('keeps what was typed after a problem, and says why', async () => {
    await write();
    await type('edit-subject', 'orders.missed');
    await type('edit-body', 'a');
    await review('orders.missed');
    (await send()).flush(
      { detail: 'The message is too large.' },
      { status: 422, statusText: 'Refused' },
    );
    await page.wait();

    expect(page.text).toContain("The message wasn't confirmed");
    expect(page.text).toContain('The message is too large.');
    expect(page.field('edit-body').value).toBe('a');
  });

  it.each([
    ['a subject', () => type('edit-subject', 'orders.missed')],
    ['a header', () => page.click('Add header').then(() => typeHeader('Name of header 1', 'Tag'))],
    ['a body', () => type('edit-body', 'a')],
  ])('asks before %s that was typed is lost', async (_, change) => {
    const confirm = vi.spyOn(globalThis, 'confirm').mockReturnValue(false);
    await write();
    await change();

    for (const address of ['/', '/failures/7', '/audit']) {
      await TestBed.inject(Router).navigateByUrl(address);
      expect(page.address).toBe('/new-message');
    }
    expect(confirm).toHaveBeenCalledTimes(3);
    expect(leavePage()).toBe('asks');

    confirm.mockReturnValue(true);
    await TestBed.inject(Router).navigateByUrl('/audit');
    expect(page.address).toBe('/audit');
  });

  it('does not ask when nothing was typed', async () => {
    const confirm = vi.spyOn(globalThis, 'confirm').mockReturnValue(false);
    await write();
    expect(leavePage()).toBe('leaves');

    await TestBed.inject(Router).navigateByUrl('/');
    expect(page.address).toBe('/');
    expect(confirm).not.toHaveBeenCalled();
  });

  it('keeps what was typed when the session ends, for the same user only', async () => {
    const confirm = vi.spyOn(globalThis, 'confirm').mockReturnValue(false);
    await write();
    await type('edit-subject', 'orders.missed');
    await page.click('Add header');
    await typeHeader('Name of header 1', 'Tag');
    await type('edit-body', 'a');

    await signInAgainAs('david');
    expect(page.field('edit-subject').value).toBe('orders.missed');
    expect(page.element.querySelector('[aria-label="Name of header 1"]')).toHaveProperty(
      'value',
      'Tag',
    );
    expect(page.field('edit-body').value).toBe('a');
    expect(leavePage()).toBe('asks');
    expect(confirm).not.toHaveBeenCalled();

    await signInAgainAs('olivia');
    expect(page.field('edit-subject').value).toBe('');
    expect(page.field('edit-body').value).toBe('');
  });

  it('asks before a kept message is lost, until it is back in the form', async () => {
    const confirm = vi.spyOn(globalThis, 'confirm').mockReturnValue(false);
    const { user } = await writeUntilTheSessionEnds();

    expect(leavePage()).toBe('asks');
    await TestBed.inject(Router).navigateByUrl('/');
    expect(page.address).toBe('/new-message');
    expect(confirm).toHaveBeenCalledTimes(1);

    user.set(PUBLISHER);
    await page.wait();
    expect(leavePage()).toBe('asks');
    page.http.expectOne(`${URL}/draft`).error(new ProgressEvent('error'));
    await page.wait();
    expect(leavePage()).toBe('asks');

    await page.click('Try again');
    page.http.expectOne(`${URL}/draft`).flush(DRAFT);
    await page.wait();
    expect(page.field('edit-body').value).toBe('a');
  });

  it('forgets a kept message when someone else signs in', async () => {
    const { user } = await writeUntilTheSessionEnds();
    user.set({ ...PUBLISHER, username: 'olivia', role: 'viewer' });
    await page.wait();
    expect(leavePage()).toBe('leaves');

    user.set(PUBLISHER);
    await page.wait();
    page.http.expectOne(`${URL}/draft`).flush(DRAFT);
    await page.wait();
    expect(page.field('edit-body').value).toBe('');
  });

  it('does not bring back a message that the user chose to discard', async () => {
    vi.spyOn(globalThis, 'confirm').mockReturnValue(true);
    await write();
    await type('edit-body', 'a');
    await TestBed.inject(Router).navigateByUrl('/audit');
    await TestBed.inject(Router).navigateByUrl('/new-message');
    await page.wait();
    page.http.expectOne(`${URL}/draft`).flush(DRAFT);
    await page.wait();

    expect(page.field('edit-body').value).toBe('');
  });

  it('says that an administrator must set the allowed subjects', async () => {
    await write({ ...DRAFT, allowedSubjects: [] });

    expect(page.text).toContain('An administrator must first set ALLOWED_SUBJECTS');
    expect(page.has('Review')).toBe(false);
  });

  it('can try again when Redeliver did not answer', async () => {
    await open();
    page.http.expectOne(`${URL}/draft`).error(new ProgressEvent('error'));
    await page.wait();
    expect(page.text).toContain("A message can't be written now");

    await page.click('Try again');
    page.http.expectOne(`${URL}/draft`).flush(DRAFT);
    await page.wait();
    expect(page.has('Review')).toBe(true);
  });

  it.each(['viewer', 'operator'] as const)('is not for a %s', async (role) => {
    await open(role);

    expect(page.text).toContain('Only a Publisher or an Admin can send a new message.');
    page.http.expectNone(`${URL}/draft`);
  });
});
