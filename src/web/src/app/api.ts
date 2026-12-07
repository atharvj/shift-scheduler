import { HttpClient, HttpErrorResponse } from '@angular/common/http';
import { inject, Injectable, signal } from '@angular/core';
import { Router } from '@angular/router';
import { firstValueFrom } from 'rxjs';
import type { CapacityReport, CapacityStudy } from './organizer/capacity-data';
import {
  Account, AssignmentEdit, Availability, AvailabilityInput, Draft, InvitationLink, Job, JobReceipt, LockState,
  Member, MemberAccess, MemberOrganization, MemberPeriod, Organization, Period, PeriodDetails,
  Published, ScheduleRevision, Shift, Workload,
} from './types';

@Injectable({ providedIn: 'root' })
export class Api {
  private readonly http = inject(HttpClient);

  get<T>(path: string) { return firstValueFrom(this.http.get<T>(path)); }
  post<T>(path: string, body: unknown, revision?: string) {
    return firstValueFrom(this.http.post<T>(path, body, this.options(revision)));
  }
  put<T>(path: string, body: unknown, revision: string) {
    return firstValueFrom(this.http.put<T>(path, body, this.options(revision)));
  }
  delete(path: string) { return firstValueFrom(this.http.delete<void>(path)); }

  private options(revision?: string) {
    return revision ? { headers: { 'If-Match': `"${revision}"` } } : {};
  }

  readonly organizations = () => this.get<Organization[]>('/api/organizations?limit=100');
  createOrganization(name: string) { return this.post<Organization>('/api/organizations', { name }); }
  createDemo() { return this.post<Organization>('/api/organizations/demo', {}); }

  capacity(id: string) { return this.get<CapacityStudy>(`${this.orgPath(id)}/capacity`); }
  runCapacity$(id: string, study: CapacityStudy) { return this.http.post<CapacityReport>(`${this.orgPath(id)}/capacity`, study); }

  organization(id: string) { return this.get<Organization>(this.orgPath(id)); }
  members(id: string) { return this.get<Member[]>(`${this.orgPath(id)}/members?limit=100`); }
  registerMember(id: string, name: string, roles: string[]) {
    return this.post<Member>(`${this.orgPath(id)}/members`, { name, roles });
  }
  memberAccess(id: string, member: string) { return this.get<MemberAccess>(`${this.orgPath(id)}/members/${member}/access`); }
  issueInvite(id: string, member: string) {
    return this.post<InvitationLink>(`${this.orgPath(id)}/members/${member}/invitations`, {});
  }
  revokeInvite(id: string, member: string, invite: string) {
    return this.delete(`${this.orgPath(id)}/members/${member}/invitations/${invite}`);
  }
  revokeAccess(id: string, member: string) {
    return this.delete(`${this.orgPath(id)}/members/${member}/access`);
  }
  redeemInvite(token: string) { return this.post<MemberOrganization>('/api/member/invitations/redeem', { token }); }

  periods(id: string) { return this.get<Period[]>(`${this.orgPath(id)}/periods?limit=100`); }
  createPeriod(id: string, name: string) { return this.post<Period>(`${this.orgPath(id)}/periods`, { name }); }
  period(id: string, period: string) { return this.get<PeriodDetails>(this.periodPath(id, period)); }
  addShift(id: string, period: string, shift: Omit<Shift, 'id'>, revision: string) {
    return this.post<Shift>(`${this.periodPath(id, period)}/shifts`, shift, revision);
  }
  updateShift(id: string, period: string, shiftId: string, shift: Omit<Shift, 'id'>, revision: string) {
    return this.put<Shift>(`${this.periodPath(id, period)}/shifts/${shiftId}`, shift, revision);
  }
  availability(id: string, period: string, member: string) {
    return this.get<Availability>(`${this.periodPath(id, period)}/members/${member}/availability`);
  }
  saveAvailability(id: string, period: string, member: string, input: AvailabilityInput, revision: string) {
    return this.put<Availability>(`${this.periodPath(id, period)}/members/${member}/availability`, input, revision);
  }

  latestJobs(id: string, period: string) { return this.get<JobReceipt[]>(`${this.periodPath(id, period)}/jobs?limit=1`); }
  enqueue(id: string, period: string, revision: string, budgetMilliseconds: number) {
    return this.post<JobReceipt>(`${this.periodPath(id, period)}/jobs`, { budgetMilliseconds }, revision);
  }
  job$(id: string, period: string, job: string) {
    return this.http.get<Job>(`${this.periodPath(id, period)}/jobs/${job}`);
  }
  cancel(id: string, period: string, job: string) {
    return this.post<void>(`${this.periodPath(id, period)}/jobs/${job}/cancel`, {});
  }
  locks(id: string, period: string) { return this.get<LockState>(`${this.periodPath(id, period)}/locks`); }
  unlock(id: string, period: string, shiftId: string, memberId: string, revision: string) {
    return firstValueFrom(this.http.delete<void>(
      `${this.periodPath(id, period)}/locks/${shiftId}/${memberId}`, this.options(revision)));
  }
  revisions(id: string, period: string, offset = 0) {
    return this.get<ScheduleRevision[]>(`${this.periodPath(id, period)}/revisions?offset=${offset}&limit=20`);
  }
  revision(id: string, period: string, jobId: string) {
    return this.get<Draft>(`${this.periodPath(id, period)}/revisions/${jobId}`);
  }
  saveDraft(id: string, period: string, baseJobId: string | null, assignments: AssignmentEdit[], revision: string) {
    return this.put<Draft>(`${this.periodPath(id, period)}/draft`, { baseJobId, assignments }, revision);
  }
  draft(id: string, period: string) { return this.get<Draft>(`${this.periodPath(id, period)}/draft`); }
  workload(id: string, period: string) { return this.get<Workload[]>(`${this.periodPath(id, period)}/draft/workload`); }
  published(id: string, period: string) { return this.get<Published>(`${this.periodPath(id, period)}/published`); }
  publish(id: string, period: string, jobId: string, revision: string) {
    return this.post<Published>(`${this.periodPath(id, period)}/publish`, { jobId }, revision);
  }

  memberOrganizations() { return this.get<MemberOrganization[]>('/api/member/organizations'); }
  memberPeriods(id: string) { return this.get<Period[]>(`/api/member/organizations/${id}/periods`); }
  memberPeriod(id: string, period: string) {
    return this.get<MemberPeriod>(`/api/member/organizations/${id}/periods/${period}`);
  }
  saveMyAvailability(id: string, period: string, input: AvailabilityInput, revision: string) {
    return this.put<Availability>(`/api/member/organizations/${id}/periods/${period}/availability`, input, revision);
  }

  private orgPath(id: string) { return `/api/organizations/${id}`; }
  private periodPath(id: string, period: string) { return `${this.orgPath(id)}/periods/${period}`; }
}

@Injectable({ providedIn: 'root' })
export class Session {
  private readonly api = inject(Api);
  private readonly router = inject(Router);
  readonly account = signal<Account | null>(null);

  async restore() {
    try {
      const account = await this.api.get<Account>('/api/auth/session');
      this.account.set(account);
      return account;
    } catch (error) {
      if (httpStatus(error) !== 401) throw error;
      this.account.set(null);
      return null;
    }
  }

  async demoAvailable() {
    return (await ifFound(this.api.get<void>('/api/auth/demo').then(() => true))) === true;
  }

  async openDemo() {
    await this.api.get('/api/auth/csrf');
    const account = await this.api.post<Account>('/api/auth/demo', {});
    await this.api.get('/api/auth/csrf');
    this.account.set(account);
    return this.api.createDemo();
  }

  async authenticate(mode: 'login' | 'register', username: string, password: string) {
    await this.api.get('/api/auth/csrf');
    const account = await this.api.post<Account>(`/api/auth/${mode}`, { username, password });
    await this.api.get('/api/auth/csrf');
    this.account.set(account);
  }

  async logout() {
    await this.api.get('/api/auth/csrf');
    await this.api.post('/api/auth/logout', {});
    this.account.set(null);
    await this.router.navigateByUrl('/signin');
  }
}

export function httpStatus(error: unknown): number | undefined {
  return error instanceof HttpErrorResponse ? error.status : undefined;
}

export function problem(error: unknown): string {
  if (!(error instanceof HttpErrorResponse)) return 'Something went wrong. Please try again.';
  if (error.status === 0) return 'The server is unavailable. Check your connection and try again.';
  if (error.status === 401) return 'Sign in again to continue.';
  const fields = error.error?.errors as Record<string, string[]> | undefined;
  return fields ? Object.values(fields).flat().join(' ') :
    error.error?.detail ?? error.error?.title ?? 'The request could not be completed.';
}

export async function ifFound<T>(request: Promise<T>): Promise<T | null> {
  try { return await request; }
  catch (error) { if (httpStatus(error) === 404) return null; throw error; }
}
