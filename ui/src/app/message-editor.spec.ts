import { TestRequest } from '@angular/common/http/testing';
import { TestBed } from '@angular/core/testing';
import { Router } from '@angular/router';
import { FAILURE, SignedInPage, STORED } from '../testing/signed-in-page';
import { User } from './signed-in-user';

const CONTENT = { headers: [], body: { size: 5, format: 'text', text: 'hello', isCut: false } };
const DRAFT = {
  subject: 'orders.eu.paid',
  headers: [
    { name: 'Tag', value: 'one' },
    { name: 'Original-Nats-Msg-Id', value: '7' },
  ],
  body: { size: 10, text: '{"a": 1.0}' },
  allowedSubjects: ['orders.*.*', 'payments.>'],
};
const RECEIVERS = [{ stream: 'ORDERS', consumers: ['billing'] }];
const FAILURE_URL = '/api/failures/7';
const MESSAGE_URL = '/api/streams/ORDERS/messages/42';

describe('MessageEditor', () => {
  let page: SignedInPage;

  beforeEach(() => {
    vi.useFakeTimers();
  });

  afterEach(() => {
    page.close();
    vi.useRealTimers();
    vi.restoreAllMocks();
  });

  async function openFailure(failure = FAILURE, role: User['role'] = 'publisher'): Promise<void> {
    page = await SignedInPage.open('/failures/7', (time) => vi.advanceTimersByTimeAsync(time), {
      role,
    });
    await page.answerList([failure]);
    await page.answerFailure(failure, CONTENT);
  }

  async function openMessage(role: User['role'] = 'publisher'): Promise<void> {
    page = await SignedInPage.open(
      '/messages/42?stream=ORDERS',
      (time) => vi.advanceTimersByTimeAsync(time),
      { role },
    );
    await page.answerMessage(STORED, CONTENT);
  }

  async function edit(draft: object = DRAFT, url = FAILURE_URL): Promise<void> {
    await page.click('Edit and send');
    page.http.expectOne(`${url}/draft`).flush(draft);
    await page.wait();
  }

  async function review(subject = 'orders.eu.paid'): Promise<void> {
    await page.click('Review');
    page.http.expectOne(`/api/receivers?subject=${encodeURIComponent(subject)}`).flush(RECEIVERS);
    await page.wait();
  }

  async function send(url = FAILURE_URL): Promise<TestRequest> {
    await page.click('Send now');
    return page.http.expectOne({ url: `${url}/edited-copy`, method: 'POST' });
  }

  async function fail(request: TestRequest, status: number, detail: string): Promise<void> {
    request.flush({ detail }, { status, statusText: 'Refused' });
    await page.wait();
  }

  function leavePage(): 'asks' | 'leaves' {
    const event = new Event('beforeunload', { cancelable: true });
    window.dispatchEvent(event);
    return event.defaultPrevented ? 'asks' : 'leaves';
  }

  function headerField(label: string): HTMLInputElement {
    return page.element.querySelector(`[aria-label="${label}"]`)!;
  }

  async function typeHeader(label: string, text: string): Promise<void> {
    headerField(label).value = text;
    headerField(label).dispatchEvent(new Event('input', { bubbles: true }));
    await page.wait();
  }

  async function type(name: string, text: string): Promise<void> {
    page.type(name, text);
    await page.wait();
  }

  function text(): string {
    return page.textOf('message');
  }

  it('starts with the subject, headers and body, and shows where it can be sent', async () => {
    await openFailure();
    await edit();

    expect(document.activeElement!.textContent.trim()).toBe('Edit a copy of this message');
    expect(page.field('edit-subject').value).toBe('orders.eu.paid');
    expect(headerField('Name of header 2').value).toBe('Original-Nats-Msg-Id');
    expect(headerField('Value of header 2').value).toBe('7');
    expect(page.field('edit-body').value).toBe('{"a": 1.0}');
    expect(text()).toContain('Allowed subjects: orders.*.*, payments.>');
  });

  it('shows who would receive the edited subject, and sends nothing until confirmed', async () => {
    await openFailure();
    await edit();
    await type('edit-subject', 'payments.a&b');
    await page.click('Review');

    expect(text()).toContain('Send this copy to payments.a&b?');
    expect(page.control('Send now')).toHaveProperty('disabled', true);
    page.http.expectOne('/api/receivers?subject=payments.a%26b').flush(RECEIVERS);
    await page.wait();
    expect(text()).toContain('billing');
    page.http.expectNone(`${FAILURE_URL}/edited-copy`);

    await page.click('Back to editing');

    expect(page.field('edit-subject').value).toBe('payments.a&b');
  });

  it('sends only what was changed, and then shows where it was stored and the new status', async () => {
    await openFailure();
    await edit();
    await type('edit-body', '{"a": 2}');
    await typeHeader('Value of header 1', 'two');
    await page.click('Add header');
    await typeHeader('Name of header 3', 'New');
    await review();
    const request = await send();

    expect(request.request.body).toEqual({
      version: 0,
      message: {
        subject: 'orders.eu.paid',
        headers: [
          { original: 0, name: undefined, value: 'two' },
          { original: 1, name: undefined, value: undefined },
          { original: undefined, name: 'New', value: '' },
        ],
        body: '{"a": 2}',
        withoutStream: false,
      },
    });
    request.flush({ stream: 'ORDERS', sequence: 43, isRecorded: true });
    await page.wait();
    await page.answerFailure({ ...FAILURE, status: 'replayed', version: 2 }, CONTENT);

    expect(text()).toContain('Stored in ORDERS at sequence 43');
    expect(text()).toContain('Replayed');
    expect(text()).not.toContain('Edit a copy');
  });

  it('leaves out a removed header, and a body that was changed back', async () => {
    await openFailure();
    await edit();
    await page.click('Remove header 1');
    await type('edit-body', 'other');
    await type('edit-body', '{"a": 1.0}');
    await review();
    const { message } = (await send()).request.body as { message: Record<string, unknown> };

    expect(message['headers']).toEqual([{ original: 1 }]);
    expect(message['body']).toBeUndefined();
  });

  it('keeps the kind of line end that a text field cannot hold', async () => {
    await openFailure();
    await edit({ ...DRAFT, body: { size: 6, text: 'a\r\nb\r\n' } });
    expect(text()).not.toContain('line feeds');
    await type('edit-body', 'a\nc\n');
    await review();

    expect((await send()).request.body).toMatchObject({ message: { body: 'a\r\nc\r\n' } });
  });

  it('warns when line ends cannot be kept, and sends the body unchanged unless it was edited', async () => {
    await openFailure();
    await edit({ ...DRAFT, body: { size: 6, text: 'a\r\nb\nc' } });
    expect(text()).toContain('they all become line feeds');
    await review();

    const { message } = (await send()).request.body as { message: Record<string, unknown> };
    expect(message['body']).toBeUndefined();
  });

  it('sends a copy of a message in a stream with when it was stored', async () => {
    await openMessage();
    await edit(DRAFT, MESSAGE_URL);
    await review();
    const request = await send(MESSAGE_URL);

    expect(request.request.body).toMatchObject({ storedAt: STORED.storedAt });
    request.flush({ stream: 'ORDERS', sequence: 43, isRecorded: false });
    await page.wait();
    expect(text()).toContain('Stored in ORDERS at sequence 43');
    expect(text()).toContain("Don't send it again");
  });

  it('sends one message after a double click', async () => {
    await openMessage();
    await edit(DRAFT, MESSAGE_URL);
    await review();
    const button = page.control('Send now');
    button.click();
    button.click();
    await page.wait();

    page.http.expectOne(`${MESSAGE_URL}/edited-copy`);
    expect(page.control('Sending')).toHaveProperty('disabled', true);
  });

  it('keeps what was typed after a problem, says why, and then sends the new version', async () => {
    await openFailure();
    await edit();
    await type('edit-body', '{"a": 2}');
    await review();
    await fail(await send(), 422, 'No stream stores this subject.');
    await page.answerFailure({ ...FAILURE, version: 1 }, CONTENT);

    expect(text()).toContain("The copy wasn't confirmed");
    expect(text()).toContain('No stream stores this subject.');
    expect(page.field('edit-body').value).toBe('{"a": 2}');

    await review();
    expect(text()).not.toContain('No stream stores this subject.');
    expect((await send()).request.body).toMatchObject({ version: 1 });
  });

  it('says that the message may have been stored when Redeliver does not answer', async () => {
    await openFailure();
    await edit();
    await type('edit-subject', 'orders.eu.new');
    await review('orders.eu.new');
    (await send()).error(new ProgressEvent('error'));
    await page.wait();

    expect(text()).toContain('may or may not have been stored');
    expect(page.field('edit-subject').value).toBe('orders.eu.new');
  });

  it('asks before an edited copy is lost, however another message is opened', async () => {
    const older = { ...FAILURE, id: 9, announcedAt: '2026-12-24T07:00:00Z', subject: 'orders.b' };
    const confirm = vi.spyOn(globalThis, 'confirm').mockReturnValue(false);
    page = await SignedInPage.open('/failures/7', (time) => vi.advanceTimersByTimeAsync(time), {
      role: 'publisher',
    });
    await page.answerList([FAILURE, older]);
    await page.answerFailure(FAILURE, CONTENT);
    await edit();
    await type('edit-body', '{"a": 2}');

    const openRow = async () => {
      page.section('failures').querySelector<HTMLElement>('a[href*="/failures/9"]')!.click();
      await page.wait();
    };
    const ways = [
      () => page.press('j', document.activeElement!),
      () => page.press('j'),
      () => page.click('Older failure'),
      openRow,
    ];
    for (const [index, open] of ways.entries()) {
      await open();
      expect(confirm).toHaveBeenCalledTimes(index + 1);
      expect(page.field('edit-body').value).toBe('{"a": 2}');
      expect(page.address).toBe('/failures/7');
    }

    await review();
    await openRow();
    expect(text()).toContain('Send this copy');

    confirm.mockReturnValue(true);
    await page.click('Older failure');
    page.http.expectOne('/api/failures/9');
  });

  it.each([
    ['the subject', () => type('edit-subject', 'orders.eu.sent')],
    ['a header', () => typeHeader('Value of header 1', 'two')],
    ['a removed header', () => page.click('Remove header 1')],
  ])('asks before a change to %s is lost', async (_, change) => {
    const confirm = vi.spyOn(globalThis, 'confirm').mockReturnValue(false);
    await openFailure();
    await edit();
    await change();

    await TestBed.inject(Router).navigateByUrl('/audit');
    expect(confirm).toHaveBeenCalledTimes(1);
    expect(page.address).toBe('/failures/7');
    expect(leavePage()).toBe('asks');
  });

  it('asks before the result of a send is missed', async () => {
    const confirm = vi.spyOn(globalThis, 'confirm').mockReturnValue(false);
    await openFailure();
    await edit();
    await review();
    const request = await send();

    await TestBed.inject(Router).navigateByUrl('/failures/9');
    expect(confirm).toHaveBeenCalledWith(expect.stringContaining('still being sent'));
    expect(page.address).toBe('/failures/7');
    expect(leavePage()).toBe('asks');

    await fail(request, 504, "JetStream didn't confirm the message.");
    expect(text()).toContain("JetStream didn't confirm the message.");
  });

  it('keeps the step before when the user stays after Back', async () => {
    const confirm = vi.spyOn(globalThis, 'confirm').mockReturnValue(false);
    await openFailure();
    await TestBed.inject(Router).navigateByUrl('/failures/9');
    await page.wait();
    await page.answerFailure({ ...FAILURE, id: 9 }, CONTENT);
    await edit(DRAFT, '/api/failures/9');
    await type('edit-body', '{"a": 2}');

    await page.goBack();
    expect(page.address).toBe('/failures/9');
    expect(page.field('edit-body').value).toBe('{"a": 2}');

    confirm.mockReturnValue(true);
    await page.goBack();
    expect(page.address).toBe('/failures/7');
  });

  it('does not ask while no change would be lost', async () => {
    const confirm = vi.spyOn(globalThis, 'confirm').mockReturnValue(false);
    await openFailure();
    await edit();
    expect(leavePage()).toBe('leaves');

    await type('edit-body', '{"a": 2}');
    await page.click('Headers');
    expect(page.address).toBe('/failures/7?tab=headers');
    expect(page.field('edit-body').value).toBe('{"a": 2}');

    await page.click('Cancel');
    expect(leavePage()).toBe('leaves');
    await TestBed.inject(Router).navigateByUrl('/failures/9');
    expect(page.address).toBe('/failures/9');
    expect(confirm).not.toHaveBeenCalled();
  });

  it('cannot send to a subject that is refused', async () => {
    await openFailure();
    await edit();
    await page.click('Review');
    await fail(
      page.http.expectOne('/api/receivers?subject=orders.eu.paid'),
      403,
      "ALLOWED_SUBJECTS doesn't allow it.",
    );
    expect(text()).toContain("ALLOWED_SUBJECTS doesn't allow it.");
    expect(text()).not.toContain('every consumer of this subject');
    expect(page.control('Send now')).toHaveProperty('disabled', true);
  });

  describe('when no stream stores the subject', () => {
    const RECEIVERS_URL = '/api/receivers?subject=orders.eu.paid';

    async function reviewWithoutStream(): Promise<void> {
      await page.click('Review');
      page.http.expectOne(RECEIVERS_URL).flush([]);
      await page.wait();
    }

    async function accept(): Promise<void> {
      page.field('accept-unconfirmed').click();
      await page.wait();
    }

    async function sendWithoutStream(url = FAILURE_URL): Promise<TestRequest> {
      await reviewWithoutStream();
      await accept();
      return send(url);
    }

    it('warns that nothing can confirm it, and needs a separate confirmation each time', async () => {
      await openFailure();
      await edit();
      await reviewWithoutStream();

      expect(text()).toContain('No stream stores this subject');
      expect(text()).toContain('Nothing can confirm that the copy arrives');
      expect(text()).toContain('This failure stays open');
      expect(text()).not.toContain('every consumer of this subject');
      expect(page.control('Send now')).toHaveProperty('disabled', true);

      await accept();
      expect(page.control('Send now')).toHaveProperty('disabled', false);

      await page.click('Back to editing');
      await reviewWithoutStream();
      expect(page.control('Send now')).toHaveProperty('disabled', true);
    });

    it('says that it was sent but not confirmed, and that the failure is still open', async () => {
      await openFailure();
      await edit();
      const request = await sendWithoutStream();
      expect(request.request.body).toMatchObject({ message: { withoutStream: true } });
      request.flush({ stream: null, sequence: null, isRecorded: true });
      await page.wait();
      await page.answerFailure({ ...FAILURE, version: 1 }, CONTENT);

      expect(text()).toContain('Sent, but not confirmed');
      expect(text()).toContain("can't tell whether they processed the message");
      expect(text()).toContain('This failure is still open, because nothing confirmed the copy.');
      expect(text()).not.toContain('Stored in');
    });

    it('stops saying that the failure is still open once someone has dealt with it', async () => {
      await openFailure();
      await edit();
      (await sendWithoutStream()).flush({ stream: null, sequence: null, isRecorded: true });
      await page.wait();
      await page.answerFailure({ ...FAILURE, version: 1 }, CONTENT);
      await page.click('Discard');
      await page.click('Discard now');
      page.http
        .expectOne(`${FAILURE_URL}/discard`)
        .flush(null, { status: 204, statusText: 'No Content' });
      await page.wait();
      await page.answerFailure({ ...FAILURE, status: 'discarded', version: 2 }, CONTENT);

      expect(text()).toContain('Sent, but not confirmed');
      expect(text()).not.toContain('This failure is still');
    });

    it('says that nobody received it, keeps what was typed, and that the failure is still open', async () => {
      await openFailure();
      await edit();
      await type('edit-body', '{"a": 2}');
      await fail(await sendWithoutStream(), 422, 'Nobody is listening.');
      await page.answerFailure({ ...FAILURE, version: 1 }, CONTENT);

      expect(text()).toContain('Nobody is listening.');
      expect(text()).toContain('This failure is still open, because nothing confirmed the copy.');
      expect(page.field('edit-body').value).toBe('{"a": 2}');
    });

    it('says that it may have been sent when Redeliver does not answer', async () => {
      await openFailure();
      await edit();
      (await sendWithoutStream()).error(new ProgressEvent('error'));
      await page.wait();
      await page.answerFailure({ ...FAILURE, version: 1 }, CONTENT);

      expect(text()).toContain('may or may not have been sent');
      expect(text()).not.toContain('its stream');
      expect(text()).toContain('This failure is still open');
    });

    it('says nothing about a failure when the message is not from one', async () => {
      await openMessage();
      await edit(DRAFT, MESSAGE_URL);
      const request = await sendWithoutStream(MESSAGE_URL);
      expect(text()).not.toContain('failure stays');
      request.flush({ stream: null, sequence: null, isRecorded: false });
      await page.wait();

      expect(text()).toContain('Sent, but not confirmed');
      expect(text()).toContain('the audit log shows the result as unknown');
      expect(text()).not.toContain('This failure');
    });

    it('does not say why the failure is still as it was when someone else changed it', async () => {
      await openFailure();
      await edit();
      await fail(await sendWithoutStream(), 409, 'Someone has replayed it.');
      await page.answerFailure({ ...FAILURE, status: 'replayed', version: 2 }, CONTENT);

      expect(text()).toContain('Someone has replayed it.');
      expect(text()).not.toContain('This failure is still');
    });

    it('shows the new receivers when a stream has started to store the subject', async () => {
      await openFailure();
      await edit();
      await fail(await sendWithoutStream(), 412, 'The stream ORDERS has this subject now.');
      page.http.expectOne(RECEIVERS_URL).flush(RECEIVERS);
      await page.answerFailure({ ...FAILURE, version: 1 }, CONTENT);

      expect(text()).toContain("The copy wasn't sent");
      expect(text()).toContain('The stream ORDERS has this subject now.');
      expect(text()).toContain('Send this copy to orders.eu.paid?');
      expect(text()).toContain('billing');
      expect(text()).not.toContain('This failure is still');
      expect((await send()).request.body).toMatchObject({
        version: 1,
        message: { withoutStream: false },
      });
    });

    it('asks for the confirmation when the stream has stopped storing the subject', async () => {
      await openFailure();
      await edit();
      await review();
      await fail(await send(), 412, 'No stream stores this subject now.');
      page.http.expectOne(RECEIVERS_URL).flush([]);
      await page.answerFailure({ ...FAILURE, version: 1 }, CONTENT);

      expect(text()).toContain('Nothing can confirm that the copy arrives');
      expect(page.control('Send now')).toHaveProperty('disabled', true);
      await accept();
      expect((await send()).request.body).toMatchObject({
        version: 1,
        message: { withoutStream: true },
      });
    });
  });

  it('can send when the receivers cannot be worked out, after saying so', async () => {
    await openFailure();
    await edit();
    await page.click('Review');
    await fail(page.http.expectOne('/api/receivers?subject=orders.eu.paid'), 503, 'Try again.');

    expect(text()).toContain('Try again.');
    expect(page.control('Send now')).toHaveProperty('disabled', false);
  });

  it('says that an administrator must set the allowed subjects, and offers nothing to send', async () => {
    await openFailure();
    await edit({ ...DRAFT, allowedSubjects: [] });

    expect(text()).toContain('An administrator must first set ALLOWED_SUBJECTS');
    expect(page.has('Review')).toBe(false);
    expect(page.has('Send now')).toBe(false);
  });

  it('says when the body cannot be edited, and sends the rest', async () => {
    await openFailure();
    await edit({ ...DRAFT, body: { size: 5, text: null } });

    expect(text()).toContain("The body can't be edited");
    expect(page.field('edit-body')).toBeNull();
    await review();
    const { message } = (await send()).request.body as { message: Record<string, unknown> };
    expect(message['body']).toBeUndefined();
  });

  it.each([
    ['the original was JSON', [], '{"a": 1}', true],
    ['the content type says so', [{ name: 'content-type', value: 'application/json' }], 'a', true],
    ['the content type ends so', [{ name: 'Content-Type', value: 'x/y+json; v=1' }], 'a', true],
    ['neither', [{ name: 'Content-Type', value: 'text/plain' }], 'a', false],
  ])(
    'warns about a body that is not JSON, but can send it: %s',
    async (_, headers, body, warns) => {
      await openFailure();
      await edit({ ...DRAFT, headers, body: { size: 1, text: body } });
      expect(text()).not.toContain("isn't valid JSON");

      await type('edit-body', '{"a": ');
      expect(text().includes("isn't valid JSON")).toBe(warns);
      await review();
      expect(text().includes("isn't valid JSON")).toBe(warns);
      expect(page.control('Send now')).toHaveProperty('disabled', false);

      await page.click('Back to editing');
      await type('edit-body', '{"a": 2}');
      expect(text()).not.toContain("isn't valid JSON");
    },
  );

  it('warns before it sends a copy for a failure that was already dealt with', async () => {
    await openFailure({ ...FAILURE, status: 'discarded' });
    await edit();
    await review();

    expect(text()).toContain('already discarded');
  });

  it('says why the message cannot be edited when it is gone', async () => {
    await openMessage();
    await page.click('Edit and send');
    await fail(page.http.expectOne(`${MESSAGE_URL}/draft`), 404, 'Message 42 is gone.');

    expect(text()).toContain('Message 42 is gone.');
    expect(page.has('Edit and send')).toBe(true);
  });

  it.each(['viewer', 'operator'] as const)('is not offered to a %s for a failure', async (role) => {
    await openFailure(FAILURE, role);
    expect(page.has('Edit and send')).toBe(false);
  });

  it.each(['viewer', 'operator'] as const)('is not offered to a %s in a stream', async (role) => {
    await openMessage(role);
    expect(page.has('Edit and send')).toBe(false);
  });
});
