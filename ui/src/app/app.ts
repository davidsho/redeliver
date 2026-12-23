import { HttpClient } from '@angular/common/http';
import { Component, inject } from '@angular/core';
import { toSignal } from '@angular/core/rxjs-interop';
import { catchError, exhaustMap, of, timer } from 'rxjs';

interface ConnectionStatus {
  state: 'connected' | 'jetStreamNotAvailable' | 'notConnected' | 'redeliverNotReachable';
  serverVersion: string | null;
}

const REDELIVER_NOT_REACHABLE: ConnectionStatus = {
  state: 'redeliverNotReachable',
  serverVersion: null,
};

/** The page must show a change within 10 seconds, and the server takes up to 4 to answer. */
const MILLISECONDS_BETWEEN_CHECKS = 3000;
const MILLISECONDS_TO_ANSWER = 5000;

@Component({
  selector: 'app-root',
  styleUrl: './app.css',
  templateUrl: './app.html',
})
export class App {
  private readonly http = inject(HttpClient);

  protected readonly connection = toSignal(
    timer(0, MILLISECONDS_BETWEEN_CHECKS).pipe(exhaustMap(() => this.checkConnection())),
  );

  private checkConnection() {
    return this.http
      .get<ConnectionStatus>('/api/connection', { timeout: MILLISECONDS_TO_ANSWER })
      .pipe(catchError(() => of(REDELIVER_NOT_REACHABLE)));
  }
}
