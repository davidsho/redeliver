export interface Failure {
  id: number;
  kind: 'deliveryLimit' | 'terminated';
  stream: string;
  consumer: string;
  sequence: number;
  deliveries: number;
  reason: string | null;
  announcedAt: string;
  subject: string | null;
  isMessageAvailable: boolean;
  status: 'open' | 'replayed' | 'discarded';
  /** Sent back with a change, to show what the user saw. */
  version: number;
}

/**
 * Doesn't call the number of deliveries the limit, because it can be more than that, if the consumer's limit was lowered
 * while the message was being redelivered.
 */
export function describeCause({ kind, deliveries, reason }: Failure): string {
  const times = `${deliveries} ${deliveries === 1 ? 'delivery' : 'deliveries'}`;
  const termination = reason ? `Terminated: ${reason}` : 'Terminated, no reason given';
  return kind === 'deliveryLimit' ? `Not acknowledged after ${times}` : termination;
}
