import { DecimalPipe } from '@angular/common';
import { Component, inject, signal } from '@angular/core';
import { takeUntilDestroyed } from '@angular/core/rxjs-interop';
import { exhaustMap, timer } from 'rxjs';
import { MILLISECONDS_BETWEEN_CHECKS } from './loaded-failures';
import { Requests } from './requests';

interface Copy {
  stream: string;
  problem: string | null;
  /** Null while nothing is being copied. */
  progress: {
    behind: number;
    /** How many messages the stream can't remove yet, because the copy hasn't confirmed them. */
    held: number;
    bytes: number;
  } | null;
}

const BYTES_IN_MEGABYTE = 1024 * 1024;

/** How the copies are doing that an administrator turned on. Shows nothing if there are none. */
@Component({
  selector: 'app-copies',
  imports: [DecimalPipe],
  styleUrl: './copies.css',
  templateUrl: './copies.html',
})
export class Copies {
  private readonly requests = inject(Requests);

  protected readonly copies = signal<Copy[]>([]);
  protected readonly problem = signal<string | undefined>(undefined);

  constructor() {
    timer(0, MILLISECONDS_BETWEEN_CHECKS)
      .pipe(
        exhaustMap((checks) =>
          this.requests.get<Copy[]>('/api/copies', this.problem, { isAutomatic: checks > 0 }),
        ),
        takeUntilDestroyed(),
      )
      .subscribe((copies) => {
        this.problem.set(undefined);
        this.copies.set(copies);
      });
  }

  protected describeSize(bytes: number): string {
    const megabytes = bytes / BYTES_IN_MEGABYTE;
    const rounded = megabytes.toLocaleString(undefined, { maximumFractionDigits: 1 });
    return bytes > 0 && megabytes < 0.1 ? 'under 0.1 MB' : `${rounded} MB`;
  }
}
