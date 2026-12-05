import { Component, inject, input, signal } from '@angular/core';
import { RouterLink } from '@angular/router';
import { problem, Session } from '../api';

@Component({
  selector: 'app-topbar',
  imports: [RouterLink],
  template: `
    <header class="topbar">
      <a class="brand" routerLink="/workspaces" aria-label="Shift Scheduler workspaces">
        <span class="brand-icon" aria-hidden="true"><i></i><i></i><i></i><i></i></span>
        <span>Shift Scheduler</span>
      </a>
      @if (context()) { <span class="topbar-context">{{ context() }}</span> }
      <nav class="account-nav" aria-label="Account">
        @if (!memberPage() && !session.account()?.isGuest) { <a routerLink="/my-schedule">My schedule</a> }
        <button class="btn btn-ghost btn-small" type="button" (click)="signOut()">{{ session.account()?.isGuest ? 'Exit demo' : 'Sign out' }}</button>
      </nav>
    </header>
    @if (error()) { <p class="alert error page-alert" role="alert">{{ error() }}</p> }
  `,
})
export class Topbar {
  readonly session = inject(Session);
  readonly context = input('');
  readonly memberPage = input(false);
  readonly error = signal('');
  async signOut() {
    try { await this.session.logout(); }
    catch (error) { this.error.set(problem(error)); }
  }
}
