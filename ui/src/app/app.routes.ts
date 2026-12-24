import { Routes } from '@angular/router';
import { Sections } from './sections';

/** One page, which reads from its address what to show. */
export const routes: Routes = [{ path: '**', component: Sections }];
