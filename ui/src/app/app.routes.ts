import { Routes } from '@angular/router';
import { FailureDetails } from './failure-details';
import { FailureList } from './failures';

/** The server has to answer each of these addresses with the page. */
export const routes: Routes = [
  { path: '', component: FailureList },
  { path: 'failures/:id', component: FailureDetails },
];
