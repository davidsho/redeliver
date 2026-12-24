/** In the order they are on the page. */
const SECTIONS = ['streams', 'failures', 'message'] as const;
export type SectionName = (typeof SECTIONS)[number];

/** The parts of a message, each in a tab. The first is shown if the address names none. */
const TABS = ['body', 'headers', 'receivers'] as const;
export type TabName = (typeof TABS)[number];

/** Which failures to list. The server takes the same names. */
export interface Filter {
  stream?: string;
  consumer?: string;
  subject?: string;
  from?: string;
  until?: string;
  /** Open if left out. */
  status?: string;
}

/** Everything that the address says to show, so that a link shows the same to someone else. */
export interface Address extends Filter {
  /** False if there is no page at this address. */
  exists: boolean;
  /** The open failure. */
  id?: number;
  /** Lists the failures older than the one with this ID, or the newest without it. */
  before?: string;
  /** What to search the names of streams and consumers for. */
  find?: string;
  tab: TabName;
  show: SectionName[];
}

export function readAddress(path: string, params: Record<string, string>): Address {
  // JavaScript rounds longer numbers, and would show another failure. IDs count up from 1, so none is that long.
  const list = /^\/failures(?:\/(\d{1,15}))?$/.exec(path);
  const id = list?.[1] ? Number(list[1]) : undefined;
  const exists = list !== null || path === '/';
  const known = {
    id,
    stream: params['stream'],
    consumer: params['consumer'],
    subject: params['subject'],
    from: toInstant(params['from']),
    until: toInstant(params['until']),
    status: params['status'],
    before: params['before'],
    find: params['find'],
  };
  const shown = params['show']?.split(',');
  return {
    ...Object.fromEntries(Object.entries(known).filter(([, value]) => value)),
    exists,
    tab: TABS.find((name) => name === params['tab']) ?? 'body',
    show: shown
      ? SECTIONS.filter((name) => shown.includes(name))
      : exists
        ? shownByDefault(list !== null, id)
        : ['message'],
  };
}

/** The shortest address that shows this. */
export function addressOf(address: Address): { path: string; queryParams: Record<string, string> } {
  const { id, stream, consumer, subject, from, until, status, before, find, tab } = address;
  const show = SECTIONS.filter((name) => address.show.includes(name));
  const values = {
    stream,
    consumer,
    subject,
    from,
    until,
    status: status === 'open' ? undefined : status,
    before,
  };
  const isList =
    id !== undefined || show.includes('failures') || Object.values(values).some((value) => value);
  const isDefault = show.join() === shownByDefault(isList, id).join();
  const all = {
    ...values,
    find,
    tab: id === undefined || tab === 'body' ? undefined : tab,
    show: isDefault ? undefined : show.join() || 'none',
  };
  const listPath = id === undefined ? '/failures' : `/failures/${id}`;
  return {
    path: isList ? listPath : '/',
    queryParams: Object.fromEntries(
      Object.entries(all).filter((entry): entry is [string, string] => !!entry[1]),
    ),
  };
}

/**
 * Whether the list's own filters leave out failures that someone may be looking for. Listing only open ones is usual.
 * The stream and consumer are chosen in another section.
 */
export function isFiltered({ subject, from, until, status }: Filter): boolean {
  const isUsualStatus = [undefined, 'open', 'any'].includes(status);
  return !isUsualStatus || [subject, from, until].some((value) => value);
}

/** The chosen stream and consumer in words, or undefined if neither is chosen. */
export function describePlace({ stream, consumer }: Filter): string | undefined {
  return consumer ? `${stream ?? 'Any stream'} / ${consumer}` : stream;
}

/** The address holds UTC, so that it means the same to someone in another time zone. */
export function toInstant(time: string | undefined): string | undefined {
  const date = new Date(time ?? '');
  return Number.isNaN(date.getTime()) ? undefined : date.toISOString();
}

function shownByDefault(isList: boolean, id: number | undefined): SectionName[] {
  const list: SectionName[] = isList ? ['failures'] : [];
  return id === undefined ? list : ['failures', 'message'];
}
