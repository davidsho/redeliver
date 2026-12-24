import { HttpClient } from '@angular/common/http';
import { Component, inject } from '@angular/core';
import { toSignal } from '@angular/core/rxjs-interop';
import { RouterOutlet } from '@angular/router';
import { catchError, exhaustMap, of, timer } from 'rxjs';
import { AccountPanel } from './account';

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
  imports: [AccountPanel, RouterOutlet],
  styleUrl: './app.css',
  templateUrl: './app.html',
})
export class App {
  private readonly http = inject(HttpClient);

  protected readonly connections = toSignal(
    timer(0, MILLISECONDS_BETWEEN_CHECKS).pipe(exhaustMap(() => this.checkConnections())),
  );

  private checkConnections() {
    return this.http
      .get<Connections>('/api/connection', { timeout: MILLISECONDS_TO_ANSWER })
      .pipe(catchError(() => of(REDELIVER_NOT_REACHABLE)));
  }
}
