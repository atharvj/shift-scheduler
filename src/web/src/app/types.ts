export interface Account {
  username: string;
  isGuest: boolean;
}
export interface Organization {
  id: string;
  name: string;
  isDemo?: boolean;
}
export interface Member {
  id: string;
  name: string;
  roles: string[];
}
export interface Requirement {
  role: string;
  count: number;
}
export interface Shift {
  id: string;
  name: string;
  start: string;
  end: string;
  requirements: Requirement[];
}
export interface Period {
  id: string;
  name: string;
  revision: string;
}
export interface PeriodDetails extends Period {
  shifts: Shift[];
  respondedMemberIds?: string[] | null;
}
export interface Window {
  start: string;
  end: string;
}
export interface Preference {
  shiftId: string;
  points: number;
}
export interface AvailabilityInput {
  windows: Window[];
  preferences: Preference[];
}
export interface Availability extends AvailabilityInput {
  memberId: string;
  revision: string;
  submitted: boolean;
}
export interface JobReceipt {
  id: string;
  state: JobState;
  inputRevision: string;
}
export type JobState = 'queued' | 'running' | 'completed' | 'failed' | 'cancelled';
export type ResultStatus = 'optimal' | 'feasible' | 'infeasible' | 'unknown' | 'invalidInput' | 'incomplete' | 'solverError';
export interface Job extends JobReceipt {
  resultStatus: ResultStatus | null;
  solverStatus: ResultStatus | null;
  source: 'none' | 'greedy' | 'cpSat' | 'manual';
  provenOptimal: boolean;
  diagnostics: { code: string; message: string }[];
  draftUrl: string | null;
}
export interface Assignment {
  memberId: string;
  shiftId: string;
  role: string;
}
export interface ScheduleQuality {
  filledPositions: number;
  requiredPositions: number;
  workloadRangeMinutes: number;
  preferencePoints: number;
}
export interface Draft {
  jobId: string;
  inputRevision: string;
  createdAt: string;
  assignments: Assignment[];
  quality: ScheduleQuality;
  shifts: Shift[];
}
export interface Workload {
  memberId: string;
  name: string;
  assignmentCount: number;
  assignedMinutes: number;
}
export interface Invitation {
  id: string;
  expiresAt: string;
  redeemedAt: string | null;
  revokedAt: string | null;
}
export interface MemberAccess {
  hasAccess: boolean;
  invitations: Invitation[];
}
export interface InvitationLink {
  id: string;
  expiresAt: string;
  path: string;
}
export interface Published {
  id: string;
  jobId: string;
  inputRevision: string;
  publishedAt: string;
  assignments: Assignment[];
  shifts: Shift[];
}
export interface MemberOrganization {
  id: string;
  name: string;
  memberId: string;
  memberName: string;
  isDemo: boolean;
}
export interface MemberPeriod {
  period: PeriodDetails;
  availability: Availability;
  published: Published | null;
}
export interface AssignmentEdit extends Assignment {
  locked: boolean;
}
export interface LockState {
  inputRevision: string;
  assignments: Assignment[];
}
export interface ScheduleRevision {
  jobId: string;
  inputRevision: string;
  createdAt: string;
  source: Job['source'];
  publishedAt: string | null;
}
