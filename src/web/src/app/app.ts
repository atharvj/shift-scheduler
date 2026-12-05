import { DOCUMENT, Component, inject } from '@angular/core';
import { RouterOutlet } from '@angular/router';

@Component({
  selector: 'app-root',
  imports: [RouterOutlet],
  template: '<a class="skip" href="#main" (click)="skipToContent($event)">Skip to content</a><router-outlet />',
})
export class App {
  private readonly document = inject(DOCUMENT);

  skipToContent(event: MouseEvent) {
    event.preventDefault();
    this.document.getElementById('main')?.focus();
  }
}
