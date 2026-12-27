import { TestBed } from '@angular/core/testing';
import { SignedInPage } from '../testing/signed-in-page';
import { SignedInUser } from './signed-in-user';

const URL = '/api/session/password';

describe('ChangePassword', () => {
  let page: SignedInPage;

  beforeEach(async () => {
    vi.useFakeTimers();
    page = await SignedInPage.open('/password', (time) => vi.advanceTimersByTimeAsync(time), {
      role: 'viewer',
    });
  });

  afterEach(() => {
    page.close();
    vi.useRealTimers();
  });

  async function submit(): Promise<void> {
    page.field('current-password').value = 'correct horse battery';
    page.field('new-password').value = 'another horse battery';
    page.element.querySelector('form')!.dispatchEvent(new Event('submit', { cancelable: true }));
    await page.wait();
  }

  it('has no form for someone who uses single sign-on', () => {
    const { user } = TestBed.inject(SignedInUser);
    user.set({ ...user()!, usesSingleSignOn: true });

    expect(page.element.querySelector('form')).toBeNull();
    expect(page.text).toContain('Change it at your company');
  });

  it('changes the password of any user, and then forgets what was typed', async () => {
    await submit();

    const request = page.http.expectOne({ url: URL, method: 'POST' });
    expect(request.request.body).toEqual({
      currentPassword: 'correct horse battery',
      newPassword: 'another horse battery',
    });
    request.flush(null);
    await page.wait();

    expect(page.text).toContain('Your password has been changed.');
    expect(page.field('current-password').value).toBe('');
  });

  it('says why a change was refused', async () => {
    await submit();
    page.http
      .expectOne(URL)
      .flush(
        { detail: 'The current password is wrong.' },
        { status: 403, statusText: 'Forbidden' },
      );
    await page.wait();

    expect(page.text).toContain('The current password is wrong.');
    expect(page.text).not.toContain('has been changed');
  });
});
