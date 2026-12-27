import { HttpClient } from '@angular/common/http';
import { Component, computed, inject } from '@angular/core';
import { toSignal } from '@angular/core/rxjs-interop';
import { RouterLink, RouterOutlet } from '@angular/router';
import { catchError, exhaustMap, of, timer } from 'rxjs';
import { AccountPanel } from './account';
import { SignedInUser } from './signed-in-user';

interface Connections {
  nats: {
    state: 'connected' | 'jetStreamNotAvailable' | 'notConnected';
    serverVersion: string | null;
  };
  database: {
    state: 'connected' | 'preparing' | 'preparedByNewerRedeliver' | 'tooOld' | 'notAvailable';
    serverVersion: string | null;
  };
}

const REDELIVER_NOT_REACHABLE = 'redeliverNotReachable' as const;

/** The page must show a change within 10 seconds, and the server takes up to 4 to answer. */
const MILLISECONDS_BETWEEN_CHECKS = 3000;
const MILLISECONDS_TO_ANSWER = 5000;

@Component({
  selector: 'app-root',
  imports: [AccountPanel, RouterLink, RouterOutlet],
  styleUrl: './app.css',
  templateUrl: './app.html',
})
export class App {
  private readonly http = inject(HttpClient);

  protected readonly canEditAndSend = inject(SignedInUser).canEditAndSend;

  protected readonly connections = toSignal(
    timer(0, MILLISECONDS_BETWEEN_CHECKS).pipe(exhaustMap(() => this.checkConnections())),
  );

  /** Undefined if anything needs attention. The page then says what, in full. */
  protected readonly connectedTo = computed(() => {
    const current = this.connections();
    return current &&
      current !== REDELIVER_NOT_REACHABLE &&
      current.nats.state === 'connected' &&
      current.database.state === 'connected'
      ? `NATS ${current.nats.serverVersion} and PostgreSQL ${current.database.serverVersion}`
      : undefined;
  });

  private checkConnections() {
    return this.http
      .get<Connections>('/api/connection', { timeout: MILLISECONDS_TO_ANSWER })
      .pipe(catchError(() => of(REDELIVER_NOT_REACHABLE)));
  }
}
