import { Routes } from '@angular/router';
import { ChangePassword } from './change-password';
import { Sections } from './sections';
import { Users } from './users';

/** Apart from the accounts, there is one page, which reads from its address what to show. */
export const routes: Routes = [
  { path: 'users', component: Users, title: 'Users | Redeliver' },
  { path: 'password', component: ChangePassword, title: 'Change your password | Redeliver' },
  { path: '**', component: Sections },
];
