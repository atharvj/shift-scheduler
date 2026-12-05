import { DatePipe } from '@angular/common';
import { Component, effect, inject, input, output, signal } from '@angular/core';
import { FormBuilder, ReactiveFormsModule, Validators } from '@angular/forms';
import { toInstant, toLocalInput } from '../calendar/calendar-model';
import { Availability, AvailabilityInput, Shift } from '../types';

@Component({
  selector: 'app-availability-editor',
  imports: [ReactiveFormsModule, DatePipe],
  template: `
    <form class="form-stack availability-form" [formGroup]="form" (ngSubmit)="save()">
      @if (error()) { <p class="alert error" role="alert">{{ error() }}</p> }
      <div class="section-heading"><h3>Available times</h3>
        <button class="btn btn-small" type="button" (click)="addWindow()" [disabled]="windows.length >= 64">Add time window</button>
      </div>
      <div formArrayName="windows" class="form-stack">
        @for (window of windows.controls; track window; let i = $index) {
          <div class="time-editor" [formGroupName]="i">
            <label>Start time<input type="datetime-local" formControlName="start" required></label>
            <label>End time<input type="datetime-local" formControlName="end" required></label>
            <button type="button" class="btn btn-small" [attr.aria-label]="'Remove time window ' + (i + 1)" (click)="windows.removeAt(i)">Remove</button>
          </div>
        } @empty { <p class="muted">Add a time window when you can work.</p> }
      </div>
      @if (shifts().length) {
        <div class="panel-divider"></div>
        <h3>Shift preferences</h3>
        <p class="muted">Preferences apply within available times.</p>
        <div formArrayName="preferences" class="preferences-list">
          @for (shift of shifts(); track shift.id; let i = $index) {
            <label class="preference-row">
              <span><strong>{{ shift.name }}</strong><small>{{ shift.start | date:'EEE, MMM d, h:mm a' }}</small></span>
              <select [formControlName]="i" [attr.aria-label]="'Preference for ' + shift.name">
                <option [ngValue]="0">No preference</option>
                <option [ngValue]="1">Slightly prefer</option>
                <option [ngValue]="2">Prefer</option>
                <option [ngValue]="3">Strongly prefer</option>
              </select>
            </label>
          }
        </div>
      }
      <div class="form-actions"><button class="btn btn-primary" type="submit" [disabled]="busy()">Save availability</button></div>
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

  constructor() {
    effect(() => {
      const availability = this.availability();
      const points = new Map(availability.preferences.map(value => [value.shiftId, value.points]));
      this.windows.clear();
      for (const window of availability.windows) this.windows.push(this.windowGroup(toLocalInput(window.start), toLocalInput(window.end)));
      this.preferences.clear();
      for (const shift of this.shifts()) this.preferences.push(this.fb.control(points.get(shift.id) ?? 0));
      this.error.set('');
    });
  }

  private windowGroup(start = '', end = '') {
    return this.fb.group({ start: [start, Validators.required], end: [end, Validators.required] });
  }

  addWindow() { this.windows.push(this.windowGroup()); }

  save() {
    this.error.set('');
    const raw = this.form.getRawValue();
    const windows = raw.windows.map(window => ({ start: toInstant(window.start), end: toInstant(window.end) }));
    if (windows.some(window => !window.start || !window.end || window.start >= window.end)) {
      this.error.set('Each time window needs a valid start time before its end time.');
      return;
    }

    this.saved.emit({
      windows: windows.map(window => ({ start: window.start!, end: window.end! })),
      preferences: this.shifts().map((shift, index) => ({ shiftId: shift.id, points: raw.preferences[index] })).filter(row => row.points > 0),
    });
  }
}
