import { DatePipe } from '@angular/common';
import { afterNextRender, Component, computed, effect, ElementRef, inject, input, output, signal, viewChild } from '@angular/core';
import { FormBuilder, FormControl, ReactiveFormsModule } from '@angular/forms';
import { Assignment, AssignmentEdit, Member, Shift } from '../types';

interface Position {
  title: string;
  role: string;
  candidates: Member[];
  previousLock: boolean;
  member: FormControl<string>;
  locked: FormControl<boolean>;
}
interface ShiftPositions {
  shift: Shift;
  positions: Position[];
}

@Component({
  selector: 'app-assignment-editor',
  imports: [DatePipe, ReactiveFormsModule],
  template: `
    <section #editor tabindex="-1" class="panel edit-assignment-panel" aria-labelledby="assignments-title">
      <div class="section-heading">
        <h2 id="assignments-title">{{ shiftId() ? 'Edit this shift’s assignments' : 'Edit assignments' }}</h2>
        <button type="button" class="btn btn-small" [disabled]="busy()" (click)="cancelled.emit()">Cancel editing</button>
      </div>
      <p class="muted">Assign a member to every position. Locked assignments carry into the next generated draft.</p>
      @if (error()) { <p class="alert error" role="alert">{{ error() }}</p> }
      <form class="form-stack" (submit)="save($event)">
        @for (group of visibleGroups(); track group.shift.id) {
          <fieldset class="assignment-group">
            <legend>{{ group.shift.name }}</legend>
            <small class="muted">{{ group.shift.start | date:'EEE, MMM d, h:mm a' }} – {{ group.shift.end | date:'shortTime' }}</small>
            @for (position of group.positions; track $index) {
              <div class="assignment-row">
                <label>{{ position.title }}
                  <select [formControl]="position.member" [attr.aria-label]="group.shift.name + ' · ' + position.title">
                    <option value="">Choose a member</option>
                    @for (member of position.candidates; track member.id) { <option [value]="member.id">{{ member.name }}</option> }
                  </select>
                </label>
                <label class="lock-toggle"><input type="checkbox" [formControl]="position.locked"
                  [attr.aria-label]="'Lock ' + group.shift.name + ' · ' + position.title">Lock</label>
              </div>
              @if (position.previousLock) {
                <small class="muted">Save the unlock before changing this member.</small>
              }
            }
          </fieldset>
        }
        <button class="btn btn-primary" [disabled]="busy()" type="submit">{{ busy() ? 'Saving…' : 'Save draft revision' }}</button>
      </form>
    </section>
  `,
})
export class AssignmentEditor {
  private readonly fb = inject(FormBuilder).nonNullable;
  readonly shifts = input.required<Shift[]>();
  readonly shiftId = input<string | null>(null);
  private readonly editor = viewChild<ElementRef<HTMLElement>>('editor');
  readonly members = input.required<Member[]>();
  readonly original = input.required<Assignment[]>();
  readonly locks = input.required<Assignment[]>();
  readonly busy = input(false);
  readonly saved = output<AssignmentEdit[]>();
  readonly cancelled = output<void>();
  readonly error = signal('');
  readonly groups = signal<ShiftPositions[]>([]);
  readonly visibleGroups = computed(() => this.groups().filter(group => !this.shiftId() || group.shift.id === this.shiftId()));

  constructor() {
    afterNextRender(() => this.editor()?.nativeElement.focus());
    effect(() => {
      const locks = this.locks();
      const source = this.original();
      const members = this.members();
      this.groups.set(this.shifts().map(shift => ({
        shift,
        positions: shift.requirements.flatMap(requirement => {
          const required = members.filter(member => member.roles.includes(requirement.role));
          const matches = (row: Assignment) => row.shiftId === shift.id && row.role === requirement.role;
          const pinned = locks.filter(matches).map(row => row.memberId);
          const assigned = source.filter(matches).map(row => row.memberId).filter(id => !pinned.includes(id));
          const ids = [...pinned, ...assigned];
          return Array.from({ length: requirement.count }, (_, index) => {
            const id = ids[index] ?? '';
            const isLocked = pinned.includes(id);
            const candidates = id && !required.some(row => row.id === id)
              ? [...required, ...members.filter(member => member.id === id)]
              : required;
            return {
              title: requirement.count === 1 ? requirement.role : `${requirement.role} ${index + 1}`,
              role: requirement.role,
              candidates,
              previousLock: isLocked,
              member: this.fb.control({ value: id, disabled: isLocked }),
              locked: this.fb.control(isLocked),
            };
          });
        }),
      })));
    });
  }

  save(event: Event) {
    event.preventDefault();
    if (this.busy()) return;
    this.error.set('');
    const result = this.groups().flatMap(group => group.positions.map(position => ({
      shiftId: group.shift.id, role: position.role, memberId: position.member.value, locked: position.locked.value,
    })));
    if (result.some(row => !row.memberId)) {
      this.error.set('Choose a member for each position before saving this draft.');
      return;
    }
    this.saved.emit(result);
  }
}
