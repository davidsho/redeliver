import { Component, input } from '@angular/core';

/** A stream that would store a message, and those of its consumers that would receive it. */
export interface Receiver {
  stream: string;
  consumers: string[];
}

/** Who would receive what is about to be sent, and who may do so without being listed. */
@Component({
  selector: 'app-receiver-table',
  template: `
    @if (receivers()?.length) {
      <table>
        <thead>
          <tr>
            <th scope="col">Stream</th>
            <th scope="col">Consumer</th>
          </tr>
        </thead>
        <tbody>
          @for (receiver of receivers(); track receiver.stream) {
            @for (consumer of receiver.consumers; track consumer) {
              <tr>
                <td>{{ receiver.stream }}</td>
                <td>{{ consumer }}</td>
              </tr>
            } @empty {
              <tr>
                <td>{{ receiver.stream }}</td>
                <td class="quiet">No matching consumer</td>
              </tr>
            }
          }
        </tbody>
      </table>
    }
    <p class="quiet">
      Plain subscribers, streams fed by another stream's republish setting, and receivers outside
      this NATS account can't be shown.
    </p>
  `,
})
export class ReceiverTable {
  readonly receivers = input.required<Receiver[] | undefined>();
}
