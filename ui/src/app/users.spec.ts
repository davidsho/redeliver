import { TestRequest } from '@angular/common/http/testing';
import { TestBed } from '@angular/core/testing';
import { Title } from '@angular/platform-browser';
import { SignedInPage } from '../testing/signed-in-page';
import { SessionEnded } from './session-ended';
import { User } from './signed-in-user';

const DAVID = {
  id: 'd',
  username: 'david',
  role: 'admin',
  isDisabled: false,
  mustChangePassword: false,
  usesSingleSignOn: false,
};
const OLIVIA = { ...DAVID, id: 'o', username: 'olivia', role: 'operator' };

describe('Users', () => {
  let page: SignedInPage;
  let isSingleSignOnOn: boolean;

  beforeEach(() => {
    vi.useFakeTimers();
  });

  afterEach(() => {
    page.close();
    vi.useRealTimers();
  });

  async function open(
    role: User['role'] = 'admin',
    { offersSingleSignOn = false } = {},
  ): Promise<void> {
    page = await SignedInPage.open('/users', (time) => vi.advanceTimersByTimeAsync(time), { role });
    isSingleSignOnOn = offersSingleSignOn;
  }

  async function answerUsers(...users: object[]): Promise<void> {
    page.http
      .expectOne('/api/setup')
      .flush({ needed: false, offersSingleSignOn: isSingleSignOnOn });
    page.http.expectOne({ url: '/api/users', method: 'GET' }).flush(users);
    await page.wait();
  }

  async function submit(control: string): Promise<void> {
    page
      .field(control)
      .closest('form')!
      .dispatchEvent(new Event('submit', { cancelable: true }));
    await page.wait();
  }

  function sent(path: string): TestRequest {
    return page.http.expectOne({ url: `/api/users${path}`, method: 'POST' });
  }

  async function accept(request: TestRequest): Promise<void> {
    request.flush(null);
    await page.wait();
  }

  function roleOf(username: string): HTMLSelectElement {
    return page.element.querySelector(`[aria-label="Role of ${username}"]`)!;
  }

  async function chooseRole(username: string, role: string): Promise<void> {
    roleOf(username).value = role;
    roleOf(username).dispatchEvent(new Event('change'));
    await page.wait();
  }

  it('shows who uses single sign-on, and offers only to disable them', async () => {
    await open();
    await answerUsers(DAVID, { ...OLIVIA, usesSingleSignOn: true });

    const [david, olivia] = [...page.element.querySelectorAll('tbody tr')];
    expect(david.textContent).not.toContain('Single sign-on');
    expect(olivia.textContent).toContain('Single sign-on');
    expect(olivia.textContent).toContain('Operator');
    expect(roleOf('olivia')).toBeNull();
    const buttons = [...olivia.querySelectorAll<HTMLElement>('button')].filter(
      (button) => !button.hidden,
    );
    expect(buttons.map((button) => button.textContent.trim())).toEqual(['Disable']);
  });

  it('lists the users with their roles and what is special about them', async () => {
    await open();
    await answerUsers(
      DAVID,
      { ...OLIVIA, mustChangePassword: true },
      { ...OLIVIA, id: 'x', username: 'xavier', isDisabled: true },
    );

    const rows = [...page.element.querySelectorAll('tbody tr')].map((row) => row.textContent);
    expect(rows[0]).toContain('david (you)');
    expect(rows[0]).toContain('Active');
    expect(rows[1]).toContain('Has a temporary password');
    expect(rows[2]).toContain('Disabled');
    expect(roleOf('olivia').value).toBe('operator');
    expect(TestBed.inject(Title).getTitle()).toBe('Users | Redeliver');
  });

  it.each(['viewer', 'operator', 'publisher'] as const)(
    'offers a %s nothing, and asks for nothing',
    async (role) => {
      await open(role);

      expect(page.text).toContain('Only an Admin can manage users');
      expect(page.element.querySelector('form')).toBeNull();
      page.http.expectNone('/api/users');
    },
  );

  it('adds a user with a role and a temporary password', async () => {
    await open();
    await answerUsers(DAVID);
    page.field('new-username').value = 'olivia';
    page.element.querySelector<HTMLSelectElement>('#new-role')!.value = 'operator';
    page.field('temporary-password').value = 'temporary horse battery';
    await submit('new-username');

    const request = sent('');
    expect(request.request.body).toEqual({
      username: 'olivia',
      role: 'operator',
      password: 'temporary horse battery',
    });
    await accept(request);
    await answerUsers(DAVID, OLIVIA);

    expect(page.text).toContain('Added olivia.');
    expect(page.field('temporary-password').value).toBe('');
    expect(roleOf('olivia')).not.toBeNull();
  });

  it('says why a user was refused, and keeps what was typed', async () => {
    await open();
    await answerUsers(DAVID);
    page.field('new-username').value = 'David';
    await submit('new-username');

    sent('').flush(
      { detail: 'There is already a user with this name.' },
      { status: 409, statusText: 'Conflict' },
    );
    await page.wait();
    await answerUsers(DAVID);

    expect(page.text).toContain('There is already a user with this name.');
    expect(page.field('new-username').value).toBe('David');
  });

  it('changes a role only when it is saved', async () => {
    await open();
    await answerUsers(DAVID, OLIVIA);
    expect(page.has('Save role')).toBe(false);

    await chooseRole('olivia', 'viewer');
    page.http.expectNone('/api/users/o/role');
    expect(page.has('Save role')).toBe(true);
    roleOf('olivia')
      .closest('form')!
      .dispatchEvent(new Event('submit', { cancelable: true }));
    const request = sent('/o/role');
    expect(request.request.body).toEqual({ role: 'viewer' });
    await accept(request);
    await answerUsers(DAVID, { ...OLIVIA, role: 'viewer' });

    expect(page.has('Save role')).toBe(false);
    expect(document.activeElement).toBe(roleOf('olivia'));
  });

  it('warns before it takes the Admin role from someone with a password, while single sign-on is on', async () => {
    const admin = { ...OLIVIA, role: 'admin' };
    const warning = 'This signs olivia out at once';
    await open('admin', { offersSingleSignOn: true });
    await answerUsers(DAVID, admin, { ...OLIVIA, id: 'v', username: 'victor', role: 'viewer' });
    expect(page.text).not.toContain(warning);

    await chooseRole('olivia', 'viewer');
    expect(page.text).toContain(warning);
    await chooseRole('olivia', 'admin');
    expect(page.text).not.toContain(warning);
    await chooseRole('victor', 'operator');
    expect(page.text).not.toContain('This signs victor out');
  });

  it('does not warn about an Admin who is disabled and so has no access to lose', async () => {
    await open('admin', { offersSingleSignOn: true });
    await answerUsers(DAVID, { ...OLIVIA, role: 'admin', isDisabled: true });

    await chooseRole('olivia', 'viewer');

    expect(page.has('Save role')).toBe(true);
    expect(page.text).not.toContain('This signs olivia out');
  });

  it('learns that single sign-on was turned on when someone comes back to the page', async () => {
    const admin = { ...OLIVIA, role: 'admin' };
    await open();
    await answerUsers(DAVID, admin);
    await chooseRole('olivia', 'viewer');
    expect(page.text).not.toContain('This signs olivia out');

    isSingleSignOnOn = true;
    window.dispatchEvent(new Event('focus'));
    await answerUsers(DAVID, admin);

    expect(page.text).toContain('This signs olivia out');
  });

  it('forgets a chosen role once the role has changed, but not one that is still to be saved', async () => {
    const admin = { ...OLIVIA, role: 'admin' };
    const victor = { ...OLIVIA, id: 'v', username: 'victor' };
    await open('admin', { offersSingleSignOn: true });
    await answerUsers(DAVID, admin, victor);
    await chooseRole('victor', 'viewer');
    await chooseRole('olivia', 'viewer');
    roleOf('olivia')
      .closest('form')!
      .dispatchEvent(new Event('submit', { cancelable: true }));
    await accept(sent('/o/role'));
    await answerUsers(DAVID, { ...OLIVIA, role: 'viewer' }, victor);

    // Another Admin has changed it back.
    window.dispatchEvent(new Event('focus'));
    await answerUsers(DAVID, admin, victor);

    expect(roleOf('olivia').value).toBe('admin');
    expect(page.text).not.toContain('This signs olivia out');
    const offering = [...page.element.querySelectorAll('tbody tr')].filter((row) =>
      row.textContent.includes('Save role'),
    );
    expect(offering.map((row) => row.querySelector('th')!.textContent.trim())).toEqual(['victor']);
  });

  it('shows no list without knowing whether single sign-on is on, and asks again', async () => {
    await open('admin', { offersSingleSignOn: true });
    page.http.expectOne({ url: '/api/users', method: 'GET' }).flush([DAVID]);
    page.http.expectOne('/api/setup').flush(null, { status: 503, statusText: 'Unavailable' });
    await page.wait();
    expect(page.element.querySelector('table')).toBeNull();
    expect(page.text).toContain("Redeliver didn't answer as expected.");

    window.dispatchEvent(new Event('focus'));
    await answerUsers(DAVID);

    expect(page.element.querySelector('table')).not.toBeNull();
    expect(page.text).toContain('You can add only Admins');
    expect(page.text).not.toContain("Redeliver didn't answer as expected.");
  });

  it('does not warn about a role while single sign-on is off', async () => {
    await open();
    await answerUsers(DAVID, { ...OLIVIA, role: 'admin' });

    await chooseRole('olivia', 'viewer');

    expect(page.has('Save role')).toBe(true);
    expect(page.text).not.toContain('This signs olivia out');
  });

  it('offers only to add Admins while single sign-on is on, and says why', async () => {
    await open('admin', { offersSingleSignOn: true });
    await answerUsers(DAVID);

    const roles = [...page.element.querySelectorAll('#new-role option')].map((each) =>
      each.textContent.trim(),
    );
    expect(roles).toEqual(['Admin']);
    expect(page.text).toContain('You can add only Admins, because');
  });

  it('offers to add every role while single sign-on is off', async () => {
    await open();
    await answerUsers(DAVID);

    expect(page.element.querySelectorAll('#new-role option')).toHaveLength(4);
    expect(page.text).not.toContain('You can add only Admins');
  });

  it.each([
    [true, 'olivia', "Can't sign in while single sign-on is on"],
    [false, 'sara', "Can't sign in while single sign-on is off"],
  ])('shows who has no way in while single sign-on is on: %s', async (isOn, username, reason) => {
    await open('admin', { offersSingleSignOn: isOn });
    await answerUsers(DAVID, OLIVIA, {
      ...OLIVIA,
      id: 's',
      username: 'sara',
      usesSingleSignOn: true,
    });

    const lockedOut = [...page.element.querySelectorAll('tbody tr')].filter((row) =>
      row.textContent.includes(reason),
    );
    expect(lockedOut.map((row) => row.querySelector('th')!.textContent)).toEqual([
      expect.stringContaining(username),
    ]);
  });

  it('resets a password', async () => {
    await open();
    await answerUsers(DAVID, OLIVIA);
    await page.click('Reset the password of olivia');
    page.field('reset-password').value = 'temporary horse battery';
    await submit('reset-password');

    const request = sent('/o/password');
    expect(request.request.body).toEqual({ password: 'temporary horse battery' });
    await accept(request);
    await answerUsers(DAVID, { ...OLIVIA, mustChangePassword: true });

    expect(page.text).toContain('Reset the password of olivia.');
    expect(page.field('reset-password')).toBeNull();
    expect(document.activeElement).toBe(page.control('Reset the password of olivia'));
  });

  it('disables a user and enables them again, and sends a second click only once', async () => {
    await open();
    await answerUsers(DAVID, OLIVIA);

    await page.click('Disable olivia');
    await page.click('Disable olivia');
    await accept(sent('/o/disable'));
    await answerUsers(DAVID, { ...OLIVIA, isDisabled: true });
    expect(page.text).toContain('Disabled olivia.');

    await page.click('Enable olivia');
    await accept(sent('/o/enable'));
    await answerUsers(DAVID, OLIVIA);
    expect(page.text).toContain('Enabled olivia.');
  });

  it('asks again who is signed in when the role no longer allows this', async () => {
    await open();
    await answerUsers(DAVID, OLIVIA);
    const asked = vi.fn();
    TestBed.inject(SessionEnded).subscribe(asked);

    await page.click('Disable olivia');
    sent('/o/disable').flush(null, { status: 403, statusText: 'Forbidden' });
    await page.wait();

    expect(asked).toHaveBeenCalled();
    expect(page.text).toContain("Your role doesn't allow this any more.");
  });
});
