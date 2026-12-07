import { CurrencyPipe, DecimalPipe, PercentPipe } from '@angular/common';
import { Component, computed, DestroyRef, inject, signal } from '@angular/core';
import { takeUntilDestroyed } from '@angular/core/rxjs-interop';
import { FormBuilder, ReactiveFormsModule, Validators } from '@angular/forms';
import { ActivatedRoute, RouterLink } from '@angular/router';
import { finalize, Subscription } from 'rxjs';
import { Api, httpStatus, problem } from '../api';
import { Topbar } from '../shared/topbar';
import { capacityCsv, CapacityReport, CapacityScenario, CapacityStudy } from './capacity-data';

const scenarioFields: { key: Exclude<keyof CapacityScenario, 'name'>; label: string; min: number; max: number }[] = [
  { key: 'headcount', label: 'Staff', min: 1, max: 30 },
  { key: 'demandPercent', label: 'Demand (%)', min: 25, max: 200 },
  { key: 'availabilityPercent', label: 'Availability (%)', min: 0, max: 100 },
  { key: 'absencePercent', label: 'Absences (%)', min: 0, max: 100 },
  { key: 'regularHours', label: 'Regular hours', min: 0, max: 40 },
  { key: 'overtimeHours', label: 'Extra hours', min: 0, max: 16 },
];

@Component({
  imports: [CurrencyPipe, DecimalPipe, PercentPipe, ReactiveFormsModule, RouterLink, Topbar],
  templateUrl: './capacity.html',
})
export class CapacityPlanning {
  private readonly api = inject(Api);
  private readonly destroy = inject(DestroyRef);
  private readonly fb = inject(FormBuilder).nonNullable;
  readonly id = inject(ActivatedRoute).snapshot.paramMap.get('id')!;
  private pending?: Subscription;

  readonly loading = signal(true);
  readonly running = signal(false);
  readonly error = signal('');
  readonly report = signal<CapacityReport | null>(null);
  readonly selectedCase = signal('');
  readonly cases = computed(() => this.report()?.study.scenarios.map(scenario => scenario.name) ?? []);
  readonly compared = computed(() => this.report()?.summary.filter(row => row.scenario === this.selectedCase()) ?? []);
  readonly rows = this.fb.array<ReturnType<CapacityPlanning['scenarioGroup']>>([]);
  readonly form = this.fb.group({
    seed: [1729, [Validators.required, Validators.min(-2147483648), Validators.max(2147483647)]],
    trials: [12, [Validators.required, Validators.min(1), Validators.max(24)]],
    scenarios: this.rows,
    generalHourly: [22, [Validators.required, Validators.min(0), Validators.max(500)]],
    leadHourly: [29, [Validators.required, Validators.min(0), Validators.max(500)]],
    overtimeMultiplier: [1.5, [Validators.required, Validators.min(1), Validators.max(3)]],
  });
  readonly scenarioFields = scenarioFields;
  readonly guide = 'https://github.com/atharvj/shift-scheduler/blob/main/docs/capacity.md';

  constructor() {
    void this.api.capacity(this.id).then(value => this.load(value)).catch(error =>
      this.error.set(httpStatus(error) === 404 ? 'Capacity planning is available to organizers of this workspace.' : problem(error)),
    ).finally(() => this.loading.set(false));
  }

  private scenarioGroup(scenario: CapacityScenario) {
    return this.fb.group({
      name: [scenario.name, [Validators.required, Validators.maxLength(48), Validators.pattern(/^[A-Za-z][A-Za-z0-9 -]*$/)]],
      headcount: this.integer(scenario.headcount, 1, 30),
      demandPercent: this.integer(scenario.demandPercent, 25, 200),
      availabilityPercent: this.integer(scenario.availabilityPercent, 0, 100),
      absencePercent: this.integer(scenario.absencePercent, 0, 100),
      regularHours: this.integer(scenario.regularHours, 0, 40),
      overtimeHours: this.integer(scenario.overtimeHours, 0, 16),
    });
  }

  private integer(value: number, min: number, max: number) {
    return this.fb.control(value, [Validators.required, Validators.min(min), Validators.max(max), Validators.pattern(/^-?\d+$/)]);
  }

  private load(data: CapacityStudy) {
    this.form.patchValue({
      seed: data.seed, trials: data.trials, generalHourly: data.generalHourly,
      leadHourly: data.leadHourly, overtimeMultiplier: data.overtimeMultiplier,
    });
    for (const scenario of data.scenarios) this.rows.push(this.scenarioGroup(scenario));
  }

  addScenario() {
    const reference = this.rows.at(0).getRawValue();
    let number = this.rows.length + 1;
    const names = new Set(this.rows.getRawValue().map(row => row.name.toLowerCase()));
    while (names.has(`scenario ${number}`)) number++;
    this.rows.push(this.scenarioGroup({ ...reference, name: `Scenario ${number}` }));
    this.form.markAsDirty();
  }

  removeScenario(index: number) {
    this.rows.removeAt(index);
    this.form.markAsDirty();
  }

  run() {
    if (this.running() || this.form.invalid || !this.rows.length) return;
    const study = this.form.getRawValue();
    this.error.set('');
    if (study.trials * study.scenarios.length > 96) {
      this.error.set('Choose fewer trials or scenarios. A browser run can simulate up to 96 weeks.');
      return;
    }
    this.running.set(true);
    this.form.markAsPristine();
    this.pending = this.api.runCapacity$(this.id, study).pipe(takeUntilDestroyed(this.destroy),
      finalize(() => this.running.set(false)),
    ).subscribe({
      next: report => {
        this.report.set(report);
        if (!this.cases().includes(this.selectedCase())) this.selectedCase.set(this.cases()[0]);
      },
      error: error => this.error.set(httpStatus(error) === 429 ? 'Another study is running. Try again in a moment.' : problem(error)),
    });
  }

  cancel() { this.pending?.unsubscribe(); }

  download(format: 'csv' | 'json') {
    const report = this.report();
    if (!report) return;
    const contents = format === 'csv' ? capacityCsv(report.rows) : JSON.stringify(report, null, 2);
    const url = URL.createObjectURL(new Blob([contents], { type: format === 'csv' ? 'text/csv' : 'application/json' }));
    const link = document.createElement('a');
    link.href = url;
    link.download = `capacity-${report.study.seed}.${format}`;
    link.click();
    setTimeout(() => URL.revokeObjectURL(url), 1000);
  }
}
