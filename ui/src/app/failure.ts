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

export function describeCause({ kind, reason }: Failure): string {
  const termination = reason ? `Terminated: ${reason}` : 'Terminated';
  return kind === 'deliveryLimit' ? 'Reached the delivery limit' : termination;
}
