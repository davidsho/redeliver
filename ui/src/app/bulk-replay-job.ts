import { formatDate } from '@angular/common';
import { Filter } from './address';
import { FULL_TIME_FORMAT } from './time-format';

export const STATES = {
  running: 'Running',
  finished: 'Finished',
  cancelled: 'Cancelled',
  interrupted: 'Interrupted',
};

export type State = keyof typeof STATES;

/** Which open failures were chosen. The server gives null for what they weren't filtered by. */
export type Choice = { [Name in keyof Omit<Filter, 'status'>]?: string | null };

/** What a filter chooses, in words. Times are in the user's time zone. */
export function describeChoice({ stream, consumer, subject, from, until }: Choice): string {
  const format = (time: string | null | undefined) =>
    time && formatDate(time, FULL_TIME_FORMAT, 'en-US');
  const parts = Object.entries({
    stream,
    consumer,
    subject,
    from: format(from),
    until: format(until),
  }).filter(([, value]) => value);
  return parts.length > 0
    ? `Open failures with ${parts.map(([name, value]) => `${name} ${value}`).join(', ')}`
    : 'Every open failure';
}
