import { Injectable } from '@angular/core';
import { Subject } from 'rxjs';

/** Tells the page that Redeliver no longer accepts the session, so it has to ask to sign in again. */
@Injectable({ providedIn: 'root' })
export class SessionEnded extends Subject<void> {}
