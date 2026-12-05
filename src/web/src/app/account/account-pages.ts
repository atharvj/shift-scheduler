import { Location } from '@angular/common';
import { Component, inject, signal } from '@angular/core';
import { ActivatedRoute, Router, RouterLink } from '@angular/router';
import { Api, problem, Session } from '../api';
import { AuthForm } from './auth-form';

@Component({
  imports: [AuthForm],
  template: `
    <main class="auth-page" id="main" tabindex="-1">
      <div class="auth-entry">
        <section class="welcome">
          <div class="brand"><span class="brand-icon" aria-hidden="true"><i></i><i></i><i></i><i></i></span>Shift Scheduler</div>
          <h1>Turn team availability into a staffed week.</h1>
          <p>Plan volunteer shifts, find coverage gaps, and publish one schedule everyone can use.</p>
          @if (demoAvailable()) {
            <button type="button" class="btn btn-primary" [disabled]="busy()" (click)="demo()">{{ busy() ? 'Opening demo…' : 'Open demo' }}</button>
            <small>Try a sample food pantry with synthetic shifts and volunteers.</small>
          }
          @if (error()) { <p class="alert error" role="alert">{{ error() }}</p> }
        </section>
        <section class="auth-card"><app-auth-form (authenticated)="openWorkspaces()" /></section>
      </div>
    </main>
  `,
})
export class SignInPage {
  private readonly router = inject(Router);
  private readonly session = inject(Session);
  readonly demoAvailable = signal(false);
  readonly busy = signal(false);
  readonly error = signal('');

  constructor() {
    void this.session.demoAvailable().then(value => this.demoAvailable.set(value)).catch(() => this.demoAvailable.set(false));
  }

  async demo() {
    this.busy.set(true);
    this.error.set('');
    try {
      const workspace = await this.session.openDemo();
      await this.router.navigate(['/organizations', workspace.id]);
    } catch (error) { this.error.set(problem(error)); }
    finally { this.busy.set(false); }
  }

  openWorkspaces() { return this.router.navigateByUrl('/workspaces'); }
}

@Component({
  imports: [AuthForm, RouterLink],
  template: `
    <main class="auth-page" id="main" tabindex="-1">
      <div class="auth-card">
        <div class="brand"><span class="brand-icon" aria-hidden="true"><i></i><i></i><i></i><i></i></span>Shift Scheduler</div>
        @if (!token) {
          <h1>Invitation needed</h1>
          <p>Open the complete invitation link from your organizer.</p>
          <a routerLink="/my-schedule" class="btn">Go to my schedule</a>
        } @else if (loading()) {
          <p role="status">Checking your session…</p>
        } @else if (!session.account()) {
          <p class="auth-intro">Sign in or create an account to accept your invitation.</p>
          <app-auth-form />
        } @else {
          <h1>Accept your invitation</h1>
          <p>Join the workspace to submit your availability and view published shifts.</p>
          @if (error()) { <p class="alert error" role="alert">{{ error() }}</p> }
          <button type="button" class="btn btn-primary" (click)="accept()" [disabled]="busy()">Accept invitation</button>
        }
      </div>
    </main>
  `,
})
export class InvitePage {
  private readonly api = inject(Api);
  private readonly router = inject(Router);
  readonly session = inject(Session);
  readonly token = inject(ActivatedRoute).snapshot.fragment ?? '';
  readonly loading = signal(true);
  readonly busy = signal(false);
  readonly error = signal('');

  constructor() {
    if (this.token) inject(Location).replaceState('/invite');
    void this.session.restore().catch(error => this.error.set(problem(error))).finally(() => this.loading.set(false));
  }

  async accept() {
    this.busy.set(true);
    this.error.set('');
    try {
      const organization = await this.api.redeemInvite(this.token);
      await this.router.navigate(['/my-schedule'], { queryParams: { organization: organization.id } });
    } catch (error) { this.error.set(problem(error)); }
    finally { this.busy.set(false); }
  }
}
