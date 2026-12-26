import { Routes } from '@angular/router';
import { Audit } from './audit';
import { ChangePassword } from './change-password';
import { Sections } from './sections';
import { keepUnsentCopy } from './unsent-copy';
import { Users } from './users';

/** Apart from the accounts and the audit log, there is one page, which reads from its address what to show. */
export const routes: Routes = [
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
