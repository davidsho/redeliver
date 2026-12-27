import { Component, inject } from '@angular/core';
import { MessageEditor } from './message-editor';
import { SignedInUser } from './signed-in-user';

/** Lets a Publisher send a message that never existed, such as one that a service should have published. */
@Component({
  selector: 'app-new-message',
  imports: [MessageEditor],
  styleUrl: './new-message.css',
  templateUrl: './new-message.html',
})
export class NewMessage {
  protected readonly canEditAndSend = inject(SignedInUser).canEditAndSend;
}
