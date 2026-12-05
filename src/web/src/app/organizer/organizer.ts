import { DatePipe, DecimalPipe } from '@angular/common';
import { Component, computed, DestroyRef, ElementRef, inject, signal, viewChild } from '@angular/core';
import { takeUntilDestroyed } from '@angular/core/rxjs-interop';
import { FormBuilder, ReactiveFormsModule, Validators } from '@angular/forms';
import { ActivatedRoute, RouterLink } from '@angular/router';
import { exhaustMap, Subscription, takeWhile, timer } from 'rxjs';
import { Api, httpStatus, ifFound, problem } from '../api';
import { localWeekStart, toInstant, toLocalInput } from '../calendar/calendar-model';
import { WeeklyCalendar } from '../calendar/weekly-calendar';
import { AssignmentEditor } from './assignment-editor';
import { AvailabilityEditor } from '../shared/availability-editor';
import { Topbar } from '../shared/topbar';
import {
  Assignment, AssignmentEdit, Availability, AvailabilityInput, Draft, InvitationLink, Job, Member, MemberAccess, Organization,
  Period, PeriodDetails, Published, ScheduleRevision, Shift, Workload,
} from '../types';

type Section = 'schedule' | 'planning' | 'members' | 'availability';
const activeJob = (job: Job) => job.state === 'queued' || job.state === 'running';

@Component({
  imports: [DatePipe, DecimalPipe, ReactiveFormsModule, RouterLink, Topbar, WeeklyCalendar, AvailabilityEditor, AssignmentEditor],
  templateUrl: './organizer.html',
})
export class Organizer {
  private readonly api = inject(Api);
  private readonly destroy = inject(DestroyRef);
  private readonly fb = inject(FormBuilder).nonNullable;
  private readonly id = inject(ActivatedRoute).snapshot.paramMap.get('id')!;
  private polling?: Subscription;
  private request = 0;
  private availabilityRequest = 0;

  readonly calendarUrl = `/api/organizations/${this.id}/calendar.ics`;
  readonly organization = signal<Organization | null>(null);
  readonly periods = signal<Period[]>([]);
  readonly members = signal<Member[]>([]);
  readonly period = signal<PeriodDetails | null>(null);
  readonly periodId = signal('');
  readonly section = signal<Section>('schedule');
  readonly job = signal<Job | null>(null);
  readonly draft = signal<Draft | null>(null);
  readonly editing = signal(false);
  readonly editingShift = signal<string | null>(null);
  readonly showPublished = signal(false);
  readonly shiftBeingEdited = signal<Shift | null>(null);
  readonly shiftError = signal('');
  private readonly shiftDialog = viewChild<ElementRef<HTMLDialogElement>>('shiftDialog');
  private readonly calendar = viewChild(WeeklyCalendar);
  readonly locks = signal<Assignment[]>([]);
  readonly revisions = signal<ScheduleRevision[]>([]);
  readonly moreRevisions = signal(false);
  readonly preview = signal<Draft | null>(null);
  readonly published = signal<Published | null>(null);
  readonly workload = signal<Workload[]>([]);
  readonly busy = signal(false);
  readonly loading = signal(true);
  readonly periodLoading = signal(false);
  readonly error = signal('');
  readonly notice = signal('');
  readonly invitedMember = signal<Member | null>(null);
  readonly access = signal<MemberAccess | null>(null);
  readonly invitation = signal<InvitationLink | null>(null);
  readonly availabilityMember = signal('');
  readonly availability = signal<Availability | null>(null);
  readonly modes: { id: Section; label: string }[] = [
    { id: 'schedule', label: 'Schedule' },
    { id: 'planning', label: 'Periods' },
    { id: 'members', label: 'Members' },
    { id: 'availability', label: 'Availability' },
  ];

  readonly periodForm = this.fb.group({ name: ['', Validators.required] });
  readonly memberForm = this.fb.group({ name: ['', Validators.required], roles: [''] });
  readonly requirements = this.fb.array([this.requirement()]);
  readonly shiftForm = this.fb.group({
    name: ['', Validators.required], start: ['', Validators.required], end: ['', Validators.required],
    requirements: this.requirements,
  });
  readonly solverBudget = this.fb.control(1500, [Validators.min(10), Validators.max(30000)]);
  readonly names = computed(() => Object.fromEntries(this.members().map(member => [member.id, member.name])));
  readonly shares = computed(() => Math.max(1, ...this.workload().map(row => row.assignedMinutes)));
  readonly currentDraft = computed(() => {
    const draft = this.draft();
    return draft?.inputRevision === this.period()?.revision ? draft : null;
  });
  readonly isRunning = computed(() => { const job = this.job(); return !!job && activeJob(job); });
  readonly jobForPeriod = computed(() => this.job()?.inputRevision === this.period()?.revision ? this.job() : null);
  readonly publicationIsCurrent = computed(() => !!this.published() &&
    this.currentDraft()?.jobId === this.published()?.jobId);
  readonly viewingPublication = computed(() => !this.preview() && (this.showPublished() || this.publicationIsCurrent()));
  readonly selectedAssignments = computed(() => this.preview()?.assignments ??
    (this.viewingPublication() ? this.published()?.assignments : this.currentDraft()?.assignments) ?? []);
  readonly visibleShifts = computed(() => this.preview()?.shifts ??
    (this.viewingPublication() ? this.published()?.shifts : this.period()?.shifts) ?? []);
  readonly selectedCoverage = computed(() => ({
    filled: this.selectedAssignments().length,
    required: this.visibleShifts().reduce((total, shift) => total + shift.requirements.reduce((sum, item) => sum + item.count, 0), 0),
  }));
  readonly roleSuggestions = computed(() => [...new Set([
    ...this.members().flatMap(member => member.roles),
    ...(this.period()?.shifts.flatMap(shift => shift.requirements.map(requirement => requirement.role)) ?? []),
  ])].sort());
  readonly availabilityResponses = computed(() => new Set(this.period()?.respondedMemberIds ?? []));
  readonly sortedWorkload = computed(() => [...this.workload()].sort((a, b) => b.assignedMinutes - a.assignedMinutes || a.name.localeCompare(b.name)));
  readonly invitationUrl = computed(() => {
    const invitation = this.invitation();
    return invitation ? new URL(invitation.path, window.location.origin).href : '';
  });

  constructor() { void this.initialize(); }

  private async initialize() {
    try {
      const [organization, periods, members] = await Promise.all([
        this.api.organization(this.id), this.api.periods(this.id), this.api.members(this.id),
      ]);
      this.organization.set(organization);
      this.periods.set(periods);
      this.members.set(members);
      if (periods.length) await this.selectPeriod(periods[0].id);
      else this.section.set('planning');
    } catch (error) { this.error.set(problem(error)); }
    finally { this.loading.set(false); }
  }

  selectSection(section: Section) {
    this.section.set(section);
    this.error.set('');
    this.notice.set('');
    if (section === 'schedule' && this.periodId()) void this.refreshPeriod().catch(error => this.error.set(problem(error)));
    if (section === 'availability' && !this.availability() && this.members().length) {
      void this.selectAvailability(this.members()[0].id);
    }
  }

  async selectPeriod(id: string) {
    this.polling?.unsubscribe();
    this.periodId.set(id);
    this.periodLoading.set(true);
    this.period.set(null);
    this.job.set(null);
    this.draft.set(null);
    this.editing.set(false);
    this.preview.set(null);
    this.showPublished.set(false);
    this.locks.set([]);
    this.revisions.set([]);
    this.moreRevisions.set(false);
    this.published.set(null);
    this.workload.set([]);
    this.availability.set(null);
    this.notice.set('');
    this.error.set('');
    try {
      await this.refreshPeriod();
      if (this.availabilityMember()) await this.selectAvailability(this.availabilityMember());
    } catch (error) { this.error.set(problem(error)); }
    finally { if (id === this.periodId()) this.periodLoading.set(false); }
  }

  async refreshPeriod(loadJob = true) {
    const id = this.periodId();
    if (!id) return;
    const request = ++this.request;
    const [period, draft, published, jobs, locked, revisions] = await Promise.all([
      this.api.period(this.id, id), ifFound(this.api.draft(this.id, id)),
      ifFound(this.api.published(this.id, id)), loadJob ? this.api.latestJobs(this.id, id) : Promise.resolve([]),
      this.api.locks(this.id, id), this.api.revisions(this.id, id),
    ]);
    if (request !== this.request || id !== this.periodId()) return;
    this.period.set(period);
    this.draft.set(draft?.inputRevision === period.revision ? draft : null);
    this.published.set(published);
    this.locks.set(locked.inputRevision === period.revision ? locked.assignments : []);
    this.revisions.set(revisions);
    this.moreRevisions.set(revisions.length === 20);
    this.workload.set([]);
    if (this.currentDraft()) {
      const workload = await ifFound(this.api.workload(this.id, id));
      if (request === this.request && id === this.periodId()) this.workload.set(workload ?? []);
    }
    if (loadJob && jobs[0] && request === this.request && id === this.periodId()) this.watch(jobs[0].id, jobs[0].state === 'queued' || jobs[0].state === 'running');
  }

  async createPeriod() {
    if (this.periodForm.invalid) return;
    await this.action(async () => {
      const period = await this.api.createPeriod(this.id, this.periodForm.getRawValue().name.trim());
      this.periods.update(periods => [...periods, period]);
      this.periodForm.reset();
      await this.selectPeriod(period.id);
      this.section.set('schedule');
      this.notice.set('Period created. Add the first shift to get started.');
    });
  }

  private requirement(role = '', count = 1) {
    return this.fb.group({ role: [role, Validators.required], count: [count, [Validators.min(1), Validators.max(250)]] });
  }
  addRequirement() { this.requirements.push(this.requirement()); }

  openShiftEditor(shift: Shift | null = null, day = this.calendar()?.start() ?? localWeekStart(new Date())) {
    const dialog = this.shiftDialog()?.nativeElement;
    if (!dialog || !this.period() || this.busy()) return;
    this.shiftBeingEdited.set(shift);
    this.shiftError.set('');
    const start = new Date(day);
    start.setHours(9, 0, 0, 0);
    const end = new Date(start);
    end.setHours(10);
    this.requirements.clear();
    this.shiftForm.reset({ name: shift?.name ?? '', start: toLocalInput(shift?.start ?? start), end: toLocalInput(shift?.end ?? end) });
    const initialRole = this.roleSuggestions().length === 1 ? this.roleSuggestions()[0] : '';
    for (const item of shift?.requirements ?? [{ role: initialRole, count: 1 }]) {
      this.requirements.push(this.requirement(item.role, item.count));
    }
    dialog.showModal();
  }

  closeShiftEditor() { this.shiftDialog()?.nativeElement.close(); }

  async saveShift() {
    const period = this.period();
    if (!period || this.shiftForm.invalid || this.busy()) return;
    const shift = this.shiftBeingEdited();
    const input = this.shiftForm.getRawValue();
    const start = toInstant(input.start);
    const end = toInstant(input.end);
    if (!start || !end || start >= end) {
      this.shiftError.set('Choose a valid end time after the start time.');
      return;
    }
    const values = {
      name: input.name.trim(), start, end, requirements: input.requirements.map(row => ({ ...row, role: row.role.trim().toLowerCase() })),
    };
    this.busy.set(true);
    this.notice.set('');
    this.shiftError.set('');
    try {
      const saved = shift ? await this.api.updateShift(this.id, period.id, shift.id, values, period.revision) :
        await this.api.addShift(this.id, period.id, values, period.revision);
      this.closeShiftEditor();
      this.showPublished.set(false);
      this.preview.set(null);
      this.notice.set(shift ? 'Shift updated. Generate a draft to share the changes.' : 'Shift added.');
      await this.refreshPeriod();
      this.calendar()?.showDate(saved.start);
    } catch (error) {
      if (this.shiftDialog()?.nativeElement.open) this.shiftError.set(problem(error));
      else this.error.set(problem(error));
      if (httpStatus(error) === 412) await this.refreshPeriod().catch(() => undefined);
    } finally { this.busy.set(false); }
  }

  async registerMember() {
    if (this.memberForm.invalid) return;
    await this.action(async () => {
      const values = this.memberForm.getRawValue();
      const roles = [...new Set(values.roles.split(',').map(role => role.trim().toLowerCase()).filter(Boolean))];
      const member = await this.api.registerMember(this.id, values.name.trim(), roles);
      this.members.update(members => [...members, member]);
      this.memberForm.reset();
      this.invitedMember.set(member);
      this.access.set({ hasAccess: false, invitations: [] });
      this.invitation.set(null);
      this.notice.set(`${member.name} added. Create a link to invite them.`);
    });
  }

  async manageInvite(member: Member) {
    this.invitedMember.set(member);
    this.invitation.set(null);
    this.access.set(null);
    await this.action(async () => {
      const access = await this.api.memberAccess(this.id, member.id);
      if (this.invitedMember()?.id === member.id) this.access.set(access);
    });
  }

  async issueInvitation() {
    const member = this.invitedMember();
    if (!member) return;
    await this.action(async () => {
      const invitation = await this.api.issueInvite(this.id, member.id);
      this.access.set(await this.api.memberAccess(this.id, member.id));
      this.invitation.set(invitation);
    });
  }

  async copyInvite() {
    await this.action(async () => {
      await navigator.clipboard.writeText(this.invitationUrl());
      this.notice.set('Invitation link copied.');
    });
  }

  async revokeInvite(id: string) {
    const member = this.invitedMember();
    if (!member) return;
    await this.action(async () => {
      await this.api.revokeInvite(this.id, member.id, id);
      this.access.set(await this.api.memberAccess(this.id, member.id));
      if (this.invitation()?.id === id) this.invitation.set(null);
      this.notice.set('Invitation revoked.');
    });
  }

  async revokeAccess() {
    const member = this.invitedMember();
    if (!member || !window.confirm(`Revoke workspace access for ${member.name}?`)) return;
    await this.action(async () => {
      await this.api.revokeAccess(this.id, member.id);
      this.access.set(await this.api.memberAccess(this.id, member.id));
      this.invitation.set(null);
      this.notice.set('Workspace access revoked.');
    });
  }

  async selectAvailability(member: string) {
    this.availabilityMember.set(member);
    const period = this.period();
    const request = ++this.availabilityRequest;
    if (!period || !member) return;
    this.availability.set(null);
    try {
      const data = await ifFound(this.api.availability(this.id, period.id, member));
      if (request === this.availabilityRequest && period.id === this.periodId()) {
        this.availability.set(data ?? { memberId: member, windows: [], preferences: [], submitted: false, revision: period.revision });
      }
    } catch (error) { this.error.set(problem(error)); }
  }

  async saveAvailability(input: AvailabilityInput) {
    const period = this.period();
    const availability = this.availability();
    if (!period || !availability) return;
    await this.action(async () => {
      this.availability.set(await this.api.saveAvailability(this.id, period.id, availability.memberId, input, availability.revision));
      await this.refreshPeriod();
      this.notice.set('Availability saved. Generate a new draft before publishing changes.');
    });
  }

  beginEditing(shiftId: string | null = null) {
    this.editingShift.set(shiftId);
    this.preview.set(null);
    this.showPublished.set(false);
    this.error.set('');
    this.notice.set('');
    this.editing.set(true);
  }

  async saveDraft(assignments: AssignmentEdit[]) {
    const period = this.period();
    if (!period) return;
    await this.action(async () => {
      await this.api.saveDraft(this.id, period.id, this.currentDraft()?.jobId ?? null, assignments, period.revision);
      this.editing.set(false);
      await this.refreshPeriod();
      this.notice.set('Manual draft saved. Publish it when you’re ready to share the changes.');
    });
  }

  async releaseLock(assignment: Assignment) {
    const period = this.period();
    if (!period) return;
    await this.action(async () => {
      await this.api.unlock(this.id, period.id, assignment.shiftId, assignment.memberId, period.revision);
      this.editing.set(false);
      this.preview.set(null);
      await this.refreshPeriod();
      this.notice.set('Assignment unlocked. Generate a draft or assign the shifts manually.');
    });
  }

  async reviewRevision(jobId: string) {
    const id = this.periodId();
    await this.action(async () => {
      const draft = await this.api.revision(this.id, id, jobId);
      if (id !== this.periodId()) return;
      this.editing.set(false);
      this.preview.set(draft);
    });
  }

  async loadMoreRevisions() {
    const id = this.periodId();
    await this.action(async () => {
      const rows = await this.api.revisions(this.id, id, this.revisions().length);
      if (id !== this.periodId()) return;
      this.revisions.update(previous => [...previous, ...rows]);
      this.moreRevisions.set(rows.length === 20);
    });
  }

  revisionSource(source: ScheduleRevision['source']) {
    return { manual: 'Manual draft', greedy: 'Greedy fallback', cpSat: 'Solver draft', none: 'Draft' }[source];
  }

  async generate() {
    const period = this.period();
    if (!period || this.solverBudget.invalid || this.isRunning()) return;
    await this.action(async () => {
      this.showPublished.set(false);
      const job = await this.api.enqueue(this.id, period.id, period.revision, this.solverBudget.value);
      this.notice.set('Scheduling job queued.');
      this.watch(job.id, true);
    });
  }

  private watch(id: string, refreshWhenFinished: boolean) {
    this.polling?.unsubscribe();
    const periodId = this.periodId();
    this.polling = timer(0, 600).pipe(
      exhaustMap(() => this.api.job$(this.id, periodId, id)),
      takeWhile(activeJob, true),
      takeUntilDestroyed(this.destroy),
    ).subscribe({
      next: job => {
        if (periodId !== this.periodId()) return;
        this.job.set(job);
        if (refreshWhenFinished && !activeJob(job)) {
          this.notice.set(job.resultStatus === 'optimal' || job.resultStatus === 'feasible' ? 'Draft validated and ready to review.' : '');
          void this.refreshPeriod(false).catch(error => this.error.set(problem(error)));
        }
      },
      error: error => this.error.set(problem(error)),
    });
  }

  async cancelJob() {
    const job = this.job();
    if (!job || !activeJob(job)) return;
    await this.action(async () => { await this.api.cancel(this.id, this.periodId(), job.id); });
  }

  async publish() {
    const draft = this.currentDraft();
    if (!draft || this.preview() || this.editing()) return;
    await this.action(async () => {
      this.published.set(await this.api.publish(this.id, this.periodId(), draft.jobId, draft.inputRevision));
      this.notice.set('Schedule published. Members can now see their assignments.');
    });
  }

  diagnosis(message: string) {
    for (const shift of this.period()?.shifts ?? []) message = message.replaceAll(shift.id, shift.name);
    for (const member of this.members()) message = message.replaceAll(member.id, member.name);
    return message;
  }

  resultLabel(job?: Job | null) {
    if (!job) return 'Awaiting generation';
    if (job.state === 'queued') return 'Queued';
    if (job.state === 'running') return 'Generating';
    if (job.state === 'cancelled') return 'Cancelled';
    if (job.state === 'failed') return 'Failed';
    if (job.resultStatus === 'optimal') return 'Optimal';
    if (job.resultStatus === 'feasible') return job.source === 'manual' ? (this.publicationIsCurrent() ? 'Manual edits' : 'Manual draft') : 'Feasible';
    if (job.resultStatus === 'infeasible') return 'Infeasible';
    if (job.resultStatus === 'unknown') return 'Timed out';
    return 'Completed';
  }

  private async action(run: () => Promise<void>) {
    if (this.busy()) return;
    this.busy.set(true);
    this.notice.set('');
    this.error.set('');
    try { await run(); }
    catch (error) {
      this.error.set(this.diagnosis(problem(error)));
      if (httpStatus(error) === 412) {
        await this.refreshPeriod().catch(() => undefined);
        if (this.availabilityMember()) await this.selectAvailability(this.availabilityMember());
      }
    } finally { this.busy.set(false); }
  }
}
