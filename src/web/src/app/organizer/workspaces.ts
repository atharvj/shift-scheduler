import { Component, inject, signal } from '@angular/core';
import { FormBuilder, ReactiveFormsModule, Validators } from '@angular/forms';
import { Router, RouterLink } from '@angular/router';
import { Api, problem, Session } from '../api';
import { Topbar } from '../shared/topbar';
import { Organization } from '../types';

@Component({
  imports: [ReactiveFormsModule, RouterLink, Topbar],
  template: `
    <app-topbar />
    <main id="main" tabindex="-1" class="page workspaces">
      <div class="page-heading"><h1>Workspaces</h1><p>Organize schedules for the teams you manage.</p></div>
      @if (error()) { <p class="alert error" role="alert">{{ error() }}</p> }
      <div class="workspace-columns">
        <section class="panel" aria-labelledby="your-workspaces">
          <div class="panel-heading"><h2 id="your-workspaces">Your workspaces</h2></div>
          @if (loading()) { <p role="status">Loading workspaces…</p> }
          @for (organization of organizations(); track organization.id) {
            <a class="workspace-row" [routerLink]="['/organizations', organization.id]">
              <span class="org-icon" aria-hidden="true">{{ organization.name.slice(0, 2).toUpperCase() }}</span>
              <span class="workspace-name">{{ organization.name }} @if (organization.isDemo) { <small>Demo</small> }</span>
              <span aria-hidden="true">→</span>
            </a>
          } @empty { @if (!loading()) { <p class="muted">Create a workspace to start scheduling your team.</p> } }
          <div class="demo-callout">
            <div><h3>Try a sample workspace</h3><p>Synthetic volunteers and shifts for a food pantry.</p></div>
            <button class="btn" type="button" (click)="demo()" [disabled]="busy()">Open demo</button>
          </div>
        </section>
        <section class="panel" aria-labelledby="new-workspace">
          <div class="panel-heading"><h2 id="new-workspace">New workspace</h2></div>
          @if (session.account()?.isGuest) {
            <p class="muted">Sign in with your own account to set up your team.</p>
            <button type="button" class="btn" (click)="session.logout()">Exit demo</button>
          } @else {
          <form class="form-stack" [formGroup]="form" (ngSubmit)="create()">
            <label>Organization name<input formControlName="name" placeholder="e.g. Campus food pantry" required maxlength="120"></label>
            <button class="btn btn-primary" type="submit" [disabled]="form.invalid || busy()">Create organization</button>
          </form>
          <div class="panel-divider"></div>
          <a class="text-link" routerLink="/my-schedule">View my schedule as a member</a>
          }
        </section>
      </div>
    </main>
  `,
})
export class Workspaces {
  private readonly api = inject(Api);
  private readonly router = inject(Router);
  readonly session = inject(Session);
  readonly organizations = signal<Organization[]>([]);
  readonly loading = signal(true);
  readonly busy = signal(false);
  readonly error = signal('');
  readonly form = inject(FormBuilder).nonNullable.group({ name: ['', Validators.required] });

  constructor() {
    void this.api.organizations().then(value => this.organizations.set(value))
      .catch(error => this.error.set(problem(error))).finally(() => this.loading.set(false));
  }

  async create() {
    if (!this.form.valid) return;
    await this.open(() => this.api.createOrganization(this.form.getRawValue().name.trim()));
  }
  async demo() { await this.open(() => this.api.createDemo()); }

  private async open(action: () => Promise<Organization>) {
    this.busy.set(true);
    this.error.set('');
    try {
      const organization = await action();
      await this.router.navigate(['/organizations', organization.id]);
    } catch (error) { this.error.set(problem(error)); }
    finally { this.busy.set(false); }
  }
}
