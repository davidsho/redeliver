import { Address, addressOf, readAddress } from './address';

function read(address: string): Address {
  const { pathname, searchParams } = new URL(address, 'http://localhost');
  return readAddress(pathname, Object.fromEntries(searchParams));
}

function write(change: Partial<Address>, from = '/'): string {
  const { path, queryParams } = addressOf({ ...read(from), ...change });
  const query = new URLSearchParams(queryParams).toString();
  return decodeURIComponent(query ? `${path}?${query}` : path);
}

describe('The address', () => {
  it.each([
    ['/', []],
    ['/failures', ['failures']],
    ['/failures/7', ['failures', 'message']],
    ['/failures/7?show=message', ['message']],
    ['/failures/7?show=none', []],
    ['/?show=message', ['message']],
    ['/failures?show=message,failures,other', ['failures', 'message']],
    ['/failures/7?show=message,failures,streams', ['streams', 'failures', 'message']],
    ['/?show=streams', ['streams']],
    ['/nothing/here', ['message']],
    ['/messages?stream=A', ['failures']],
    ['/messages/42?stream=A', ['failures', 'message']],
  ])('%s opens %j', (address, show) => {
    expect(read(address).show).toEqual(show);
  });

  it('holds the filters, the page of the list, the failure and the tab', () => {
    expect(
      read(
        '/failures/7?stream=A&consumer=b&subject=c.%3E&from=2026-12-24T08:00:00Z&until=2026-12-24T09:00:00Z&status=any&before=9&find=bill&tab=headers',
      ),
    ).toEqual({
      exists: true,
      view: 'failures',
      id: 7,
      stream: 'A',
      consumer: 'b',
      subject: 'c.>',
      from: '2026-12-24T08:00:00.000Z',
      until: '2026-12-24T09:00:00.000Z',
      status: 'any',
      before: '9',
      find: 'bill',
      tab: 'headers',
      show: ['failures', 'message'],
    });
  });

  it('holds a stream and the place in it, without the filters that only failures have', () => {
    expect(
      read(
        '/messages/42?stream=A&consumer=b&subject=c.%3E&status=any&from=2026-12-24T08:00:00Z&at=40&time=2026-12-24T09:00:00Z&before=50&after=30&streams=all',
      ),
    ).toEqual({
      exists: true,
      view: 'messages',
      id: 42,
      stream: 'A',
      subject: 'c.>',
      at: '40',
      time: '2026-12-24T09:00:00.000Z',
      before: '50',
      after: '30',
      streams: 'all',
      tab: 'body',
      show: ['failures', 'message'],
    });
  });

  it('leaves out a place that is not a sequence', () => {
    expect(read('/messages?stream=A&at=first&before=-1&after=1e3')).toEqual({
      exists: true,
      view: 'messages',
      stream: 'A',
      tab: 'body',
      show: ['failures'],
    });
  });

  it('leaves out what is missing, and a time that is not one', () => {
    expect(read('/failures?from=yesterday&stream=&tab=other')).toEqual({
      exists: true,
      view: 'failures',
      tab: 'body',
      show: ['failures'],
    });
  });

  it.each([
    '/nothing',
    '/failures/seven',
    '/failures/7/body',
    '/messages/first',
    // JavaScript would round it, and show another failure.
    '/failures/9007199254740993',
  ])('does not exist: %s', (address) => {
    expect(read(address).exists).toBe(false);
  });

  it.each([
    '/',
    '/failures',
    '/failures/7',
    '/failures/7?show=message',
    '/failures/7?show=none',
    '/?show=message',
    '/failures?show=failures,message',
    '/failures?stream=A&show=none',
    '/?show=streams',
    '/?find=bill&show=streams',
    '/failures?find=bill&show=streams,failures',
    '/failures/7?stream=A&status=any&before=9&tab=headers',
    '/?streams=all&show=streams',
    '/failures?stream=A&streams=all&show=streams,failures',
    '/messages?stream=A',
    '/messages?stream=A&show=none',
    '/messages/42?stream=A&subject=a.>&before=50&tab=headers',
    '/messages?stream=A&after=30',
    '/messages?stream=A&at=40&streams=all',
    '/messages?stream=A&time=2026-12-24T09:00:00.000Z',
  ])('is written as it was read: %s', (address) => {
    expect(write({}, address)).toBe(address);
  });

  it('leaves out what is the default', () => {
    expect(write({ status: 'open', show: ['failures'] })).toBe('/failures');
    expect(write({ show: ['failures', 'message'] }, '/failures/7?show=message')).toBe(
      '/failures/7',
    );
    expect(write({ show: [] }, '/failures')).toBe('/');
  });

  it('keeps a tab only while a failure is open', () => {
    expect(write({ id: undefined, show: ['failures'] }, '/failures/7?tab=headers')).toBe(
      '/failures',
    );
  });
});
