import { DatePipe, DecimalPipe, TitleCasePipe } from '@angular/common';
import { Component, inject, input, signal } from '@angular/core';
import { takeUntilDestroyed, toObservable } from '@angular/core/rxjs-interop';
import { RouterLink } from '@angular/router';
import { Observable, switchMap } from 'rxjs';
import { describeCause, Failure } from './failure';
import { Requests } from './requests';

interface OpenedFailure {
  failure: Failure;
  /** Null if it is no longer available. */
  message: {
    headers: { name: string; value: string }[];
    body: { size: number; format: 'json' | 'text' | 'binary'; text: string; isCut: boolean };
  } | null;
}

/** Shows one failure with its message. */
@Component({
  selector: 'app-failure-details',
  imports: [DatePipe, DecimalPipe, RouterLink, TitleCasePipe],
  styleUrl: './failure-details.css',
  templateUrl: './failure-details.html',
})
export class FailureDetails {
  private readonly requests = inject(Requests);

  /** From the address. */
  readonly id = input.required<string>();

  /** Undefined until the first answer. */
  protected readonly opened = signal<OpenedFailure | undefined>(undefined);
  protected readonly problem = signal<string | undefined>(undefined);
  protected readonly describeCause = describeCause;

  constructor() {
    toObservable(this.id)
      .pipe(
        switchMap((id) => this.load(id)),
        takeUntilDestroyed(),
      )
      .subscribe((opened) => this.opened.set(opened));
  }

  private load(id: string): Observable<OpenedFailure> {
    this.opened.set(undefined);
    this.problem.set(undefined);
    return this.requests.get<OpenedFailure>(`/api/failures/${id}`, this.problem);
  }
}
