import { Component, inject, input, output, signal } from '@angular/core';
import { finalize } from 'rxjs';
import { Requests } from './requests';
import { SignedInUser } from './signed-in-user';

const NO_ANSWER =
  "Redeliver didn't say whether it changed your password. Try to sign in with the new one.";

/** Lets users change their own password. The account panel shows it to those who must do so first. */
@Component({
  selector: 'app-change-password',
  styleUrl: './account.css',
  templateUrl: './change-password.html',
})
export class ChangePassword {
  private readonly requests = inject(Requests);

  /** Says that the password is temporary, so the user has to change it before going on. */
  readonly isRequired = input(false);
  readonly changed = output();

  protected readonly user = inject(SignedInUser).user;
  protected readonly isSending = signal(false);
  protected readonly isChanged = signal(false);
  protected readonly problem = signal<string | undefined>(undefined);

  protected change(
    event: Event,
    form: HTMLFormElement,
    currentPassword: string,
    newPassword: string,
  ): void {
    event.preventDefault();
    this.problem.set(undefined);
    this.isChanged.set(false);
    this.isSending.set(true);
    this.requests
      .post('/api/session/password', { currentPassword, newPassword }, this.problem, {
        noAnswer: NO_ANSWER,
      })
      .pipe(finalize(() => this.isSending.set(false)))
      .subscribe(() => {
        form.reset();
        this.isChanged.set(true);
        this.changed.emit();
      });
  }
}
