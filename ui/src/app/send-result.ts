import { Component, input } from '@angular/core';

/** Where JetStream stored a message. */
export interface Stored {
  stream: string;
  sequence: number;
  /** False if Redeliver couldn't save that it was sent. */
  isRecorded: boolean;
}

/** Longer than the server takes to say that JetStream didn't confirm the message. */
export const MILLISECONDS_TO_SEND = 20000;

/** Says where a sent message was stored, or why it wasn't sent. Empty until one of them is known. */
@Component({
  selector: 'app-send-result',
  host: { '[class.filled]': 'stored() || problem()' },
  styleUrl: './send-result.css',
  templateUrl: './send-result.html',
})
export class SendResult {
  readonly stored = input<Stored>();
  /** What to say if Redeliver couldn't save that it was sent. */
  readonly notRecorded = input.required<string>();
  readonly problem = input<string>();
  readonly problemTitle = input.required<string>();
}
