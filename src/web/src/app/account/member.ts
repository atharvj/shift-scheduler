import { DatePipe } from '@angular/common';
import { Component, inject, signal } from '@angular/core';
import { ActivatedRoute, RouterLink } from '@angular/router';
import { Api, problem } from '../api';
import { WeeklyCalendar } from '../calendar/weekly-calendar';
import { AvailabilityEditor } from '../shared/availability-editor';
import { Topbar } from '../shared/topbar';
import { AvailabilityInput, MemberOrganization, MemberPeriod, Period } from '../types';

@Component({
  imports: [DatePipe, RouterLink, Topbar, WeeklyCalendar, AvailabilityEditor],
  template: `
    <app-topbar context="Member workspace" />
    <main id="main" tabindex="-1" class="page member-page">
      <div class="page-heading"><h1>My schedule</h1><p>Submit availability and see your published shifts.</p></div>
      @if (error()) { <p class="alert error" role="alert">{{ error() }}</p> }
      @if (notice()) { <p class="alert success" role="status">{{ notice() }}</p> }
      @if (loading()) { <p role="status">Loading memberships…</p> }
      @else if (!organizations().length) {
        <section class="panel empty-state">
          <h2>No member workspaces yet</h2><p>Open the invitation link sent by your organizer to join a workspace.</p>
          <a routerLink="/workspaces" class="btn">Go to workspaces</a>
        </section>
      } @else {
        <div class="member-selectors">
          <label>Workspace
            <select [value]="organizationId()" (change)="selectOrganization($any($event.target).value)" [disabled]="busy()">
              @for (org of organizations(); track org.id) { <option [value]="org.id">{{ org.name }}{{ org.isDemo ? ' (demo)' : '' }}</option> }
            </select>
          </label>
          @if (periods().length) {
            <label>Scheduling period
              <select [value]="periodId()" (change)="selectPeriod($any($event.target).value)" [disabled]="busy()">
                @for (period of periods(); track period.id) { <option [value]="period.id">{{ period.name }}</option> }
              </select>
            </label>
          }
        </div>
        @if (data(); as view) {
          <div class="member-tabs segmented" aria-label="Member view">
            <button type="button" [attr.aria-pressed]="tab() === 'schedule'" (click)="tab.set('schedule')">My shifts</button>
            <button type="button" [attr.aria-pressed]="tab() === 'availability'" (click)="tab.set('availability')">Availability</button>
          </div>
          @if (tab() === 'schedule') {
            @if (view.published; as published) {
              <div class="member-tabs"><a class="btn" [href]="'/api/member/organizations/' + organizationId() + '/calendar.ics'" download>Export my calendar</a></div>
              @if (published.assignments.length) {
                <app-weekly-calendar [periodId]="view.period.id" [shifts]="memberShifts(view)"
                  [assignments]="published.assignments" [personal]="true" />
              } @else {
                <section class="panel empty-state"><h2>No shifts assigned</h2><p>The organizer published this period on {{ published.publishedAt | date:'MMM d' }}.</p></section>
              }
            } @else {
              <section class="panel empty-state"><h2>Schedule pending</h2><p>Your shifts appear here after your organizer publishes the schedule.</p>
                <button type="button" class="btn" (click)="tab.set('availability')">Submit availability</button>
              </section>
            }
          } @else {
            <section class="panel availability-panel">
              <h2>My availability</h2>
              <app-availability-editor [availability]="view.availability" [shifts]="view.period.shifts"
                [busy]="busy()" (saved)="save($event)" />
            </section>
          }
        } @else if (!periods().length) {
          <section class="panel empty-state"><h2>No scheduling periods yet</h2><p>Check again after your organizer creates a period.</p></section>
        }
      }
    </main>
  `,
})
export class MemberSchedule {
  private readonly api = inject(Api);
  private readonly requestedOrg = inject(ActivatedRoute).snapshot.queryParamMap.get('organization');
  private request = 0;
  readonly organizations = signal<MemberOrganization[]>([]);
  readonly periods = signal<Period[]>([]);
  readonly organizationId = signal('');
  readonly periodId = signal('');
  readonly data = signal<MemberPeriod | null>(null);
  readonly loading = signal(true);
  readonly busy = signal(false);
  readonly tab = signal<'schedule' | 'availability'>('schedule');
  readonly error = signal('');
  readonly notice = signal('');

  constructor() { void this.initialize(); }

  private async initialize() {
    try {
      const organizations = await this.api.memberOrganizations();
      this.organizations.set(organizations);
      const choice = organizations.find(item => item.id === this.requestedOrg) ?? organizations[0];
      if (choice) await this.selectOrganization(choice.id);
    } catch (error) { this.error.set(problem(error)); }
    finally { this.loading.set(false); }
  }

  async selectOrganization(id: string) {
    this.organizationId.set(id);
    this.periodId.set('');
    this.periods.set([]);
    this.data.set(null);
    this.error.set('');
    this.notice.set('');
    const request = ++this.request;
    try {
      const periods = await this.api.memberPeriods(id);
      if (request !== this.request) return;
      this.periods.set(periods);
      if (periods.length) await this.selectPeriod(periods[0].id);
    } catch (error) { this.error.set(problem(error)); }
  }

  async selectPeriod(id: string) {
    const org = this.organizationId();
    this.periodId.set(id);
    this.data.set(null);
    this.error.set('');
    this.notice.set('');
    const request = ++this.request;
    try {
      const data = await this.api.memberPeriod(org, id);
      if (request === this.request) this.data.set(data);
    } catch (error) { this.error.set(problem(error)); }
  }

  memberShifts(view: MemberPeriod) {
    const assigned = new Set(view.published?.assignments.map(assignment => assignment.shiftId));
    return view.period.shifts.filter(shift => assigned.has(shift.id));
  }

  async save(input: AvailabilityInput) {
    const view = this.data();
    if (!view || this.busy()) return;
    this.busy.set(true);
    this.notice.set('');
    this.error.set('');
    try {
      const availability = await this.api.saveMyAvailability(this.organizationId(), view.period.id, input, view.availability.revision);
      this.data.set({ ...view, availability });
      this.notice.set('Availability saved.');
    } catch (error) { this.error.set(problem(error)); }
    finally { this.busy.set(false); }
  }
}
