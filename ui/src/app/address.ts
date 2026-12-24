import { formatDate } from '@angular/common';

/** In the order they are on the page. */
const SECTIONS = ['streams', 'failures', 'message'] as const;
export type SectionName = (typeof SECTIONS)[number];

/** The parts of a message, each in a tab. The first is shown if the address names none. */
const TABS = ['body', 'headers', 'receivers'] as const;
export type TabName = (typeof TABS)[number];

/** The start of a list, which newer and older pages and jumps move away from. */
export const FIRST_PAGE = {
  before: undefined,
  after: undefined,
  at: undefined,
  time: undefined,
} satisfies Partial<Address>;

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
  /** What the middle section lists. */
  view: 'failures' | 'messages';
  /** The open failure, or the sequence of the open message. */
  id?: number;
  /** Lists what is older than the failure with this ID or the message with this sequence, or the newest without it. */
  before?: string;
  /** Lists the messages that follow the one with this sequence. */
  after?: string;
  /** Lists the messages around this sequence, or the next one that exists. */
  at?: string;
  /** Lists the messages around the first one stored at this time or later. */
  time?: string;
  /** Every stream is listed, rather than only those with open failures. */
  streams?: 'all';
  /** What to search the names of streams and consumers for. */
  find?: string;
  tab: TabName;
  show: SectionName[];
}

export function readAddress(path: string, params: Record<string, string>): Address {
  // JavaScript rounds longer numbers, and would show another failure. IDs count up from 1, so none is that long.
  const list = /^\/(failures|messages)(?:\/(\d{1,15}))?$/.exec(path);
  const id = list?.[2] ? Number(list[2]) : undefined;
  const exists = list !== null || path === '/';
  const view = list?.[1] === 'messages' ? 'messages' : 'failures';
  const known = {
    id,
    stream: params['stream'],
    subject: params['subject'],
    before: toSequence(params['before']),
    ...(view === 'messages'
      ? {
          after: toSequence(params['after']),
          at: toSequence(params['at']),
          time: toInstant(params['time']),
        }
      : {
          consumer: params['consumer'],
          from: toInstant(params['from']),
          until: toInstant(params['until']),
          status: params['status'],
        }),
    find: params['find'],
    streams: params['streams'] === 'all' ? 'all' : undefined,
  };
  const shown = params['show']?.split(',');
  return {
    ...Object.fromEntries(Object.entries(known).filter(([, value]) => value)),
    exists,
    view,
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
  const { view, id, stream, subject, before, find, streams, tab } = address;
  const { consumer, from, until, status } = address;
  const { after, at, time } = address;
  const show = SECTIONS.filter((name) => address.show.includes(name));
  // A change of view leaves out what only the other one has.
  const values =
    view === 'messages'
      ? { stream, subject, before, after, at, time }
      : {
          stream,
          consumer,
          subject,
          from,
          until,
          status: status === 'open' ? undefined : status,
          before,
        };
  const isList =
    view === 'messages' ||
    id !== undefined ||
    show.includes('failures') ||
    Object.values(values).some((value) => value);
  const isDefault = show.join() === shownByDefault(isList, id).join();
  const all = {
    ...values,
    find,
    streams,
    tab: id === undefined || tab === 'body' ? undefined : tab,
    show: isDefault ? undefined : show.join() || 'none',
  };
  const listPath = id === undefined ? `/${view}` : `/${view}/${id}`;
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

/** What a date and time field needs. */
export function toLocalTime(instant: string | undefined): string {
  return instant ? formatDate(instant, "yyyy-MM-dd'T'HH:mm:ss", 'en-US') : '';
}

function toSequence(text: string | undefined): string | undefined {
  return /^\d{1,15}$/.test(text ?? '') ? text : undefined;
}

function shownByDefault(isList: boolean, id: number | undefined): SectionName[] {
  const list: SectionName[] = isList ? ['failures'] : [];
  return id === undefined ? list : ['failures', 'message'];
}
