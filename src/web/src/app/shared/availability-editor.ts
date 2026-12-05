import { DatePipe } from '@angular/common';
import { Component, computed, effect, inject, input, output, signal } from '@angular/core';
import { toSignal } from '@angular/core/rxjs-interop';
import { FormBuilder, ReactiveFormsModule, Validators } from '@angular/forms';
import { toInstant, toLocalInput } from '../calendar/calendar-model';
import { Availability, AvailabilityInput, Shift, Window } from '../types';

export function coversWindow(windows: Window[], target: Window): boolean {
  const end = Date.parse(target.end);
  let coveredThrough = Date.parse(target.start);
  for (const window of [...windows].sort((a, b) => Date.parse(a.start) - Date.parse(b.start))) {
    if (Date.parse(window.start) > coveredThrough) break;
    coveredThrough = Math.max(coveredThrough, Date.parse(window.end));
    if (coveredThrough >= end) return true;
  }
  return false;
}

function sameWindow(a: Window, b: Window) {
  return Date.parse(a.start) === Date.parse(b.start) && Date.parse(a.end) === Date.parse(b.end);
}

@Component({
  selector: 'app-availability-editor',
  imports: [ReactiveFormsModule, DatePipe],
  template: `
    <form class="form-stack availability-form" [formGroup]="form" (ngSubmit)="save()">
      @if (error()) { <p class="alert error" role="alert">{{ error() }}</p> }

      @if (shifts().length) {
        <p class="muted">Select the shifts you can work. Add custom hours if your availability doesn't line up with the shifts.</p>
        <ul class="availability-slots" formArrayName="preferences">
          @for (shift of shifts(); track shift.id; let i = $index) {
            @let state = coverage(shift);
            <li>
              <label class="availability-slot">
                <input type="checkbox" [checked]="state !== 'unavailable'" [disabled]="busy() || state === 'covered' || (state === 'unavailable' && windows.length >= 64)"
                  [attr.aria-label]="'Available for ' + shift.name + ', ' + (shift.start | date:'EEE, MMM d, h:mm a')"
                  (change)="toggleShift(shift)">
                <span><strong>{{ shift.name }}</strong><small>{{ shift.start | date:'EEE, MMM d, h:mm a' }} – {{ shift.end | date:'h:mm a' }}</small></span>
                @if (state === 'covered') { <span class="pill">Covered by hours</span> }
              </label>
              @if (state !== 'unavailable') {
                <label class="slot-preference">
                  <span>Preference</span>
                  <select [formControlName]="i" [attr.aria-label]="'Preference for ' + shift.name">
                    <option [ngValue]="0">No preference</option>
                    <option [ngValue]="1">Slightly prefer</option>
                    <option [ngValue]="2">Prefer</option>
                    <option [ngValue]="3">Strongly prefer</option>
                  </select>
                </label>
              }
            </li>
          }
        </ul>
      } @else {
        <p class="muted">No shifts have been posted yet. You can still submit the hours you're free.</p>
      }

      <details class="availability-hours" [open]="!shifts().length">
        <summary>Custom hours @if (customWindowCount()) { <span class="muted">({{ customWindowCount() }})</span> }</summary>
        <div formArrayName="windows" class="form-stack">
          @for (window of windows.controls; track window; let i = $index) {
            <div class="time-editor" [formGroupName]="i">
              <label>Start time<input type="datetime-local" formControlName="start" required></label>
              <label>End time<input type="datetime-local" formControlName="end" required></label>
              <button type="button" class="btn btn-small" [attr.aria-label]="'Remove time window ' + (i + 1)" (click)="windows.removeAt(i)" [disabled]="busy()">Remove</button>
            </div>
          }
          <button class="btn btn-small" type="button" (click)="addWindow()" [disabled]="busy() || windows.length >= 64">Add time window</button>
        </div>
      </details>

      @if (!windows.controls.length) { <small class="muted">Save with no times to tell your organizer you're unavailable.</small> }
      <div class="form-actions"><button class="btn btn-primary" type="submit" [disabled]="busy()">{{ busy() ? 'Saving…' : 'Save availability' }}</button></div>
    </form>
  `,
})
export class AvailabilityEditor {
  private readonly fb = inject(FormBuilder).nonNullable;
  readonly availability = input.required<Availability>();
  readonly shifts = input.required<Shift[]>();
  readonly busy = input(false);
  readonly saved = output<AvailabilityInput>();
  readonly error = signal('');
  readonly windows = this.fb.array<ReturnType<AvailabilityEditor['windowGroup']>>([]);
  readonly preferences = this.fb.array<number>([]);
  readonly form = this.fb.group({ windows: this.windows, preferences: this.preferences });
  private readonly windowChanges = toSignal(this.windows.valueChanges);
  private readonly converted = computed(() => {
    this.windowChanges();
    return this.windows.getRawValue().map(window => ({
      start: window.original && toLocalInput(window.original.start) === window.start ? window.original.start : toInstant(window.start),
      end: window.original && toLocalInput(window.original.end) === window.end ? window.original.end : toInstant(window.end),
    }));
  });
  private readonly validWindows = computed(() => this.converted().filter((window): window is Window =>
    !!window.start && !!window.end && Date.parse(window.start) < Date.parse(window.end)));
  readonly customWindowCount = computed(() =>
    this.validWindows().filter(window => !this.shifts().some(shift => sameWindow(shift, window))).length);

  constructor() {
    effect(() => {
      const availability = this.availability();
      const points = new Map(availability.preferences.map(value => [value.shiftId, value.points]));
      this.windows.clear();
      for (const window of availability.windows) this.windows.push(this.windowGroup(window));
      this.preferences.clear();
      for (const shift of this.shifts()) this.preferences.push(this.fb.control(points.get(shift.id) ?? 0));
      this.error.set('');
    });
  }

  private windowGroup(window: Window | null = null) {
    // Keep exact instants for unchanged inputs, including the repeated hour when clocks move back.
    return this.fb.group({
      start: [window ? toLocalInput(window.start) : '', Validators.required],
      end: [window ? toLocalInput(window.end) : '', Validators.required],
      original: this.fb.control<Window | null>(window),
    });
  }

  coverage(shift: Shift) {
    if (this.validWindows().some(window => sameWindow(window, shift))) return 'selected';
    return coversWindow(this.validWindows(), shift) ? 'covered' : 'unavailable';
  }

  toggleShift(shift: Shift) {
    const existing = this.converted().findIndex(window => !!window.start && !!window.end &&
      sameWindow({ start: window.start, end: window.end }, shift));
    if (existing >= 0) {
      this.windows.removeAt(existing);
      const index = this.shifts().findIndex(item => item.id === shift.id);
      if (!coversWindow(this.validWindows(), shift)) this.preferences.at(index).setValue(0);
      return;
    }
    if (this.windows.length >= 64) {
      this.error.set('Remove a time window before adding another shift.');
      return;
    }
    this.windows.push(this.windowGroup(shift));
  }

  addWindow() { this.windows.push(this.windowGroup()); }

  save() {
    this.error.set('');
    const windows = this.validWindows();
    if (windows.length !== this.windows.length) {
      this.error.set('Each time window needs an end after its start. Check Custom hours.');
      return;
    }
    const unique = new Map(windows.map(window => [`${Date.parse(window.start)}:${Date.parse(window.end)}`, window]));
    const points = this.preferences.getRawValue();
    this.saved.emit({
      windows: [...unique.values()],
      preferences: this.shifts().map((shift, index) => ({ shiftId: shift.id, points: points[index] })).filter(row => row.points > 0),
    });
  }
}
