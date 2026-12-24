import { Injectable } from '@angular/core';
import { Subject } from 'rxjs';

/**
 * Tells the page that Redeliver no longer accepts the session, or no longer with the role the page knows, so it has to
 * ask again who is signed in.
 */
@Injectable({ providedIn: 'root' })
export class SessionEnded extends Subject<void> {}
