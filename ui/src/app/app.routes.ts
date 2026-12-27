import { provideRouter, Routes, withRouterConfig } from '@angular/router';
import { Audit } from './audit';
import { BulkReplay } from './bulk-replay';
import { BulkReplays } from './bulk-replays';
import { ChangePassword } from './change-password';
import { NewBulkReplay } from './new-bulk-replay';
import { NewMessage } from './new-message';
import { Sections } from './sections';
import { keepUnsentCopy, keepUnsentMessage } from './unsent-message';
import { Users } from './users';

/**
 * Apart from new messages, bulk replays, the accounts and the audit log, there is one page, which reads from its address what to show.
 */
const routes: Routes = [
  {
    path: 'new-message',
    component: NewMessage,
    title: 'New message | Redeliver',
    canDeactivate: [keepUnsentMessage],
  },
  { path: 'bulk-replays', component: BulkReplays, title: 'Bulk replays | Redeliver' },
  { path: 'bulk-replays/new', component: NewBulkReplay, title: 'Replay all | Redeliver' },
  // It sets its own title.
  { path: 'bulk-replays/:id', component: BulkReplay },
  { path: 'users', component: Users, title: 'Users | Redeliver' },
  { path: 'audit', component: Audit, title: 'Audit log | Redeliver' },
  { path: 'password', component: ChangePassword, title: 'Change your password | Redeliver' },
  {
    path: '**',
    component: Sections,
    canDeactivate: [keepUnsentCopy],
    // Otherwise the guard isn't asked when only the address of the page changes.
    runGuardsAndResolvers: 'always',
  },
];

export function provideAppRouter() {
  // Without this setting, staying on the page after Back would lose the step before it.
  return provideRouter(routes, withRouterConfig({ canceledNavigationResolution: 'computed' }));
}
